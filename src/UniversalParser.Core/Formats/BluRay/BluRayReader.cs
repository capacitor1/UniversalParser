using System.Buffers.Binary;
using UniversalParser.Core.Binary;

namespace UniversalParser.Core.Formats.BluRay;

/// <summary>
/// A section that begins with its own <c>u32</c> length. The length covers the section body but not
/// the four length bytes, so the body is <c>[Offset + 4, Offset + 4 + Length)</c> and the whole
/// section (header included) is <c>[Offset, End)</c>.
/// </summary>
internal readonly record struct BluRaySection(long Offset, long Length)
{
    public long BodyOffset => Offset + 4;
    public long End => BodyOffset + Length;
    public SourceRange Range => new(Offset, Length + 4);
    public SourceRange BodyRange => new(BodyOffset, Length);
}

/// <summary>One 10-byte mark entry, shared by <c>PlayListMark</c> and <c>ClipMark</c>.</summary>
internal readonly record struct BluRayMark(
    byte Reserved,
    byte MarkType,
    ushort RefToPlayItemId,
    uint MarkTimeStamp,
    ushort EntryEsPid,
    uint Duration);

/// <summary>
/// Readers shared by <c>MPLS</c> and <c>CLPI</c>: the type indicator plus offset table, sized
/// sections, records that carry their own length, and the fixed-size mark entries. Every read is
/// bounded and returns <c>false</c> instead of throwing so callers can turn truncation into a
/// diagnostic.
/// </summary>
internal static class BluRayReader
{
    /// <summary>
    /// Reads the type indicator and the section offset table. <paramref name="offsets"/> receives the
    /// absolute section addresses in declaration order; a zero entry means the section is absent.
    /// </summary>
    public static bool TryReadHeader(
        IRandomAccessSource source,
        ReadOnlySpan<byte> expectedTag,
        Span<long> offsets,
        long headerLength,
        out string indicator)
    {
        ArgumentNullException.ThrowIfNull(source);
        indicator = string.Empty;
        if (source.Length < headerLength || offsets.IsEmpty || headerLength < BluRayConstants.TypeIndicatorLength)
        {
            return false;
        }

        Span<byte> raw = stackalloc byte[40];
        if (SourceRead.ReadAtMost(source, 0, raw) < raw.Length || !raw[..4].SequenceEqual(expectedTag))
        {
            return false;
        }

        indicator = BluRayFormatting.FormatIdentifier(raw[..8]);
        for (var index = 0; index < offsets.Length; index++)
        {
            offsets[index] = BinaryPrimitives.ReadUInt32BigEndian(raw[(8 + (index * 4))..]);
        }

        return true;
    }

    /// <summary>
    /// Reads the <c>u32</c> length of the section at <paramref name="offset"/>. When the declared
    /// body runs past <paramref name="limit"/> the section is clamped and <paramref name="truncated"/>
    /// is set so the caller can report it and still show the readable prefix.
    /// </summary>
    public static bool TryReadSection(
        IRandomAccessSource source,
        long offset,
        long limit,
        out BluRaySection section,
        out bool truncated)
    {
        ArgumentNullException.ThrowIfNull(source);
        section = default;
        truncated = false;
        if (offset < 0 || limit - offset < 4)
        {
            return false;
        }

        Span<byte> raw = stackalloc byte[4];
        if (SourceRead.ReadAtMost(source, offset, raw) < raw.Length)
        {
            return false;
        }

        var length = BinaryPrimitives.ReadUInt32BigEndian(raw);
        if (length > int.MaxValue)
        {
            // No navigation section is 2 GiB long; reject instead of converting and wrapping.
            return false;
        }

        if (offset + 4 + length > limit)
        {
            truncated = true;
            section = new BluRaySection(offset, Math.Max(0, limit - offset - 4));
            return true;
        }

        section = new BluRaySection(offset, length);
        return true;
    }

    /// <summary>
    /// Reads one record that begins with its own <c>lengthBytes</c>-byte length. STN stream entries
    /// use a one-byte length, PlayItem and SubPlayItem use two.
    /// </summary>
    public static bool TryReadSizedRecord(
        IRandomAccessSource source,
        long offset,
        long limit,
        int lengthBytes,
        out long bodyOffset,
        out long bodyLength,
        out long nextOffset,
        out bool truncated)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentOutOfRangeException.ThrowIfLessThan(lengthBytes, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(lengthBytes, 4);
        bodyOffset = 0;
        bodyLength = 0;
        nextOffset = offset;
        truncated = false;
        if (offset < 0 || limit - offset < lengthBytes)
        {
            return false;
        }

        Span<byte> raw = stackalloc byte[4];
        if (SourceRead.ReadAtMost(source, offset, raw[..lengthBytes]) < lengthBytes)
        {
            return false;
        }

        var length = lengthBytes switch
        {
            1 => (long)raw[0],
            2 => BinaryPrimitives.ReadUInt16BigEndian(raw),
            3 => (raw[0] << 16) | (raw[1] << 8) | raw[2],
            _ => BinaryPrimitives.ReadUInt32BigEndian(raw),
        };

        bodyOffset = offset + lengthBytes;
        bodyLength = length;
        nextOffset = offset + lengthBytes + length;
        if (nextOffset > limit)
        {
            truncated = true;
            bodyLength = Math.Max(0, limit - bodyOffset);
            nextOffset = limit;
        }

        return true;
    }

    /// <summary>Reads one 14-byte mark entry; the caller guarantees the full record fits.</summary>
    public static bool TryReadMark(IRandomAccessSource source, long offset, out BluRayMark mark)
    {
        ArgumentNullException.ThrowIfNull(source);
        mark = default;
        Span<byte> raw = stackalloc byte[BluRayConstants.MarkLength];
        if (SourceRead.ReadAtMost(source, offset, raw) < raw.Length)
        {
            return false;
        }

        mark = new BluRayMark(
            raw[0],
            raw[1],
            BinaryPrimitives.ReadUInt16BigEndian(raw[2..]),
            BinaryPrimitives.ReadUInt32BigEndian(raw[4..]),
            BinaryPrimitives.ReadUInt16BigEndian(raw[8..]),
            BinaryPrimitives.ReadUInt32BigEndian(raw[10..]));
        return true;
    }
}
