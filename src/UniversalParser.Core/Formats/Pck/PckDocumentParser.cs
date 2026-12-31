using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Globalization;
using UniversalParser.Core.Binary;
using UniversalParser.Core.Formats.Bnk;
using UniversalParser.Core.Formats.Riff;
using UniversalParser.Core.Model;
using UniversalParser.Core.Parsing;

namespace UniversalParser.Core.Formats.Pck;

/// <summary>
/// Builds the PCK tree from the AKPK header tables and data section. Bank entries are handed to
/// the BNK document parser and stream/external entries to the RIFF document parser, both bounded
/// to the entry range. All uncovered header/data bytes remain explicit synthetic nodes.
/// </summary>
internal sealed class PckDocumentParser
{
    private readonly ParseContext _context;
    private readonly IRandomAccessSource _source;
    private readonly DiagnosticBag _diagnostics;

    public PckDocumentParser(ParseContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        _context = context;
        _source = context.Source;
        _diagnostics = context.Diagnostics;
    }

    public FormatNode Parse()
    {
        var fileRange = new SourceRange(0, _source.Length);
        if (!TryReadHeader(out var header))
        {
            return CreateFailureRoot(fileRange);
        }

        var entries = new List<PckEntry>();
        var headerChildren = BuildHeaderChildren(header, entries);
        var headerRange = new SourceRange(0, header.HeaderEnd);
        var headerNode = new FormatNode(
            "Header",
            NodeKind.Container,
            headerRange,
            headerRange,
            headerChildren,
            PckParser.IdValue,
            "pck:header-container");
        var dataNode = BuildDataNode(header, entries);
        return new FormatNode(
            "Wwise File Package (PCK)",
            NodeKind.Container,
            fileRange,
            fileRange,
            [headerNode, dataNode],
            PckParser.IdValue,
            "pck-root");
    }

    private static FormatNode CreateFailureRoot(SourceRange fileRange)
    {
        var children = ImmutableArray.CreateBuilder<FormatNode>();
        if (fileRange.Length > 0)
        {
            children.Add(new FormatNode("<unparsed data>", NodeKind.Unparsed, fileRange, fileRange));
        }

        return new FormatNode(
            "Wwise File Package (PCK)",
            NodeKind.Container,
            fileRange,
            fileRange,
            children.ToImmutable(),
            PckParser.IdValue,
            "pck-root");
    }

    private bool TryReadHeader(out HeaderInfo header)
    {
        header = default;
        if (_source.Length < 4)
        {
            _diagnostics.Warning(
                DiagnosticCodes.TruncatedHeader,
                "The PCK header is shorter than its 'AKPK' signature.",
                new SourceRange(0, _source.Length));
            return false;
        }

        Span<byte> prefix = stackalloc byte[PckRead.PrefixLength];
        var prefixLength = (int)Math.Min(_source.Length, prefix.Length);
        var read = PckRead.ReadAtMost(_source, 0, prefix[..prefixLength]);
        if (read < 4
            || prefix[0] != (byte)'A'
            || prefix[1] != (byte)'K'
            || prefix[2] != (byte)'P'
            || prefix[3] != (byte)'K')
        {
            _diagnostics.Warning(
                DiagnosticCodes.InvalidSignature,
                "The file does not start with the 'AKPK' package signature.",
                new SourceRange(0, Math.Min(_source.Length, 4)));
            return false;
        }

        if (read < prefix.Length)
        {
            _diagnostics.Warning(
                DiagnosticCodes.TruncatedHeader,
                "'AKPK' package header is truncated.",
                new SourceRange(0, _source.Length));
            return false;
        }

        var headerSize = BinaryPrimitives.ReadUInt32LittleEndian(prefix[4..]);
        var version = BinaryPrimitives.ReadUInt32LittleEndian(prefix[8..]);
        var languagesSize = BinaryPrimitives.ReadUInt32LittleEndian(prefix[12..]);
        var banksSize = BinaryPrimitives.ReadUInt32LittleEndian(prefix[16..]);
        var streamsSize = BinaryPrimitives.ReadUInt32LittleEndian(prefix[20..]);
        var tableBytes = (long)languagesSize + banksSize + streamsSize;

        var hasExternals = false;
        var externalsSize = 0U;
        if (_source.Length >= PckRead.ModernHeaderLength)
        {
            _ = PckRead.TryReadUInt32(_source, 24, _source.Length, out var candidateExternalsSize);
            if (headerSize == tableBytes + 16)
            {
                hasExternals = false;
            }
            else
            {
                hasExternals = true;
                externalsSize = candidateExternalsSize;
                if (headerSize != tableBytes + externalsSize + 20)
                {
                    _diagnostics.Warning(
                        DiagnosticCodes.SchemaMismatch,
                        string.Create(
                            CultureInfo.InvariantCulture,
                            $"PCK header sizes do not add up: headerSize={headerSize}, tables={tableBytes}, externalsSize={externalsSize}."),
                        new SourceRange(0, PckRead.ModernHeaderLength));
                }
            }
        }
        else if (headerSize != tableBytes + 16)
        {
            _diagnostics.Warning(
                DiagnosticCodes.TruncatedHeader,
                "PCK header is too short to contain its external table size.",
                new SourceRange(0, _source.Length));
            return false;
        }

        var fieldLength = hasExternals ? PckRead.ModernHeaderLength : PckRead.OldHeaderLength;
        if (_source.Length < fieldLength)
        {
            _diagnostics.Warning(
                DiagnosticCodes.TruncatedHeader,
                "PCK header fields are truncated.",
                new SourceRange(0, _source.Length));
            return false;
        }

        long headerEnd;
        if (headerSize > _source.Length - 8)
        {
            _diagnostics.Warning(
                DiagnosticCodes.TruncatedPayload,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"PCK header declares {headerSize} byte(s) but only {_source.Length - 8} are available."),
                new SourceRange(0, _source.Length));
            headerEnd = _source.Length;
        }
        else
        {
            headerEnd = 8L + headerSize;
            if (headerEnd < fieldLength)
            {
                _diagnostics.Warning(
                    DiagnosticCodes.InvalidLength,
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"PCK headerSize {headerSize} is smaller than its {fieldLength}-byte field header."),
                    new SourceRange(0, fieldLength));
                headerEnd = fieldLength;
            }
        }

        if (version != 1)
        {
            _diagnostics.Warning(
                DiagnosticCodes.UnsupportedVersion,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"PCK version {version} is not supported; the header is read with the version 1 layout."),
                new SourceRange(4, 8));
        }

        header = new HeaderInfo(
            headerSize,
            version,
            languagesSize,
            banksSize,
            streamsSize,
            externalsSize,
            hasExternals,
            fieldLength,
            headerEnd);
        return true;
    }

    private ImmutableArray<FormatNode> BuildHeaderChildren(HeaderInfo header, List<PckEntry> entries)
    {
        var children = ImmutableArray.CreateBuilder<FormatNode>();
        var fieldRange = new SourceRange(0, header.FieldLength);
        children.Add(new FormatNode(
            "PackageHeader",
            NodeKind.Leaf,
            fieldRange,
            fieldRange,
            formatId: PckParser.IdValue,
            stableId: "pck:header"));

        var position = (long)header.FieldLength;
        position = AppendTable(children, position, header.HeaderEnd, header.LanguagesSize, "Languages", static (range, stableId) =>
            new FormatNode("Languages", NodeKind.Leaf, range, range, formatId: PckParser.IdValue, stableId: stableId),
            "pck:languages");
        position = AppendIndexTable(children, position, header.HeaderEnd, header.BanksSize, PckEntryKind.Bank, entries);
        position = AppendIndexTable(children, position, header.HeaderEnd, header.StreamsSize, PckEntryKind.Stream, entries);
        if (header.HasExternals)
        {
            position = AppendIndexTable(children, position, header.HeaderEnd, header.ExternalsSize, PckEntryKind.External, entries);
        }

        if (position < header.HeaderEnd)
        {
            AddGap(children, position, header.HeaderEnd);
        }

        return children.ToImmutable();
    }

    private long AppendTable(
        ImmutableArray<FormatNode>.Builder children,
        long position,
        long headerEnd,
        uint declaredSize,
        string name,
        Func<SourceRange, string, FormatNode> factory,
        string stableId)
    {
        var available = Math.Max(0, headerEnd - position);
        var actualSize = Math.Min(declaredSize, available);
        if (declaredSize > available)
        {
            _diagnostics.Warning(
                DiagnosticCodes.TruncatedPayload,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"Table '{name}' declares {declaredSize} byte(s) but only {available} are available in the header."),
                new SourceRange(position, actualSize));
        }

        var range = new SourceRange(position, actualSize);
        children.Add(factory(range, stableId));
        return position + actualSize;
    }

    private long AppendIndexTable(
        ImmutableArray<FormatNode>.Builder children,
        long position,
        long headerEnd,
        uint declaredSize,
        PckEntryKind kind,
        List<PckEntry> entries)
    {
        var name = PckFormatting.IndexNodeName(kind);
        var available = Math.Max(0, headerEnd - position);
        var actualSize = Math.Min(declaredSize, available);
        if (declaredSize > available)
        {
            _diagnostics.Warning(
                DiagnosticCodes.TruncatedPayload,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"Table '{name}' declares {declaredSize} byte(s) but only {available} are available in the header."),
                new SourceRange(position, actualSize));
        }

        var range = new SourceRange(position, actualSize);
        children.Add(BuildIndexNode(kind, range, entries));
        return position + actualSize;
    }

    private FormatNode BuildIndexNode(PckEntryKind kind, SourceRange range, List<PckEntry> entries)
    {
        var token = PckFormatting.KindToken(kind);
        var stableId = string.Create(CultureInfo.InvariantCulture, $"pck:index:{token}");
        if (range.Length < 4)
        {
            _diagnostics.Warning(
                DiagnosticCodes.TruncatedPayload,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"'{PckFormatting.IndexTitle(kind)}' is shorter than its 4-byte entry count."),
                range);
            return new FormatNode(
                PckFormatting.IndexNodeName(kind),
                NodeKind.Leaf,
                range,
                range,
                formatId: PckParser.IdValue,
                stableId: stableId);
        }

        _ = PckRead.TryReadUInt32(_source, range.Offset, range.End, out var declaredCount);
        var entrySize = PckFormatting.EntrySize(kind);
        var maxFit = (range.Length - 4) / entrySize;
        var rows = (int)Math.Min(declaredCount, (long)_context.Limits.MaxDataLines);
        if (declaredCount > rows)
        {
            _diagnostics.Warning(
                DiagnosticCodes.LimitRecords,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"'{PckFormatting.IndexTitle(kind)}' declares {declaredCount} entries; only the first {rows} are read."),
                new SourceRange(range.Offset, 4));
        }

        if (rows > maxFit)
        {
            _diagnostics.Warning(
                DiagnosticCodes.TruncatedPayload,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"'{PckFormatting.IndexTitle(kind)}' declares {declaredCount} entries but only {maxFit} fit in the table."),
                range);
            rows = (int)maxFit;
        }

        var entryChildren = ImmutableArray.CreateBuilder<FormatNode>();
        for (var index = 0; index < rows; index++)
        {
            _context.ThrowIfCancellationRequested();
            var entryOffset = range.Offset + 4 + ((long)index * entrySize);
            if (!PckRead.TryReadEntry(_source, entryOffset, range.End, kind, index, entryOffset, out var entry))
            {
                _diagnostics.Warning(
                    DiagnosticCodes.TruncatedPayload,
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"'{PckFormatting.IndexTitle(kind)}' entry {index} is truncated."),
                    new SourceRange(entryOffset, range.End - entryOffset));
                break;
            }

            entries.Add(entry);
            entryChildren.Add(new FormatNode(
                PckFormatting.IndexEntryName(kind, index),
                NodeKind.Leaf,
                new SourceRange(entryOffset, entrySize),
                formatId: PckParser.IdValue,
                stableId: string.Create(CultureInfo.InvariantCulture, $"pck:index:{token}:{entryOffset}")));
        }

        var consumedEnd = range.Offset + 4 + ((long)entryChildren.Count * entrySize);
        if (consumedEnd < range.End)
        {
            if (entryChildren.Count >= declaredCount)
            {
                _diagnostics.Warning(
                    DiagnosticCodes.SchemaMismatch,
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"'{PckFormatting.IndexTitle(kind)}' has {range.End - consumedEnd} trailing byte(s) after its declared entries."),
                    new SourceRange(consumedEnd, range.End - consumedEnd));
            }

            AddGap(entryChildren, consumedEnd, range.End);
        }

        var payloadRange = new SourceRange(range.Offset + 4, range.Length - 4);
        return new FormatNode(
            PckFormatting.IndexNodeName(kind),
            NodeKind.Container,
            range,
            payloadRange,
            entryChildren.ToImmutable(),
            PckParser.IdValue,
            stableId);
    }

    private FormatNode BuildDataNode(HeaderInfo header, List<PckEntry> entries)
    {
        var dataStart = header.HeaderEnd;
        var dataRange = new SourceRange(dataStart, _source.Length - dataStart);
        var children = ImmutableArray.CreateBuilder<FormatNode>();
        var candidates = new List<DataRangeInfo>();
        foreach (var entry in entries)
        {
            _context.ThrowIfCancellationRequested();
            if (entry.BlockSize == 0)
            {
                _diagnostics.Warning(
                    DiagnosticCodes.InvalidLength,
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"Entry {PckFormatting.KindToken(entry.Kind)}[{entry.Index}] has blockSize 0; using 1 for its offset."),
                    new SourceRange(entry.TableEntryOffset, PckFormatting.EntrySize(entry.Kind)));
            }

            if (!PckRead.TryComputeOffset(entry.BlockSize, entry.StartBlock, out var offset))
            {
                _diagnostics.Warning(
                    DiagnosticCodes.InvalidLength,
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"Entry {PckFormatting.KindToken(entry.Kind)}[{entry.Index}] offset overflows 64-bit arithmetic."),
                    new SourceRange(entry.TableEntryOffset, PckFormatting.EntrySize(entry.Kind)));
                continue;
            }

            if (offset > _source.Length)
            {
                _diagnostics.Warning(
                    DiagnosticCodes.InvalidLength,
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"Entry {PckFormatting.KindToken(entry.Kind)}[{entry.Index}] offset {offset} lies outside the file."),
                    new SourceRange(entry.TableEntryOffset, PckFormatting.EntrySize(entry.Kind)));
                continue;
            }

            var available = _source.Length - offset;
            long clampedSize = entry.Size;
            if (entry.Size > available)
            {
                _diagnostics.Warning(
                    DiagnosticCodes.TruncatedPayload,
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"Entry {PckFormatting.KindToken(entry.Kind)}[{entry.Index}] declares {entry.Size} byte(s) but only {available} are available."),
                    new SourceRange(offset, available));
                clampedSize = available;
            }

            candidates.Add(new DataRangeInfo(entry, offset, clampedSize));
        }

        candidates.Sort(static (left, right) =>
        {
            var byOffset = left.Offset.CompareTo(right.Offset);
            if (byOffset != 0)
            {
                return byOffset;
            }

            var byKind = left.Entry.Kind.CompareTo(right.Entry.Kind);
            return byKind != 0 ? byKind : left.Entry.Index.CompareTo(right.Entry.Index);
        });

        var cursor = dataStart;
        foreach (var candidate in candidates)
        {
            _context.ThrowIfCancellationRequested();
            if (candidate.Offset < cursor)
            {
                _diagnostics.Warning(
                    DiagnosticCodes.InvalidLength,
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"Entry {PckFormatting.KindToken(candidate.Entry.Kind)}[{candidate.Entry.Index}] overlaps the preceding data range."),
                    new SourceRange(candidate.Entry.TableEntryOffset, PckFormatting.EntrySize(candidate.Entry.Kind)));
                continue;
            }

            if (candidate.Offset > cursor)
            {
                AddGap(children, cursor, candidate.Offset);
            }

            var range = new SourceRange(candidate.Offset, candidate.Size);
            children.Add(BuildDataEntryNode(candidate.Entry, range));
            cursor = candidate.Offset + candidate.Size;
        }

        if (cursor < _source.Length)
        {
            AddGap(children, cursor, _source.Length);
        }

        return new FormatNode(
            "Data",
            NodeKind.Container,
            dataRange,
            dataRange,
            children.ToImmutable(),
            PckParser.IdValue,
            "pck:data-container");
    }

    private FormatNode BuildDataEntryNode(PckEntry entry, SourceRange range)
    {
        var token = PckFormatting.KindToken(entry.Kind);
        var stableId = string.Create(CultureInfo.InvariantCulture, $"pck:data:{token}:{entry.TableEntryOffset}");
        var children = BuildNestedChildren(entry, range);
        return new FormatNode(
            PckFormatting.DataName(entry.Kind, entry.Index),
            NodeKind.Container,
            range,
            range,
            children,
            PckParser.IdValue,
            stableId);
    }

    private ImmutableArray<FormatNode> BuildNestedChildren(PckEntry entry, SourceRange range)
    {
        if (range.Length == 0)
        {
            return ImmutableArray<FormatNode>.Empty;
        }

        var children = ImmutableArray.CreateBuilder<FormatNode>();
        if (entry.Kind == PckEntryKind.Bank)
        {
            if (!PckRead.IsBnkSignature(_source, range.Offset, range.End))
            {
                _diagnostics.Warning(
                    DiagnosticCodes.InvalidSignature,
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"Bank entry {entry.Index} does not start with a 'BKHD' BNK signature."),
                    range);
                children.Add(new FormatNode("<unparsed data>", NodeKind.Unparsed, range, range));
                return children.ToImmutable();
            }

            foreach (var child in BnkDocumentParser.ParseEmbedded(_context, range))
            {
                children.Add(child);
            }
        }
        else
        {
            if (!PckRead.IsRiffSignature(_source, range.Offset, range.End))
            {
                _diagnostics.Warning(
                    DiagnosticCodes.InvalidSignature,
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"{(entry.Kind == PckEntryKind.Stream ? "Stream" : "External")} entry {entry.Index} does not start with a RIFF-family signature."),
                    range);
                children.Add(new FormatNode("<unparsed data>", NodeKind.Unparsed, range, range));
                return children.ToImmutable();
            }

            foreach (var child in RiffDocumentParser.ParseEmbedded(_context, range))
            {
                children.Add(child);
            }
        }

        if (children.Count == 0)
        {
            AddGap(children, range.Offset, range.End);
            return children.ToImmutable();
        }

        var coveredEnd = children[^1].Range.End;
        if (coveredEnd < range.End)
        {
            AddGap(children, coveredEnd, range.End);
        }
        else if (coveredEnd > range.End)
        {
            _diagnostics.Warning(
                DiagnosticCodes.InvalidLength,
                "Embedded entry content exceeds its data range.",
                range);
        }

        return children.ToImmutable();
    }

    private void AddGap(ImmutableArray<FormatNode>.Builder children, long start, long end)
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

    private bool IsAllZero(long start, long end)
    {
        Span<byte> buffer = stackalloc byte[256];
        var position = start;
        while (position < end)
        {
            _context.ThrowIfCancellationRequested();
            var count = (int)Math.Min(buffer.Length, end - position);
            var read = PckRead.ReadAtMost(_source, position, buffer[..count]);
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

    private readonly record struct HeaderInfo(
        uint HeaderSize,
        uint Version,
        uint LanguagesSize,
        uint BanksSize,
        uint StreamsSize,
        uint ExternalsSize,
        bool HasExternals,
        int FieldLength,
        long HeaderEnd);

    private readonly record struct DataRangeInfo(PckEntry Entry, long Offset, long Size);
}
