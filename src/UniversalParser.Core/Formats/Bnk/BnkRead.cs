using System.Buffers.Binary;
using UniversalParser.Core.Binary;

namespace UniversalParser.Core.Formats.Bnk;

/// <summary>Bounded little-endian helpers shared by the BNK document and node parsers.</summary>
internal static class BnkRead
{
    public static bool TryReadChunkHeader(
        IRandomAccessSource source,
        long position,
        long limit,
        out string tag,
        out uint size)
    {
        tag = string.Empty;
        size = 0;
        var available = Math.Min(source.Length, limit) - position;
        if (available < 8)
        {
            return false;
        }

        Span<byte> header = stackalloc byte[8];
        if (SourceRead.ReadAtMost(source, position, header) != header.Length)
        {
            return false;
        }

        tag = BnkFormatting.DecodeFourCc(header[..4]);
        size = BinaryPrimitives.ReadUInt32LittleEndian(header[4..]);
        return true;
    }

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

    public static ushort UInt16(ReadOnlySpan<byte> data, int offset) =>
        BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(offset, 2));

    public static uint UInt32(ReadOnlySpan<byte> data, int offset) =>
        BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(offset, 4));

    public static int ReadAtMost(IRandomAccessSource source, long offset, Span<byte> buffer) =>
        SourceRead.ReadAtMost(source, offset, buffer);
}
