using System.Buffers.Binary;
using UniversalParser.Core.Binary;

namespace UniversalParser.Core.Formats.Pck;

/// <summary>Bounded little-endian readers shared by the PCK document and node parsers.</summary>
internal static class PckRead
{
    public const int PrefixLength = 24;
    public const int OldHeaderLength = 24;
    public const int ModernHeaderLength = 28;
    public const int LanguageEntrySize = 8;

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

    public static bool TryReadEntry(
        IRandomAccessSource source,
        long offset,
        long limit,
        PckEntryKind kind,
        int index,
        long tableEntryOffset,
        out PckEntry entry)
    {
        entry = default;
        var entrySize = PckFormatting.EntrySize(kind);
        if (limit - offset < entrySize)
        {
            return false;
        }

        Span<byte> bytes = stackalloc byte[24];
        if (SourceRead.ReadAtMost(source, offset, bytes[..entrySize]) < entrySize)
        {
            return false;
        }

        ulong id;
        int position;
        if (kind == PckEntryKind.External)
        {
            id = BinaryPrimitives.ReadUInt64LittleEndian(bytes);
            position = 8;
        }
        else
        {
            id = BinaryPrimitives.ReadUInt32LittleEndian(bytes);
            position = 4;
        }

        var blockSize = BinaryPrimitives.ReadUInt32LittleEndian(bytes[position..]);
        var size = BinaryPrimitives.ReadUInt32LittleEndian(bytes[(position + 4)..]);
        var startBlock = BinaryPrimitives.ReadUInt32LittleEndian(bytes[(position + 8)..]);
        var languageId = BinaryPrimitives.ReadUInt32LittleEndian(bytes[(position + 12)..]);
        entry = new PckEntry(kind, index, id, blockSize, size, startBlock, languageId, tableEntryOffset);
        return true;
    }

    public static bool TryComputeOffset(uint blockSize, uint startBlock, out long offset)
    {
        offset = 0;
        var factor = blockSize == 0 ? 1UL : blockSize;
        if (startBlock > (ulong)long.MaxValue / factor)
        {
            return false;
        }

        offset = (long)(startBlock * factor);
        return true;
    }

    public static bool IsBnkSignature(IRandomAccessSource source, long offset, long limit)
    {
        if (limit - offset < 4)
        {
            return false;
        }

        Span<byte> bytes = stackalloc byte[4];
        return SourceRead.ReadAtMost(source, offset, bytes) == 4
            && bytes[0] == (byte)'B'
            && bytes[1] == (byte)'K'
            && bytes[2] == (byte)'H'
            && bytes[3] == (byte)'D';
    }

    public static bool IsRiffSignature(IRandomAccessSource source, long offset, long limit)
    {
        if (limit - offset < 4)
        {
            return false;
        }

        Span<byte> bytes = stackalloc byte[4];
        if (SourceRead.ReadAtMost(source, offset, bytes) < bytes.Length)
        {
            return false;
        }

        var isRiff = bytes[0] == (byte)'R' && bytes[1] == (byte)'I' && bytes[2] == (byte)'F'
            && (bytes[3] == (byte)'F' || bytes[3] == (byte)'X');
        var isRf64 = bytes[0] == (byte)'R' && bytes[1] == (byte)'F' && bytes[2] == (byte)'6' && bytes[3] == (byte)'4';
        var isBw64 = bytes[0] == (byte)'B' && bytes[1] == (byte)'W' && bytes[2] == (byte)'6' && bytes[3] == (byte)'4';
        return isRiff || isRf64 || isBw64;
    }
}
