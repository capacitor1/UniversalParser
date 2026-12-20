using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Globalization;
using UniversalParser.Core.Binary;
using UniversalParser.Core.Model;
using UniversalParser.Core.Parsing;

namespace UniversalParser.Core.Formats.Cri;

/// <summary>
/// Builds the CRI USM (Sofdec2) chunk tree. Only the 0x18-byte chunk headers are read while
/// walking, so a multi-gigabyte movie costs one header read per chunk. The leading CRID header and
/// every header/seek chunk carry an <c>@UTF</c> table; those tables become child nodes so their
/// rows stay navigable instead of being flattened into one field list.
/// </summary>
internal sealed class CriUsmDocumentParser : IDisposable
{
    private readonly ParseContext _context;
    private readonly IRandomAccessSource _source;
    private readonly BufferedReadSource? _window;
    private readonly DiagnosticBag _diagnostics;

    public CriUsmDocumentParser(ParseContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        _context = context;
        _window = context.Source.Length >= BufferedReadSource.MinimumLength
            ? new BufferedReadSource(context.Source)
            : null;
        _source = _window ?? context.Source;
        _diagnostics = context.Diagnostics;
    }

    public void Dispose() => _window?.Dispose();

    public FormatNode Parse()
    {
        var children = ImmutableArray.CreateBuilder<FormatNode>();
        var position = 0L;
        var chunkCount = 0;
        var dataChunkCount = 0;
        var streamChannels = new Dictionary<(string Id, int Channel), int>();

        while (position + CriUsmConstants.ChunkHeaderLength <= _source.Length)
        {
            _context.ThrowIfCancellationRequested();
            _context.ReportProgress("USM", position, _source.Length);

            if (!CriUsmChunkHeader.TryRead(_source, position, _source.Length, out var header))
            {
                AddUnparsed(
                    children,
                    position,
                    _source.Length,
                    DiagnosticCodes.TruncatedHeader,
                    $"{_source.Length - position:N0} trailing byte(s) cannot form a USM chunk header.");
                position = _source.Length;
                break;
            }

            if (!header.IsLengthValid)
            {
                _diagnostics.Warning(
                    DiagnosticCodes.InvalidLength,
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"Chunk '{header.IdText}' declares {header.Length} byte(s), which is smaller than its own header."),
                    SourceRange.FromBounds(position, Math.Min(_source.Length, position + CriUsmConstants.ChunkHeaderLength)));
                AddUnparsed(
                    children,
                    position,
                    _source.Length,
                    DiagnosticCodes.InvalidLength,
                    "The chunk length does not advance past its header; the remainder is unparsed.");
                position = _source.Length;
                break;
            }

            if (!header.IsComplete)
            {
                _diagnostics.Warning(
                    DiagnosticCodes.TruncatedPayload,
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"Chunk '{header.IdText}' declares {header.TotalLength} byte(s) but only {_source.Length - position} are available."),
                    SourceRange.FromBounds(position, _source.Length));
            }

            // A truncated final chunk must not produce a node that reaches past the source end;
            // clamp it to the readable bytes so tree validation stays satisfied.
            var chunkEnd = header.IsComplete ? header.End : _source.Length;
            if (chunkEnd <= position)
            {
                chunkEnd = _source.Length;
            }

            if (header.Type == CriUsmConstants.ChunkTypeData && CriUsmConstants.IsStreamChunk(header.Id.Span))
            {
                var key = (header.IdText, header.Channel);
                streamChannels[key] = streamChannels.TryGetValue(key, out var count) ? count + 1 : 1;
                dataChunkCount++;
            }

            var utfChildren = BuildUtfChildren(header, chunkEnd);
            var isContainer = utfChildren.Length > 0;
            children.Add(new FormatNode(
                CriUsmConstants.GetChunkName(header.Id.Span),
                isContainer ? NodeKind.Container : NodeKind.Leaf,
                SourceRange.FromBounds(position, chunkEnd),
                new SourceRange(header.PayloadOffset, Math.Max(0, chunkEnd - header.PayloadOffset)),
                utfChildren,
                CriUsmParser.IdValue,
                string.Create(CultureInfo.InvariantCulture, $"usm:chunk:{position}")));

            chunkCount++;
            if (!header.IsComplete)
            {
                position = _source.Length;
                break;
            }

            // The declared chunk length excludes the 8-byte signature/length prefix and includes
            // header, payload and padding, so the next chunk starts at End.
            position = chunkEnd;
        }

        if (position < _source.Length && chunkCount > 0)
        {
            AddUnparsed(
                children,
                position,
                _source.Length,
                DiagnosticCodes.TrailingData,
                $"{_source.Length - position:N0} byte(s) after the last complete chunk are not part of any chunk.");
        }

        if (chunkCount == 0)
        {
            _diagnostics.Warning(
                DiagnosticCodes.TruncatedChild,
                "No USM chunk was found.",
                new SourceRange(0, _source.Length));
        }

        var range = new SourceRange(0, _source.Length);
        return new FormatNode(
            CriUsmParser.DisplayNameValue,
            NodeKind.Container,
            range,
            range,
            children.ToImmutable(),
            CriUsmParser.IdValue,
            "usm-root");
    }

    /// <summary>
    /// Header and seek chunks carry an <c>@UTF</c> table right after their own header. The table is
    /// validated here and added as a child so the tree shows the table name without a second pass.
    /// The table node owns the chunk payload range so any trailing alignment bytes inside the chunk
    /// are still covered by an explicit node.
    /// </summary>
    private ImmutableArray<FormatNode> BuildUtfChildren(in CriUsmChunkHeader header, long chunkEnd)
    {
        if (header.Type is not (CriUsmConstants.ChunkTypeHeader or CriUsmConstants.ChunkTypeSeek))
        {
            return ImmutableArray<FormatNode>.Empty;
        }

        var payloadRange = new SourceRange(header.PayloadOffset, Math.Max(0, chunkEnd - header.PayloadOffset));
        if (!CriUtfTable.TryRead(_context, header.PayloadOffset, chunkEnd, out var table, out var error) || table is null)
        {
            // A comment chunk (type 2) legitimately holds plain text, not a table.
            if (error is not null)
            {
                _context.Diagnostics.Note(
                    DiagnosticCodes.UnparsedPayload,
                    string.Create(CultureInfo.InvariantCulture, $"The chunk payload is not a readable @UTF table: {error}"),
                    payloadRange);
            }

            return ImmutableArray.Create(new FormatNode(
                "<unparsed data>",
                NodeKind.Unparsed,
                payloadRange,
                formatId: CriUsmParser.IdValue));
        }

        var tableRange = new SourceRange(table.Offset, table.TableLength);
        var builder = ImmutableArray.CreateBuilder<FormatNode>();
        builder.Add(new FormatNode(
            "CriTable",
            NodeKind.Leaf,
            tableRange,
            formatId: CriUsmParser.IdValue,
            stableId: string.Create(CultureInfo.InvariantCulture, $"usm:utf:{table.Offset}")));

        // Chunk payloads can carry alignment bytes after the table; keep them visible.
        var remainingStart = tableRange.End;
        if (remainingStart < payloadRange.End)
        {
            builder.Add(new FormatNode(
                "<padding>",
                NodeKind.Padding,
                SourceRange.FromBounds(remainingStart, payloadRange.End),
                formatId: CriUsmParser.IdValue));
        }

        return builder.ToImmutable();
    }

    private void AddUnparsed(
        ImmutableArray<FormatNode>.Builder children,
        long start,
        long end,
        string code,
        string message)
    {
        if (start < end)
        {
            children.Add(new FormatNode(
                "<unparsed data>",
                NodeKind.Unparsed,
                SourceRange.FromBounds(start, end)));
        }

        _diagnostics.Warning(code, message, SourceRange.FromBounds(start, end));
    }
}

/// <summary>One parsed USM chunk prefix.</summary>
internal readonly record struct CriUsmChunkHeader(
    long Offset,
    long Length,
    string IdText,
    ReadOnlyMemory<byte> Id,
    int HeaderLength,
    int PaddingLength,
    int Channel,
    ushort Type,
    uint FrameTime,
    uint FrameRate,
    long PayloadOffset,
    long TotalLength,
    long End,
    bool IsComplete,
    bool IsLengthValid)
{
    public static bool TryRead(
        IRandomAccessSource source,
        long offset,
        long limit,
        out CriUsmChunkHeader header)
    {
        ArgumentNullException.ThrowIfNull(source);
        header = default;
        if (limit - offset < CriUsmConstants.ChunkHeaderLength)
        {
            return false;
        }

        Span<byte> raw = stackalloc byte[CriUsmConstants.ChunkHeaderLength];
        if (SourceRead.ReadAtMost(source, offset, raw) < raw.Length)
        {
            return false;
        }

        // 0x00 chunk signature, 0x04 payload size (excluding the 8-byte prefix),
        // 0x08 header size, 0x0A padding size, 0x0C channel, 0x0E chunk type,
        // 0x10 frame time, 0x14 frame rate, 0x18 reserved.
        var length = BinaryPrimitives.ReadUInt32BigEndian(raw[4..]);
        var headerLength = BinaryPrimitives.ReadUInt16BigEndian(raw[8..]);
        var padding = BinaryPrimitives.ReadUInt16BigEndian(raw[0x0A..]);
        var channel = raw[0x0C];
        var type = BinaryPrimitives.ReadUInt16BigEndian(raw[0x0E..]);
        var frameTime = BinaryPrimitives.ReadUInt32BigEndian(raw[0x10..]);
        var frameRate = BinaryPrimitives.ReadUInt32BigEndian(raw[0x14..]);

        var total = 8L + length;
        var fits = offset + total <= limit;
        // The 8-byte prefix is outside the declared payload size, so a chunk shorter than 16 bytes
        // cannot hold its own header and would not advance the walk.
        var validLength = length >= headerLength + (long)padding;

        // The header-size field excludes the 8-byte signature/length prefix, so the payload starts
        // at offset + 8 + headerSize. The CRID header keeps an extra 8-byte zero gap in practice,
        // which is covered by the same formula.
        header = new CriUsmChunkHeader(
            offset,
            length,
            CriUtfFormatting.FormatChunkId(raw[..4]),
            raw[..4].ToArray(),
            headerLength,
            padding,
            channel,
            type,
            frameTime,
            frameRate,
            offset + 8 + headerLength,
            total,
            offset + total,
            fits,
            validLength);
        return true;
    }
}
