using System.Collections.Immutable;
using System.Globalization;
using UniversalParser.Core.Binary;
using UniversalParser.Core.Formats.Riff;
using UniversalParser.Core.Model;
using UniversalParser.Core.Parsing;

namespace UniversalParser.Core.Formats.Bnk;

/// <summary>
/// Builds the Wwise SoundBank tree from chunk headers and index tables. DATA media entries are
/// bounded by their DIDX ranges and handed to the RIFF document parser so embedded WEM/WAVE files
/// keep their normal RIFF marker tree. HIRC objects are represented by their framing headers only.
/// </summary>
internal sealed class BnkDocumentParser
{
    private readonly ParseContext _context;
    private readonly IRandomAccessSource _source;
    private readonly DiagnosticBag _diagnostics;
    private long _parseStart;
    private long _parseEnd;
    private bool _reportProgress;

    public BnkDocumentParser(ParseContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        _context = context;
        _source = context.Source;
        _diagnostics = context.Diagnostics;
    }

    public FormatNode Parse()
    {
        var fileRange = new SourceRange(0, _source.Length);
        var children = ParseRange(fileRange, reportProgress: true);
        return new FormatNode(
            "Wwise SoundBank (BNK)",
            NodeKind.Container,
            fileRange,
            fileRange,
            children,
            BnkParser.IdValue,
            "bnk-root");
    }

    /// <summary>
    /// Parses a BNK stream embedded in another package (for example a Wwise PCK bank entry)
    /// without wrapping it in the synthetic document root. Offsets stay absolute.
    /// </summary>
    internal static ImmutableArray<FormatNode> ParseEmbedded(ParseContext context, SourceRange range)
    {
        ArgumentNullException.ThrowIfNull(context);
        var parser = new BnkDocumentParser(context);
        return parser.ParseRange(range, reportProgress: false);
    }

    private ImmutableArray<FormatNode> ParseRange(SourceRange range, bool reportProgress)
    {
        _parseStart = range.Offset;
        _parseEnd = range.End;
        _reportProgress = reportProgress;
        var chunks = new List<ChunkInfo>();
        var tail = ReadChunks(chunks);
        var entries = ReadDidxEntries(chunks);
        var children = ImmutableArray.CreateBuilder<FormatNode>(chunks.Count + 1);
        foreach (var chunk in chunks)
        {
            _context.ThrowIfCancellationRequested();
            children.Add(BuildChunkNode(chunk, entries));
        }

        if (tail is not null)
        {
            children.Add(tail);
        }

        return children.ToImmutable();
    }

    private FormatNode? ReadChunks(List<ChunkInfo> chunks)
    {
        var position = _parseStart;
        while (position < _parseEnd)
        {
            _context.ThrowIfCancellationRequested();
            if (_reportProgress)
            {
                _context.ReportProgress("BNK", position, _source.Length);
            }

            if (_parseEnd - position < 8)
            {
                var range = SourceRange.FromBounds(position, _parseEnd);
                _diagnostics.Warning(
                    DiagnosticCodes.TruncatedHeader,
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"{range.Length} trailing byte(s) do not form a complete BNK chunk header."),
                    range);
                return new FormatNode("<trailing data>", NodeKind.Unparsed, range, range);
            }

            if (!BnkRead.TryReadChunkHeader(_source, position, _parseEnd, out var tag, out var size))
            {
                var range = SourceRange.FromBounds(position, _parseEnd);
                _diagnostics.Warning(
                    DiagnosticCodes.TruncatedHeader,
                    "The BNK chunk header could not be read.",
                    range);
                return new FormatNode("<trailing data>", NodeKind.Unparsed, range, range);
            }

            if (IsZeroTag(tag) && LooksLikeZeroFill(position))
            {
                var range = SourceRange.FromBounds(position, _parseEnd);
                _diagnostics.Warning(
                    DiagnosticCodes.InvalidLength,
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"{range.Length:N0} byte(s) of zero fill cannot form a BNK chunk; parsing stopped."),
                    range);
                return new FormatNode("<zero fill>", NodeKind.Unparsed, range, range);
            }

            var payloadStart = position + 8;
            var available = _parseEnd - payloadStart;
            if (size > available)
            {
                var range = SourceRange.FromBounds(position, _parseEnd);
                _diagnostics.Warning(
                    DiagnosticCodes.TruncatedPayload,
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"Chunk '{BnkFormatting.FormatFourCc(tag)}' declares {size} byte(s) but only {available} are available."),
                    range);
                chunks.Add(new ChunkInfo(tag, position, payloadStart, _parseEnd, size, Truncated: true));
                return null;
            }

            var payloadEnd = payloadStart + size;
            chunks.Add(new ChunkInfo(tag, position, payloadStart, payloadEnd, size, Truncated: false));
            position = payloadEnd;
        }

        return null;
    }

    private List<MediaEntry> ReadDidxEntries(List<ChunkInfo> chunks)
    {
        var entries = new List<MediaEntry>();
        ChunkInfo? didx = null;
        foreach (var chunk in chunks)
        {
            if (chunk.Tag == "DIDX")
            {
                didx = chunk;
                break;
            }
        }

        if (didx is not { } header)
        {
            return entries;
        }

        var payloadLength = header.PayloadEnd - header.PayloadStart;
        var declaredRows = payloadLength / 12;
        if (payloadLength % 12 != 0)
        {
            var remainder = payloadLength % 12;
            _diagnostics.Warning(
                DiagnosticCodes.SchemaMismatch,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"DIDX payload has {remainder} trailing byte(s) that do not form a complete 12-byte entry."),
                new SourceRange(header.PayloadEnd - remainder, remainder));
        }

        var rows = (int)Math.Min(declaredRows, _context.Limits.MaxDataLines);
        if (declaredRows > rows)
        {
            _diagnostics.Warning(
                DiagnosticCodes.LimitRecords,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"DIDX declares {declaredRows} entries; only the first {rows} are read."),
                new SourceRange(header.PayloadStart, payloadLength));
        }

        Span<byte> entry = stackalloc byte[12];
        for (var index = 0; index < rows; index++)
        {
            _context.ThrowIfCancellationRequested();
            var entryOffset = header.PayloadStart + ((long)index * 12);
            if (BnkRead.ReadAtMost(_source, entryOffset, entry) < entry.Length)
            {
                _diagnostics.Warning(
                    DiagnosticCodes.TruncatedPayload,
                    $"DIDX entry {index} is truncated.",
                    new SourceRange(entryOffset, header.PayloadEnd - entryOffset));
                break;
            }

            entries.Add(new MediaEntry(
                index,
                BnkRead.UInt32(entry, 0),
                BnkRead.UInt32(entry, 4),
                BnkRead.UInt32(entry, 8),
                entryOffset));
        }

        return entries;
    }

    private FormatNode BuildChunkNode(ChunkInfo chunk, List<MediaEntry> entries)
    {
        var name = BnkFormatting.FormatFourCc(chunk.Tag);
        var range = SourceRange.FromBounds(chunk.Start, chunk.PayloadEnd);
        var payloadRange = new SourceRange(chunk.PayloadStart, chunk.PayloadEnd - chunk.PayloadStart);
        var stableId = string.Create(CultureInfo.InvariantCulture, $"bnk:chunk:{chunk.Start}");
        return chunk.Tag switch
        {
            "BKHD" or "DIDX" => new FormatNode(
                name,
                NodeKind.Leaf,
                range,
                payloadRange,
                formatId: BnkParser.IdValue,
                stableId: stableId),
            "DATA" => new FormatNode(
                name,
                NodeKind.Container,
                range,
                payloadRange,
                BuildDataChildren(chunk, entries),
                BnkParser.IdValue,
                stableId),
            "HIRC" when chunk.PayloadEnd - chunk.PayloadStart >= 4 => BuildHircNode(chunk, name, range, stableId),
            "HIRC" => new FormatNode(
                name,
                NodeKind.Leaf,
                range,
                payloadRange,
                formatId: BnkParser.IdValue,
                stableId: stableId),
            _ => new FormatNode(
                name,
                NodeKind.Unparsed,
                range,
                payloadRange,
                formatId: BnkParser.IdValue,
                stableId: stableId),
        };
    }

    private FormatNode BuildHircNode(ChunkInfo chunk, string name, SourceRange range, string stableId)
    {
        var children = BuildHircChildren(chunk);
        var childRange = new SourceRange(
            chunk.PayloadStart + 4,
            chunk.PayloadEnd - (chunk.PayloadStart + 4));
        return new FormatNode(
            name,
            NodeKind.Container,
            range,
            childRange,
            children,
            BnkParser.IdValue,
            stableId);
    }

    private ImmutableArray<FormatNode> BuildDataChildren(ChunkInfo chunk, List<MediaEntry> entries)
    {
        var children = ImmutableArray.CreateBuilder<FormatNode>();
        var payloadLength = chunk.PayloadEnd - chunk.PayloadStart;
        if (payloadLength <= 0)
        {
            return children.ToImmutable();
        }

        if (entries.Count == 0)
        {
            var range = new SourceRange(chunk.PayloadStart, payloadLength);
            children.Add(new FormatNode("<unparsed data>", NodeKind.Unparsed, range, range));
            return children.ToImmutable();
        }

        var ordered = entries
            .OrderBy(static entry => entry.Offset)
            .ThenBy(static entry => entry.Index)
            .ToList();
        var cursor = 0L;
        foreach (var entry in ordered)
        {
            _context.ThrowIfCancellationRequested();
            var offset = (long)entry.Offset;
            var size = (long)entry.Size;
            var entryRange = new SourceRange(entry.DidxEntryOffset, 12);
            if (size <= 0 || offset >= payloadLength)
            {
                _diagnostics.Warning(
                    DiagnosticCodes.InvalidLength,
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"Media entry {entry.Index} (id 0x{entry.MediaId:X8}) lies outside the DATA payload."),
                    entryRange);
                continue;
            }

            if (offset < cursor)
            {
                _diagnostics.Warning(
                    DiagnosticCodes.InvalidLength,
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"Media entry {entry.Index} overlaps the previous DATA range."),
                    entryRange);
                continue;
            }

            if (offset > cursor)
            {
                AddDataGap(children, chunk.PayloadStart + cursor, chunk.PayloadStart + offset);
            }

            var declaredEnd = offset + size;
            if (declaredEnd > payloadLength)
            {
                _diagnostics.Warning(
                    DiagnosticCodes.TruncatedPayload,
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"Media entry {entry.Index} declares {size} byte(s) but only {payloadLength - offset} are available in DATA."),
                    new SourceRange(chunk.PayloadStart + offset, payloadLength - offset));
            }

            var clampedEnd = Math.Min(declaredEnd, payloadLength);
            var mediaRange = new SourceRange(chunk.PayloadStart + offset, clampedEnd - offset);
            children.Add(BuildMediaNode(entry, mediaRange));
            cursor = clampedEnd;
        }

        if (cursor < payloadLength)
        {
            AddDataGap(children, chunk.PayloadStart + cursor, chunk.PayloadEnd);
        }

        return children.ToImmutable();
    }

    private FormatNode BuildMediaNode(MediaEntry entry, SourceRange mediaRange)
    {
        var name = string.Create(CultureInfo.InvariantCulture, $"Media[{entry.Index}]");
        var stableId = string.Create(
            CultureInfo.InvariantCulture,
            $"bnk:media:{entry.Index}:{entry.DidxEntryOffset}");
        if (mediaRange.Length >= 4 && IsRiffFamily(mediaRange.Offset))
        {
            var children = RiffDocumentParser.ParseEmbedded(_context, mediaRange).ToBuilder();
            var coveredEnd = children.Count > 0 ? children[^1].Range.End : mediaRange.Offset;
            if (coveredEnd < mediaRange.End)
            {
                AddDataGap(children, coveredEnd, mediaRange.End);
            }
            else if (coveredEnd > mediaRange.End)
            {
                // The RIFF parser never returns a node past its supplied range; keep the guard
                // explicit so a future change cannot silently break tree coverage.
                _diagnostics.Warning(
                    DiagnosticCodes.InvalidLength,
                    "Embedded RIFF range exceeds its media entry.",
                    mediaRange);
            }

            return new FormatNode(
                name,
                NodeKind.Container,
                mediaRange,
                mediaRange,
                children.ToImmutable(),
                BnkParser.IdValue,
                stableId);
        }

        _diagnostics.Warning(
            DiagnosticCodes.InvalidSignature,
            string.Create(
                CultureInfo.InvariantCulture,
                $"Media entry {entry.Index} does not start with a RIFF family signature."),
            mediaRange);
        var unparsed = ImmutableArray.Create(new FormatNode(
            "<unparsed data>",
            NodeKind.Unparsed,
            mediaRange,
            mediaRange));
        return new FormatNode(
            name,
            NodeKind.Container,
            mediaRange,
            mediaRange,
            unparsed,
            BnkParser.IdValue,
            stableId);
    }

    private ImmutableArray<FormatNode> BuildHircChildren(ChunkInfo chunk)
    {
        var children = ImmutableArray.CreateBuilder<FormatNode>();
        if (!BnkRead.TryReadUInt32(_source, chunk.PayloadStart, chunk.PayloadEnd, out var declaredObjects))
        {
            return children.ToImmutable();
        }

        var declaredRows = (long)declaredObjects;
        var rows = (int)Math.Min(declaredRows, _context.Limits.MaxDataLines);
        if (declaredRows > rows)
        {
            _diagnostics.Warning(
                DiagnosticCodes.LimitRecords,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"HIRC declares {declaredRows} object(s); only the first {rows} are read."),
                new SourceRange(chunk.PayloadStart, 4));
        }

        var position = chunk.PayloadStart + 4;
        Span<byte> header = stackalloc byte[5];
        for (var index = 0; index < rows; index++)
        {
            _context.ThrowIfCancellationRequested();
            var available = chunk.PayloadEnd - position;
            if (available < 5)
            {
                _diagnostics.Warning(
                    DiagnosticCodes.TruncatedPayload,
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"HIRC object {index} header is truncated."),
                    new SourceRange(position, available));
                AddHircRemainder(children, position, chunk.PayloadEnd);
                position = chunk.PayloadEnd;
                break;
            }

            if (BnkRead.ReadAtMost(_source, position, header) < header.Length)
            {
                AddHircRemainder(children, position, chunk.PayloadEnd);
                position = chunk.PayloadEnd;
                break;
            }

            var type = header[0];
            var objectSize = (long)BnkRead.UInt32(header, 1);
            var total = 5 + objectSize;
            if (total > available)
            {
                _diagnostics.Warning(
                    DiagnosticCodes.TruncatedPayload,
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"HIRC object {index} declares {objectSize} byte(s) but only {available - 5} are available."),
                    new SourceRange(position, available));
                children.Add(new FormatNode(
                    BnkFormatting.HircTypeName(type),
                    NodeKind.Leaf,
                    new SourceRange(position, available),
                    formatId: BnkParser.IdValue,
                    stableId: string.Create(
                        CultureInfo.InvariantCulture,
                        $"bnk:hirc:{type}:{position}")));
                position = chunk.PayloadEnd;
                break;
            }

            children.Add(new FormatNode(
                BnkFormatting.HircTypeName(type),
                NodeKind.Leaf,
                new SourceRange(position, total),
                formatId: BnkParser.IdValue,
                stableId: string.Create(
                    CultureInfo.InvariantCulture,
                    $"bnk:hirc:{type}:{position}")));
            position += total;
        }

        if (position < chunk.PayloadEnd)
        {
            if (rows >= declaredRows)
            {
                _diagnostics.Warning(
                    DiagnosticCodes.SchemaMismatch,
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"{chunk.PayloadEnd - position} trailing byte(s) follow the {rows} declared HIRC object(s)."),
                    new SourceRange(position, chunk.PayloadEnd - position));
            }

            AddHircRemainder(children, position, chunk.PayloadEnd);
        }

        return children.ToImmutable();
    }

    private static void AddHircRemainder(ImmutableArray<FormatNode>.Builder children, long start, long end)
    {
        if (start >= end)
        {
            return;
        }

        var range = SourceRange.FromBounds(start, end);
        children.Add(new FormatNode("<unparsed data>", NodeKind.Unparsed, range, range));
    }

    private void AddDataGap(ImmutableArray<FormatNode>.Builder children, long start, long end)
    {
        if (start >= end)
        {
            return;
        }

        var range = SourceRange.FromBounds(start, end);
        var isPadding = IsAllZero(start, end);
        children.Add(new FormatNode(
            isPadding ? "<padding>" : "<unparsed data>",
            isPadding ? NodeKind.Padding : NodeKind.Unparsed,
            range,
            range));
    }

    private bool IsRiffFamily(long offset)
    {
        Span<byte> signature = stackalloc byte[4];
        if (BnkRead.ReadAtMost(_source, offset, signature) < signature.Length)
        {
            return false;
        }

        var tag = BnkFormatting.DecodeFourCc(signature);
        return tag is "RIFF" or "RIFX" or "RF64" or "BW64";
    }

    private bool IsAllZero(long start, long end)
    {
        Span<byte> buffer = stackalloc byte[256];
        var position = start;
        while (position < end)
        {
            _context.ThrowIfCancellationRequested();
            var count = (int)Math.Min(buffer.Length, end - position);
            var read = BnkRead.ReadAtMost(_source, position, buffer[..count]);
            if (read <= 0)
            {
                return false;
            }

            for (var index = 0; index < read; index++)
            {
                if (buffer[index] != 0)
                {
                    return false;
                }
            }

            position += read;
        }

        return true;
    }

    private bool LooksLikeZeroFill(long position)
    {
        var count = (int)Math.Min(512, _parseEnd - position);
        if (count <= 0)
        {
            return false;
        }

        Span<byte> probe = stackalloc byte[512];
        var read = BnkRead.ReadAtMost(_source, position, probe[..count]);
        return read > 0 && probe[..read].IndexOfAnyExcept((byte)0) < 0;
    }

    private static bool IsZeroTag(string tag)
    {
        foreach (var value in tag)
        {
            if (value != '\0')
            {
                return false;
            }
        }

        return tag.Length > 0;
    }

    private readonly record struct ChunkInfo(
        string Tag,
        long Start,
        long PayloadStart,
        long PayloadEnd,
        uint DeclaredSize,
        bool Truncated);

    private readonly record struct MediaEntry(
        int Index,
        uint MediaId,
        uint Offset,
        uint Size,
        long DidxEntryOffset);
}
