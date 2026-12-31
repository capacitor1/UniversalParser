using System.Buffers.Binary;
using UniversalParser.Core.Binary;

namespace UniversalParser.Core.Formats.Ivf;

/// <summary>Bounded little-endian readers shared by the IVF document and node parsers.</summary>
internal static class IvfRead
{
    public const int HeaderLength = 32;
    public const int FrameHeaderLength = 12;

    public static int ReadAtMost(IRandomAccessSource source, long offset, Span<byte> buffer) =>
        SourceRead.ReadAtMost(source, offset, buffer);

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
        out IvfHeader header)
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

        header = new IvfHeader(
            Version: BinaryPrimitives.ReadUInt16LittleEndian(bytes[4..]),
            HeaderLength: BinaryPrimitives.ReadUInt16LittleEndian(bytes[6..]),
            Codec: BinaryPrimitives.ReadUInt32LittleEndian(bytes[8..]),
            Width: BinaryPrimitives.ReadUInt16LittleEndian(bytes[12..]),
            Height: BinaryPrimitives.ReadUInt16LittleEndian(bytes[14..]),
            TimebaseDenominator: BinaryPrimitives.ReadUInt32LittleEndian(bytes[16..]),
            TimebaseNumerator: BinaryPrimitives.ReadUInt32LittleEndian(bytes[20..]),
            FrameCount: BinaryPrimitives.ReadUInt32LittleEndian(bytes[24..]),
            Unused: BinaryPrimitives.ReadUInt32LittleEndian(bytes[28..]));
        return true;
    }

    public static bool TryReadFrameHeader(
        IRandomAccessSource source,
        long offset,
        long limit,
        out uint frameSize,
        out ulong timestamp)
    {
        frameSize = 0;
        timestamp = 0;
        if (limit - offset < FrameHeaderLength)
        {
            return false;
        }

        Span<byte> bytes = stackalloc byte[FrameHeaderLength];
        if (SourceRead.ReadAtMost(source, offset, bytes) < bytes.Length)
        {
            return false;
        }

        frameSize = BinaryPrimitives.ReadUInt32LittleEndian(bytes);
        timestamp = BinaryPrimitives.ReadUInt64LittleEndian(bytes[4..]);
        return true;
    }
}
