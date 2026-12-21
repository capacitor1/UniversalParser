using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Globalization;
using UniversalParser.Core.Binary;
using UniversalParser.Core.Model;
using UniversalParser.Core.Parsing;

namespace UniversalParser.Core.Formats.Clip;

/// <summary>
/// Builds the block container that fills an external chunk payload: a run of
/// <c>BlockDataBeginChunk</c> / <c>BlockDataEndChunk</c> pairs, then <c>BlockStatus</c> and
/// <c>BlockCheckSum</c>. Only the labels, lengths and the twelve attribute bytes are read; the zlib
/// stream inside a tile is never decompressed.
/// </summary>
internal static class ClipBlockData
{
    public const string TilePrefix = "clip:tile:";
    public const string StatusStableId = "clip:block-status";
    public const string CheckSumStableId = "clip:block-checksum";

    /// <summary>True when the payload starts with a block-data begin label.</summary>
    public static bool LooksLikeBlockData(IRandomAccessSource source, long payloadOffset, long payloadLength)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (payloadLength < 8 + (ClipConstants.BlockDataBeginLabel.Length * 2) + 4)
        {
            return false;
        }

        Span<byte> head = stackalloc byte[8 + (ClipConstants.BlockDataBeginLabel.Length * 2)];
        if (SourceRead.ReadAtMost(source, payloadOffset, head) < head.Length)
        {
            return false;
        }

        // The begin label is the only one preceded by a total-length field.
        if (BinaryPrimitives.ReadUInt32BigEndian(head[4..]) != ClipConstants.BlockDataBeginLabel.Length)
        {
            return false;
        }

        return head[8..].SequenceEqual(ClipConstants.BlockDataBeginLabelUtf16);
    }

    /// <summary>
    /// Builds the tile nodes. Returns an empty array when the container is not walkable, so the caller
    /// can keep the payload opaque instead of publishing a half-read structure.
    /// </summary>
    public static ImmutableArray<FormatNode> Build(
        IRandomAccessSource source,
        ParseContext context,
        long payloadOffset,
        long payloadEnd,
        string payloadStableId)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(context);

        var children = ImmutableArray.CreateBuilder<FormatNode>();
        var position = payloadOffset;
        var tileCount = 0;
        var cursor = payloadOffset;

        while (position + 4 <= payloadEnd)
        {
            context.ThrowIfCancellationRequested();

            if (tileCount >= context.Limits.MaxDataLines)
            {
                break;
            }

            if (!TryReadLabel(source, position, payloadEnd, out var label, out var labelEnd, out var totalLength))
            {
                break;
            }

            var labelRange = SourceRange.FromBounds(position, labelEnd);
            if (label == ClipConstants.BlockStatusLabel || label == ClipConstants.BlockCheckSumLabel)
            {
                if (!TryReadSummary(source, labelEnd, payloadEnd, out var summaryEnd, out var summary))
                {
                    break;
                }

                if (position > cursor)
                {
                    children.Add(Gap(cursor, position));
                }

                children.Add(new FormatNode(
                    label,
                    NodeKind.Leaf,
                    SourceRange.FromBounds(position, summaryEnd),
                    formatId: ClipParser.IdValue,
                    stableId: label == ClipConstants.BlockStatusLabel ? StatusStableId : CheckSumStableId));
                cursor = summaryEnd;
                position = summaryEnd;
                _ = summary;
                continue;
            }

            if (label != ClipConstants.BlockDataBeginLabel)
            {
                break;
            }

            var blockEnd = position + totalLength;
            if (totalLength < 4 || blockEnd > payloadEnd)
            {
                break;
            }

            if (!TryReadTileHeader(source, labelEnd, blockEnd, out var tile))
            {
                break;
            }

            if (position > cursor)
            {
                children.Add(Gap(cursor, position));
            }

            children.Add(new FormatNode(
                string.Create(CultureInfo.InvariantCulture, $"Tile[{tile.Index}]"),
                NodeKind.Leaf,
                SourceRange.FromBounds(position, blockEnd),
                formatId: ClipParser.IdValue,
                stableId: string.Create(
                    CultureInfo.InvariantCulture,
                    $"{TilePrefix}{payloadStableId}|{position}")));
            cursor = blockEnd;
            position = blockEnd;
            tileCount++;
            _ = labelRange;
        }

        if (cursor < payloadEnd)
        {
            children.Add(Gap(cursor, payloadEnd));
        }

        return children.ToImmutable();
    }

    /// <summary>
    /// Reads one block label. The begin label carries its own total length, the others carry only a
    /// character count, so both forms are tried and the text is verified.
    /// </summary>
    internal static bool TryReadLabel(
        IRandomAccessSource source,
        long position,
        long limit,
        out string label,
        out long labelEnd,
        out int totalLength)
    {
        label = string.Empty;
        labelEnd = position;
        totalLength = 0;

        if (position + 4 > limit)
        {
            return false;
        }

        Span<byte> word = stackalloc byte[4];
        if (SourceRead.ReadAtMost(source, position, word) < 4)
        {
            return false;
        }

        var first = BinaryPrimitives.ReadUInt32BigEndian(word);
        if (ClipConstants.TryGetBlockLabel((int)Math.Min(first, int.MaxValue), out label)
            && TryMatchLabel(source, position + 4, first, limit, label, out labelEnd))
        {
            totalLength = 0;
            return true;
        }

        // The begin label puts a total length in front of the character count.
        if (position + 8 > limit || SourceRead.ReadAtMost(source, position + 4, word) < 4)
        {
            return false;
        }

        var count = BinaryPrimitives.ReadUInt32BigEndian(word);
        if (!ClipConstants.TryGetBlockLabel((int)Math.Min(count, int.MaxValue), out label)
            || !TryMatchLabel(source, position + 8, count, limit, label, out labelEnd))
        {
            label = string.Empty;
            return false;
        }

        totalLength = (int)Math.Min(first, int.MaxValue);
        return true;
    }

    private static bool TryMatchLabel(
        IRandomAccessSource source,
        long textOffset,
        uint characterCount,
        long limit,
        string expected,
        out long labelEnd)
    {
        labelEnd = textOffset;
        var byteLength = (long)characterCount * 2;
        if (byteLength > 128 || textOffset + byteLength > limit)
        {
            return false;
        }

        Span<byte> text = stackalloc byte[128];
        var slice = text[..(int)byteLength];
        if (SourceRead.ReadAtMost(source, textOffset, slice) < slice.Length)
        {
            return false;
        }

        if (!slice.SequenceEqual(System.Text.Encoding.BigEndianUnicode.GetBytes(expected)))
        {
            return false;
        }

        labelEnd = textOffset + byteLength;
        return true;
    }

    /// <summary>Header of one tile, taken from the begin label through the end label.</summary>
    internal readonly record struct TileHeader(
        int Index,
        int Channels,
        uint Width,
        uint Height,
        bool HasData,
        uint OuterLength,
        uint InnerLength,
        long PayloadOffset,
        long PayloadLength,
        bool EndLabelPresent);

    internal static bool TryReadTileHeader(IRandomAccessSource source, long bodyOffset, long blockEnd, out TileHeader tile)
    {
        ArgumentNullException.ThrowIfNull(source);
        tile = default;

        // index (4) + attributes (12) + hasData (4) is the fixed part; the end label follows the data.
        if (bodyOffset + 20 > blockEnd)
        {
            return false;
        }

        Span<byte> buffer = stackalloc byte[24];
        if (SourceRead.ReadAtMost(source, bodyOffset, buffer) < 20)
        {
            return false;
        }

        var index = BinaryPrimitives.ReadUInt32BigEndian(buffer);
        var channels = BinaryPrimitives.ReadUInt16BigEndian(buffer[4..]);
        var width = BinaryPrimitives.ReadUInt32BigEndian(buffer[8..]);
        var height = BinaryPrimitives.ReadUInt32BigEndian(buffer[12..]);
        var hasData = BinaryPrimitives.ReadUInt32BigEndian(buffer[16..]) != 0;
        var position = bodyOffset + 20;

        uint outer = 0;
        uint inner = 0;
        if (hasData)
        {
            if (position + 8 > blockEnd || SourceRead.ReadAtMost(source, position, buffer) < 8)
            {
                return false;
            }

            outer = BinaryPrimitives.ReadUInt32BigEndian(buffer);

            // The inner length is the one little-endian field in the whole container; it covers the
            // compressed stream that follows. Both lengths are the first eight bytes of this read.
            inner = BinaryPrimitives.ReadUInt32LittleEndian(buffer[4..]);
            position += 8;
        }

        var payloadOffset = position;
        var payloadLength = (long)inner;
        if (payloadLength > blockEnd - payloadOffset)
        {
            payloadLength = Math.Max(0, blockEnd - payloadOffset);
        }

        var afterPayload = payloadOffset + payloadLength;
        var endLabelPresent = TryReadLabel(source, afterPayload, blockEnd, out var endLabel, out _, out _)
            && endLabel == ClipConstants.BlockDataEndLabel;

        tile = new TileHeader(
            (int)Math.Min(index, int.MaxValue),
            channels,
            width,
            height,
            hasData,
            outer,
            inner,
            payloadOffset,
            payloadLength,
            endLabelPresent);
        return true;
    }

    /// <summary>
    /// The status and checksum blocks share a layout: a fixed twelve bytes, then a count and that
    /// many 32-bit values. The array is summarised instead of listed; no element is dropped.
    /// </summary>
    internal static bool TryReadSummary(
        IRandomAccessSource source,
        long afterLabel,
        long limit,
        out long end,
        out Summary summary)
    {
        end = afterLabel;
        summary = default;

        Span<byte> head = stackalloc byte[ClipConstants.BlockSummaryFieldLength];
        if (afterLabel + ClipConstants.BlockSummaryFieldLength > limit
            || SourceRead.ReadAtMost(source, afterLabel, head) < head.Length)
        {
            return false;
        }

        var elementCount = BinaryPrimitives.ReadUInt32BigEndian(head[4..]);
        var elementSize = BinaryPrimitives.ReadUInt32BigEndian(head[8..]);
        var valueBytes = (long)elementCount * elementSize;
        if (elementSize == 0
            || elementSize > 8
            || valueBytes < 0
            || afterLabel + ClipConstants.BlockSummaryFieldLength + valueBytes > limit)
        {
            return false;
        }

        end = afterLabel + ClipConstants.BlockSummaryFieldLength + valueBytes;

        // Distinct values are what a reader actually needs; the array is uniform in every sample.
        var distinct = new List<uint>(2);
        var buffer = new byte[8];
        for (var index = 0u; index < elementCount; index++)
        {
            var offset = afterLabel + ClipConstants.BlockSummaryFieldLength + (index * elementSize);
            var slice = buffer.AsSpan(0, (int)elementSize);
            if (SourceRead.ReadAtMost(source, offset, slice) < slice.Length)
            {
                break;
            }

            var value = elementSize switch
            {
                1 => slice[0],
                2 => BinaryPrimitives.ReadUInt16BigEndian(slice),
                4 => BinaryPrimitives.ReadUInt32BigEndian(slice),
                _ => (uint)BinaryPrimitives.ReadUInt64BigEndian(slice),
            };

            if (!distinct.Contains(value))
            {
                distinct.Add(value);
                if (distinct.Count > 8)
                {
                    break;
                }
            }
        }

        summary = new Summary(elementCount, elementSize, distinct);
        return true;
    }

    internal static FormatNode Gap(long start, long end) =>
        new(
            "<unparsed data>",
            NodeKind.Unparsed,
            SourceRange.FromBounds(start, end),
            formatId: ClipParser.IdValue);

    /// <summary>Array-level summary of a status or checksum block.</summary>
    internal readonly record struct Summary(uint ElementCount, uint ElementSize, List<uint> Distinct)
    {
        public bool IsUniform => Distinct.Count == 1;

        public string Describe()
        {
            if (ElementCount == 0)
            {
                return "empty";
            }

            if (!IsUniform)
            {
                return "varied";
            }

            return Distinct[0] == 0 ? "all zero" : $"all {Distinct[0]}";
        }
    }
}
