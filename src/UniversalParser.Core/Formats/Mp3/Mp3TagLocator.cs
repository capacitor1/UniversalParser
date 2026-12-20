using System.Buffers.Binary;
using UniversalParser.Core.Binary;

namespace UniversalParser.Core.Formats.Mp3;

/// <summary>
/// Front and back ID3 tag boundaries for an MPEG audio file. The tags themselves are decoded by
/// the shared <c>Id3Parser</c>; this type only reports where they start and how long they are, so
/// the frame walker never mistakes tag bytes for audio.
/// </summary>
internal static class Mp3TagLocator
{
    /// <summary>Result of probing the leading ID3v2 tag.</summary>
    public readonly record struct Id3v2Tag(
        long Offset,
        long PayloadLength,
        long TotalLength,
        byte MajorVersion,
        byte Revision,
        byte Flags,
        bool HasFooter,
        bool IsComplete);

    /// <summary>Result of probing a trailing ID3v1 or APEv2 tag.</summary>
    public readonly record struct TrailerTag(TagKind Kind, long Offset, long Length);

    public enum TagKind
    {
        None,
        Id3v1,
        Id3v1Extended,
        Ape,
    }

    /// <summary>
    /// Reads the 10-byte ID3v2 header at <paramref name="offset"/>. The declared size is
    /// synchsafe, so 4 bytes only address 256 MiB; the total is clamped to the file end.
    /// </summary>
    public static bool TryReadId3v2(IRandomAccessSource source, long offset, out Id3v2Tag tag)
    {
        ArgumentNullException.ThrowIfNull(source);
        tag = default;
        if (source.Length - offset < Mp3Constants.Id3v2HeaderLength)
        {
            return false;
        }

        Span<byte> header = stackalloc byte[Mp3Constants.Id3v2HeaderLength];
        if (SourceRead.ReadAtMost(source, offset, header) < header.Length)
        {
            return false;
        }

        if (!header[..3].SequenceEqual(Mp3Constants.Id3v2Identifier))
        {
            return false;
        }

        var major = header[3];
        var revision = header[4];
        var flags = header[5];

        // Reject an implausible version byte: "ID3" may appear by chance inside a raw stream.
        if (major is 0 or 0xFF)
        {
            return false;
        }

        // The size field is four synchsafe bytes; a non-synchsafe byte means a corrupt tag.
        var size = 0L;
        for (var index = 6; index < 10; index++)
        {
            var value = header[index];
            if ((value & 0x80) != 0)
            {
                return false;
            }

            size = (size << 7) | (uint)value;
        }

        var hasFooter = major >= 4 && (flags & 0x10) != 0;
        var total = Mp3Constants.Id3v2HeaderLength + size + (hasFooter ? Mp3Constants.Id3v2FooterLength : 0);
        var complete = offset + total <= source.Length;
        tag = new Id3v2Tag(
            offset,
            size,
            complete ? total : source.Length - offset,
            major,
            revision,
            flags,
            hasFooter,
            complete);
        return true;
    }

    /// <summary>
    /// Detects a trailing ID3v1 or APEv2 tag. APEv2 is checked first because it may sit after an
    /// ID3v1 tag; only the outermost tag is reported so the audio range stays contiguous.
    /// </summary>
    public static TrailerTag FindTrailer(IRandomAccessSource source, long audioEnd)
    {
        ArgumentNullException.ThrowIfNull(source);
        var end = audioEnd;

        if (end - Mp3Constants.Id3v1Length >= 0 && HasAt(source, end - Mp3Constants.Id3v1Length, Mp3Constants.Id3v1Identifier))
        {
            end -= Mp3Constants.Id3v1Length;
            return new TrailerTag(TagKind.Id3v1, end, Mp3Constants.Id3v1Length);
        }

        if (end - Mp3Constants.Id3v1ExtendedLength >= 0
            && HasAt(source, end - Mp3Constants.Id3v1ExtendedLength, Mp3Constants.Id3v1ExtendedIdentifier))
        {
            end -= Mp3Constants.Id3v1ExtendedLength;
            return new TrailerTag(TagKind.Id3v1Extended, end, Mp3Constants.Id3v1ExtendedLength);
        }

        return end - Mp3Constants.ApeFooterLength >= 0 && TryReadApeFooter(source, end, out var apeLength)
            ? new TrailerTag(TagKind.Ape, end - apeLength, apeLength)
            : new TrailerTag(TagKind.None, end, 0);
    }

    /// <summary>Reads an APEv2 footer and returns the full tag size, including its header.</summary>
    private static bool TryReadApeFooter(IRandomAccessSource source, long end, out long length)
    {
        length = 0;
        var footerOffset = end - Mp3Constants.ApeFooterLength;
        Span<byte> footer = stackalloc byte[Mp3Constants.ApeFooterLength];
        if (SourceRead.ReadAtMost(source, footerOffset, footer) < footer.Length
            || !footer[..8].SequenceEqual(Mp3Constants.ApeIdentifier))
        {
            return false;
        }

        // APEv2 footer: preamble (8), version (4), tag size (4, footer included), item count (4),
        // flags (4), reserved (8).
        var items = BinaryPrimitives.ReadUInt32LittleEndian(footer[16..]);
        var size = BinaryPrimitives.ReadUInt32LittleEndian(footer[12..]);
        if (items == 0 && size == Mp3Constants.ApeFooterLength)
        {
            // An empty APE tag is still a valid 32-byte footer.
            length = Mp3Constants.ApeFooterLength;
            return true;
        }

        if (size < Mp3Constants.ApeFooterLength || size > footerOffset + Mp3Constants.ApeFooterLength)
        {
            return false;
        }

        var flags = BinaryPrimitives.ReadUInt32LittleEndian(footer[20..]);
        var hasHeader = (flags & 0x8000_0000) != 0;
        var total = hasHeader ? size + 32 : size;
        if (total > end)
        {
            return false;
        }

        length = total;
        return true;
    }

    private static bool HasAt(IRandomAccessSource source, long offset, ReadOnlySpan<byte> signature)
    {
        if (offset < 0 || offset + signature.Length > source.Length)
        {
            return false;
        }

        Span<byte> buffer = stackalloc byte[8];
        var span = buffer[..signature.Length];
        return SourceRead.ReadAtMost(source, offset, span) == span.Length && span.SequenceEqual(signature);
    }

    public static string Describe(TagKind kind) => kind switch
    {
        TagKind.Id3v1 => "ID3v1",
        TagKind.Id3v1Extended => "ID3v1 extended",
        TagKind.Ape => "APEv2",
        _ => "none",
    };
}
