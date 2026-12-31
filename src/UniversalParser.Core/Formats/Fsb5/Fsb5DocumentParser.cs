using System.Collections.Immutable;
using System.Globalization;
using UniversalParser.Core.Binary;
using UniversalParser.Core.Model;
using UniversalParser.Core.Parsing;

namespace UniversalParser.Core.Formats.Fsb5;

/// <summary>
/// Builds the FSB5 tree from the base header, variable-length sample headers, optional name table
/// and sample data offsets. Codec payloads are never decoded; sample data ranges end at the next
/// sample offset (or the end of the data section).
/// </summary>
internal sealed class Fsb5DocumentParser
{
    private readonly ParseContext _context;
    private readonly IRandomAccessSource _source;
    private readonly DiagnosticBag _diagnostics;

    public Fsb5DocumentParser(ParseContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        _context = context;
        _source = context.Source;
        _diagnostics = context.Diagnostics;
    }

    public FormatNode Parse()
    {
        var fileRange = new SourceRange(0, _source.Length);
        var children = ImmutableArray.CreateBuilder<FormatNode>();
        if (_source.Length < 4)
        {
            _diagnostics.Warning(
                DiagnosticCodes.TruncatedHeader,
                "The FSB5 header is shorter than its magic signature.",
                fileRange);
            if (_source.Length > 0)
            {
                children.Add(new FormatNode(
                    "FileHeader",
                    NodeKind.Leaf,
                    fileRange,
                    formatId: Fsb5Parser.IdValue,
                    stableId: "fsb5:header"));
            }

            return CreateRoot(fileRange, children.ToImmutable());
        }

        Span<byte> prefix = stackalloc byte[Fsb5Read.PrefixLength];
        var prefixLength = (int)Math.Min(_source.Length, prefix.Length);
        var prefixRead = Fsb5Read.ReadAtMost(_source, 0, prefix[..prefixLength]);
        if (prefixRead < 4 || !prefix[..4].SequenceEqual("FSB5"u8))
        {
            _diagnostics.Warning(
                DiagnosticCodes.InvalidSignature,
                "The file does not start with the 'FSB5' signature.",
                new SourceRange(0, Math.Min(_source.Length, 4)));
        }

        if (!Fsb5Read.TryReadHeader(_source, 0, _source.Length, out var header))
        {
            var baseHeaderSize = Fsb5Read.Version1HeaderLength;
            if (_source.Length >= 8 && Fsb5Read.TryReadUInt32(_source, 4, _source.Length, out var version)
                && version == 0)
            {
                baseHeaderSize = Fsb5Read.Version0HeaderLength;
            }

            var available = (int)Math.Min(baseHeaderSize, _source.Length);
            if (available > 0)
            {
                children.Add(new FormatNode(
                    "FileHeader",
                    NodeKind.Leaf,
                    new SourceRange(0, available),
                    formatId: Fsb5Parser.IdValue,
                    stableId: "fsb5:header"));
            }

            _diagnostics.Warning(
                DiagnosticCodes.TruncatedHeader,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"The FSB5 base header needs {baseHeaderSize} bytes but only {_source.Length} are available."),
                fileRange);
            return CreateRoot(fileRange, children.ToImmutable());
        }

        children.Add(new FormatNode(
            "FileHeader",
            NodeKind.Leaf,
            new SourceRange(0, header.BaseHeaderSize),
            formatId: Fsb5Parser.IdValue,
            stableId: "fsb5:header"));
        if (header.Version is not (0 or 1))
        {
            _diagnostics.Warning(
                DiagnosticCodes.UnsupportedVersion,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"FSB5 version {header.Version} is not supported; the header is read with the version 1 layout."),
                new SourceRange(4, 4));
        }

        var expectedSize = (long)header.BaseHeaderSize
            + header.SampleHeadersSize
            + header.NameTableSize
            + header.SampleDataSize;
        if (expectedSize != _source.Length)
        {
            _diagnostics.Warning(
                DiagnosticCodes.SchemaMismatch,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"FSB5 header declares {expectedSize} total byte(s) but the file is {_source.Length} byte(s)."),
                new SourceRange(8, 16));
        }

        var sampleHeadersStart = (long)header.BaseHeaderSize;
        var sampleHeadersDeclaredEnd = sampleHeadersStart + header.SampleHeadersSize;
        var nameTableStart = sampleHeadersDeclaredEnd;
        var nameTableDeclaredEnd = nameTableStart + header.NameTableSize;
        var dataStart = nameTableDeclaredEnd;
        var dataDeclaredEnd = dataStart + header.SampleDataSize;
        var samples = new List<SampleInfo>();

        if (header.SampleHeadersSize > 0 && sampleHeadersStart < _source.Length)
        {
            var sampleHeadersEnd = Math.Min(sampleHeadersDeclaredEnd, _source.Length);
            var sampleHeaderChildren = BuildSampleHeaders(header, sampleHeadersStart, sampleHeadersEnd, samples);
            var range = new SourceRange(sampleHeadersStart, sampleHeadersEnd - sampleHeadersStart);
            children.Add(new FormatNode(
                "SampleHeaders",
                NodeKind.Container,
                range,
                range,
                sampleHeaderChildren,
                Fsb5Parser.IdValue,
                "fsb5:sample-headers"));
        }
        else if (header.SampleCount > 0)
        {
            _diagnostics.Warning(
                DiagnosticCodes.SchemaMismatch,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"FSB5 header declares {header.SampleCount} sample(s) but the sample header section is empty."),
                new SourceRange(8, 8));
        }

        if (header.NameTableSize > 0 && nameTableStart < _source.Length)
        {
            var nameTableEnd = Math.Min(nameTableDeclaredEnd, _source.Length);
            var range = new SourceRange(nameTableStart, nameTableEnd - nameTableStart);
            children.Add(new FormatNode(
                "NameTable",
                NodeKind.Leaf,
                range,
                range,
                formatId: Fsb5Parser.IdValue,
                stableId: string.Create(CultureInfo.InvariantCulture, $"fsb5:names:{header.SampleCount}")));
        }

        if (header.SampleDataSize > 0 && dataStart < _source.Length)
        {
            var dataEnd = Math.Min(dataDeclaredEnd, _source.Length);
            var dataRange = new SourceRange(dataStart, dataEnd - dataStart);
            var dataChildren = BuildSampleData(dataStart, dataRange.Length, samples);
            children.Add(new FormatNode(
                "SampleData",
                NodeKind.Container,
                dataRange,
                dataRange,
                dataChildren,
                Fsb5Parser.IdValue,
                "fsb5:data-container"));
        }

        if (expectedSize < _source.Length)
        {
            var trailingRange = SourceRange.FromBounds(expectedSize, _source.Length);
            children.Add(new FormatNode("<trailing data>", NodeKind.Unparsed, trailingRange, trailingRange));
            _diagnostics.Warning(
                DiagnosticCodes.TrailingData,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"{trailingRange.Length} byte(s) follow the FSB5 declared sections."),
                trailingRange);
        }

        return CreateRoot(fileRange, children.ToImmutable());
    }

    private ImmutableArray<FormatNode> BuildSampleHeaders(
        Fsb5Header header,
        long start,
        long end,
        List<SampleInfo> samples)
    {
        var children = ImmutableArray.CreateBuilder<FormatNode>();
        var maxSamples = (int)Math.Min(header.SampleCount, (long)_context.Limits.MaxDataLines);
        if (header.SampleCount > maxSamples)
        {
            _diagnostics.Warning(
                DiagnosticCodes.LimitRecords,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"FSB5 declares {header.SampleCount} sample(s); only the first {maxSamples} are read."),
                new SourceRange(8, 4));
        }

        var position = start;
        var parsed = 0;
        for (var index = 0; index < maxSamples && position < end; index++)
        {
            _context.ThrowIfCancellationRequested();
            var sampleStart = position;
            if (!Fsb5Read.TryScanSampleHeader(_source, position, end, out var mode, out var sampleEnd, out var complete))
            {
                _diagnostics.Warning(
                    DiagnosticCodes.TruncatedHeader,
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"Sample header {index} needs 8 bytes but only {end - position} are available."),
                    new SourceRange(position, end - position));
                children.Add(new FormatNode(
                    string.Create(CultureInfo.InvariantCulture, $"SampleHeader[{index}]"),
                    NodeKind.Leaf,
                    new SourceRange(position, end - position),
                    formatId: Fsb5Parser.IdValue,
                    stableId: string.Create(CultureInfo.InvariantCulture, $"fsb5:sample-header:{index}:{position}")));
                position = end;
                parsed++;
                break;
            }

            if (!complete)
            {
                _diagnostics.Warning(
                    DiagnosticCodes.TruncatedPayload,
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"Sample header {index} is truncated within its extra chunks."),
                    new SourceRange(sampleStart, sampleEnd - sampleStart));
            }

            var dataOffset = (long)((mode >> 7) & 0x07FF_FFFF) * 32L;
            samples.Add(new SampleInfo(index, dataOffset));
            children.Add(new FormatNode(
                string.Create(CultureInfo.InvariantCulture, $"SampleHeader[{index}]"),
                NodeKind.Leaf,
                new SourceRange(sampleStart, sampleEnd - sampleStart),
                formatId: Fsb5Parser.IdValue,
                stableId: string.Create(CultureInfo.InvariantCulture, $"fsb5:sample-header:{index}:{sampleStart}")));
            position = sampleEnd;
            parsed++;
            if (!complete)
            {
                break;
            }
        }

        var target = (int)Math.Min(header.SampleCount, (long)maxSamples);
        if (parsed < target)
        {
            _diagnostics.Warning(
                DiagnosticCodes.TruncatedPayload,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"The sample header section ended after {parsed} of {target} sample header(s)."),
                new SourceRange(position, Math.Max(0, end - position)));
        }

        if (position < end)
        {
            AddGap(children, position, end);
        }

        return children.ToImmutable();
    }

    private ImmutableArray<FormatNode> BuildSampleData(long dataStart, long dataLength, List<SampleInfo> samples)
    {
        var children = ImmutableArray.CreateBuilder<FormatNode>();
        if (dataLength <= 0)
        {
            return children.ToImmutable();
        }

        var sorted = samples
            .OrderBy(static sample => sample.DataOffset)
            .ThenBy(static sample => sample.Index)
            .ToList();
        var valid = new List<SampleInfo>();
        var lastOffset = -1L;
        foreach (var sample in sorted)
        {
            if (sample.DataOffset < 0 || sample.DataOffset > dataLength)
            {
                _diagnostics.Warning(
                    DiagnosticCodes.InvalidLength,
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"Sample {sample.Index} data offset {sample.DataOffset} lies outside the sample data section."),
                    new SourceRange(dataStart, dataLength));
                continue;
            }

            if (sample.DataOffset == lastOffset)
            {
                _diagnostics.Warning(
                    DiagnosticCodes.InvalidLength,
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"Sample {sample.Index} shares data offset {sample.DataOffset} with the preceding sample."),
                    new SourceRange(dataStart + sample.DataOffset, 0));
                continue;
            }

            valid.Add(sample);
            lastOffset = sample.DataOffset;
        }

        if (valid.Count == 0)
        {
            AddGap(children, dataStart, dataStart + dataLength);
            return children.ToImmutable();
        }

        var cursor = 0L;
        for (var index = 0; index < valid.Count; index++)
        {
            _context.ThrowIfCancellationRequested();
            var sample = valid[index];
            if (sample.DataOffset > cursor)
            {
                AddGap(children, dataStart + cursor, dataStart + sample.DataOffset);
            }

            var endOffset = index + 1 < valid.Count ? valid[index + 1].DataOffset : dataLength;
            var range = new SourceRange(dataStart + sample.DataOffset, endOffset - sample.DataOffset);
            children.Add(new FormatNode(
                string.Create(CultureInfo.InvariantCulture, $"SampleData[{sample.Index}]"),
                NodeKind.Leaf,
                range,
                formatId: Fsb5Parser.IdValue,
                stableId: string.Create(
                    CultureInfo.InvariantCulture,
                    $"fsb5:data:{sample.Index}:{dataStart}:{sample.DataOffset}")));
            cursor = endOffset;
        }

        if (cursor < dataLength)
        {
            AddGap(children, dataStart + cursor, dataStart + dataLength);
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
            var read = Fsb5Read.ReadAtMost(_source, position, buffer[..count]);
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

    private static FormatNode CreateRoot(SourceRange range, ImmutableArray<FormatNode> children) =>
        new(
            "FMOD SoundBank (FSB5)",
            NodeKind.Container,
            range,
            range,
            children,
            Fsb5Parser.IdValue,
            "fsb5-root");

    private readonly record struct SampleInfo(int Index, long DataOffset);
}
