using System.Buffers.Binary;
using UniversalParser.Core.Binary;

namespace UniversalParser.Core.Formats.Fsb5;

/// <summary>Bounded little-endian readers and sample-header scanning for FSB5.</summary>
internal static class Fsb5Read
{
    public const int PrefixLength = 28;
    public const int Version1HeaderLength = 60;
    public const int Version0HeaderLength = 64;
    public const int SampleModeLength = 8;

    public static int ReadAtMost(IRandomAccessSource source, long offset, Span<byte> buffer) =>
        SourceRead.ReadAtMost(source, offset, buffer);

    public static bool TryReadUInt32(IRandomAccessSource source, long offset, long limit, out uint value)
    {
        value = 0;
        if (limit - offset < 4)
        {
            return false;
        }

        Span<byte> bytes = stackalloc byte[4];
        if (SourceRead.ReadAtMost(source, offset, bytes) < bytes.Length)
        {
            return false;
        }

        value = BinaryPrimitives.ReadUInt32LittleEndian(bytes);
        return true;
    }

    public static bool TryReadUInt64(IRandomAccessSource source, long offset, long limit, out ulong value)
    {
        value = 0;
        if (limit - offset < 8)
        {
            return false;
        }

        Span<byte> bytes = stackalloc byte[8];
        if (SourceRead.ReadAtMost(source, offset, bytes) < bytes.Length)
        {
            return false;
        }

        value = BinaryPrimitives.ReadUInt64LittleEndian(bytes);
        return true;
    }

    public static bool TryReadHeader(
        IRandomAccessSource source,
        long offset,
        long limit,
        out Fsb5Header header)
    {
        header = default;
        if (limit - offset < PrefixLength)
        {
            return false;
        }

        Span<byte> prefix = stackalloc byte[PrefixLength];
        if (SourceRead.ReadAtMost(source, offset, prefix) < prefix.Length)
        {
            return false;
        }

        var version = BinaryPrimitives.ReadUInt32LittleEndian(prefix[4..]);
        var baseHeaderSize = version == 0 ? Version0HeaderLength : Version1HeaderLength;
        if (limit - offset < baseHeaderSize)
        {
            return false;
        }

        Span<byte> bytes = stackalloc byte[Version0HeaderLength];
        if (SourceRead.ReadAtMost(source, offset, bytes[..baseHeaderSize]) < baseHeaderSize)
        {
            return false;
        }

        var sampleCount = BinaryPrimitives.ReadUInt32LittleEndian(bytes[8..]);
        var sampleHeadersSize = BinaryPrimitives.ReadUInt32LittleEndian(bytes[12..]);
        var nameTableSize = BinaryPrimitives.ReadUInt32LittleEndian(bytes[16..]);
        var sampleDataSize = BinaryPrimitives.ReadUInt32LittleEndian(bytes[20..]);
        var codec = BinaryPrimitives.ReadUInt32LittleEndian(bytes[24..]);
        var reserved = BinaryPrimitives.ReadUInt32LittleEndian(bytes[28..]);
        var flags = version == 1 ? BinaryPrimitives.ReadUInt32LittleEndian(bytes[32..]) : 0U;
        var unknown1 = version == 0 ? BinaryPrimitives.ReadUInt32LittleEndian(bytes[32..]) : 0U;
        var unknown2 = version == 0 ? BinaryPrimitives.ReadUInt32LittleEndian(bytes[36..]) : 0U;
        header = new Fsb5Header(
            version,
            sampleCount,
            sampleHeadersSize,
            nameTableSize,
            sampleDataSize,
            codec,
            reserved,
            flags,
            unknown1,
            unknown2,
            baseHeaderSize);
        return true;
    }

    /// <summary>
    /// Scans one sample header (8-byte mode word plus optional extra chunks). The returned end is
    /// clamped to <paramref name="limit"/> when the header is truncated.
    /// </summary>
    public static bool TryScanSampleHeader(
        IRandomAccessSource source,
        long offset,
        long limit,
        out ulong mode,
        out long end,
        out bool complete)
    {
        mode = 0;
        end = offset;
        complete = false;
        if (limit - offset < SampleModeLength
            || !TryReadUInt64(source, offset, limit, out mode))
        {
            return false;
        }

        end = offset + SampleModeLength;
        var hasExtra = (mode & 0x01) != 0;
        while (hasExtra)
        {
            if (limit - end < 4)
            {
                end = limit;
                return true;
            }

            if (!TryReadUInt32(source, end, limit, out var chunkHeader))
            {
                end = limit;
                return true;
            }

            end += 4;
            var moreChunks = (chunkHeader & 0x01) != 0;
            var chunkSize = (chunkHeader >> 1) & 0x00FF_FFFF;
            if (chunkSize > limit - end)
            {
                end = limit;
                return true;
            }

            end += chunkSize;
            hasExtra = moreChunks;
        }

        complete = true;
        return true;
    }
}
