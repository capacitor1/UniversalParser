using System.Buffers.Binary;
using UniversalParser.Core.Binary;

namespace UniversalParser.Core.Formats.Mdmp;

/// <summary>Bounded little-endian readers shared by the MiniDump document and node parsers.</summary>
internal static class MdmpRead
{
    public const int HeaderLength = 32;
    public const int DirectoryEntryLength = 12;

    public static int ReadAtMost(IRandomAccessSource source, long offset, Span<byte> buffer) =>
        SourceRead.ReadAtMost(source, offset, buffer);

    public static bool TryReadByte(IRandomAccessSource source, long offset, long limit, out byte value)
    {
        value = 0;
        if (limit - offset < 1)
        {
            return false;
        }

        Span<byte> bytes = stackalloc byte[1];
        if (SourceRead.ReadAtMost(source, offset, bytes) < 1)
        {
            return false;
        }

        value = bytes[0];
        return true;
    }

    public static bool TryReadUInt16(IRandomAccessSource source, long offset, long limit, out ushort value)
    {
        value = 0;
        if (limit - offset < 2)
        {
            return false;
        }

        Span<byte> bytes = stackalloc byte[2];
        if (SourceRead.ReadAtMost(source, offset, bytes) < bytes.Length)
        {
            return false;
        }

        value = BinaryPrimitives.ReadUInt16LittleEndian(bytes);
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
        out MdmpHeader header)
    {
        header = default;
        if (limit - offset < HeaderLength)
        {
            return false;
        }

        Span<byte> bytes = stackalloc byte[HeaderLength];
        if (SourceRead.ReadAtMost(source, offset, bytes) < bytes.Length)
        {
            return false;
        }

        header = new MdmpHeader(
            Version: BinaryPrimitives.ReadUInt32LittleEndian(bytes[4..]),
            NumberOfStreams: BinaryPrimitives.ReadUInt32LittleEndian(bytes[8..]),
            StreamDirectoryRva: BinaryPrimitives.ReadUInt32LittleEndian(bytes[12..]),
            CheckSum: BinaryPrimitives.ReadUInt32LittleEndian(bytes[16..]),
            TimeDateStamp: BinaryPrimitives.ReadUInt32LittleEndian(bytes[20..]),
            Flags: BinaryPrimitives.ReadUInt64LittleEndian(bytes[24..]));
        return true;
    }

    public static bool TryReadDirectoryEntry(
        IRandomAccessSource source,
        long offset,
        long limit,
        out uint streamType,
        out uint dataSize,
        out uint rva)
    {
        streamType = 0;
        dataSize = 0;
        rva = 0;
        if (limit - offset < DirectoryEntryLength)
        {
            return false;
        }

        Span<byte> bytes = stackalloc byte[DirectoryEntryLength];
        if (SourceRead.ReadAtMost(source, offset, bytes) < bytes.Length)
        {
            return false;
        }

        streamType = BinaryPrimitives.ReadUInt32LittleEndian(bytes);
        dataSize = BinaryPrimitives.ReadUInt32LittleEndian(bytes[4..]);
        rva = BinaryPrimitives.ReadUInt32LittleEndian(bytes[8..]);
        return true;
    }
}
