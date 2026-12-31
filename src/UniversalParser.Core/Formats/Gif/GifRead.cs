using System.Buffers.Binary;
using UniversalParser.Core.Binary;

namespace UniversalParser.Core.Formats.Gif;

/// <summary>Summary of a GIF data sub-block chain, terminated by a zero-length block.</summary>
internal readonly record struct GifSubBlockScan(
    long End,
    int BlockCount,
    long DataLength,
    bool Terminated,
    bool Truncated,
    long FirstBlockOffset,
    int FirstBlockLength,
    long FirstBlockDataOffset);

/// <summary>Bounded little-endian helpers and sub-block scanning shared by GIF parsers.</summary>
internal static class GifRead
{
    public const int HeaderLength = 6;
    public const int ScreenDescriptorLength = 7;
    public const int ImageDescriptorLength = 10;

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
        if (SourceRead.ReadAtMost(source, offset, bytes) < bytes.Length)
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

    /// <summary>
    /// Reads at most <paramref name="maxBytes"/> concatenated data bytes from a sub-block chain,
    /// skipping the length bytes. Used for human-readable Comment Extension text.
    /// </summary>
    public static byte[] ReadSubBlockDataPrefix(
        IRandomAccessSource source,
        long start,
        long limit,
        int maxBytes)
    {
        if (maxBytes <= 0 || start >= limit)
        {
            return [];
        }

        var buffer = new byte[maxBytes];
        var written = 0;
        var position = start;
        while (position < limit && written < maxBytes)
        {
            if (!TryReadByte(source, position, limit, out var length))
            {
                break;
            }

            position++;
            if (length == 0)
            {
                break;
            }

            var available = limit - position;
            var copy = (int)Math.Min(Math.Min((long)length, available), maxBytes - written);
            if (copy > 0)
            {
                var read = SourceRead.ReadAtMost(source, position, buffer.AsSpan(written, copy));
                written += read;
                if (read < copy)
                {
                    break;
                }
            }

            if (length > available)
            {
                break;
            }

            position += length;
        }

        return buffer.AsSpan(0, written).ToArray();
    }

    /// <summary>
    /// Walks a GIF sub-block chain without decoding its payload. The returned range always ends at
    /// either the zero-length terminator, the truncated block end, or the supplied limit.
    /// </summary>
    public static GifSubBlockScan ScanSubBlocks(IRandomAccessSource source, long start, long limit)
    {
        var position = start;
        var blockCount = 0;
        long dataLength = 0;
        var firstBlockOffset = start;
        var firstBlockLength = 0;
        var firstBlockDataOffset = start;
        var hasFirst = false;
        while (position < limit)
        {
            if (!TryReadByte(source, position, limit, out var length))
            {
                return new GifSubBlockScan(
                    position,
                    blockCount,
                    dataLength,
                    Terminated: false,
                    Truncated: true,
                    firstBlockOffset,
                    firstBlockLength,
                    firstBlockDataOffset);
            }

            var blockOffset = position;
            position++;
            if (length == 0)
            {
                return new GifSubBlockScan(
                    position,
                    blockCount,
                    dataLength,
                    Terminated: true,
                    Truncated: false,
                    firstBlockOffset,
                    firstBlockLength,
                    firstBlockDataOffset);
            }

            var available = limit - position;
            if (length > available)
            {
                if (!hasFirst)
                {
                    firstBlockOffset = blockOffset;
                    firstBlockLength = length;
                    firstBlockDataOffset = position;
                }

                blockCount++;
                dataLength += available;
                return new GifSubBlockScan(
                    limit,
                    blockCount,
                    dataLength,
                    Terminated: false,
                    Truncated: true,
                    firstBlockOffset,
                    firstBlockLength,
                    firstBlockDataOffset);
            }

            if (!hasFirst)
            {
                hasFirst = true;
                firstBlockOffset = blockOffset;
                firstBlockLength = length;
                firstBlockDataOffset = position;
            }

            blockCount++;
            dataLength += length;
            position += length;
        }

        return new GifSubBlockScan(
            position,
            blockCount,
            dataLength,
            Terminated: false,
            Truncated: false,
            firstBlockOffset,
            firstBlockLength,
            firstBlockDataOffset);
    }
}
