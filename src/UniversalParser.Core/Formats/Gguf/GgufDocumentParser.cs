using System.Collections.Immutable;
using System.Globalization;
using UniversalParser.Core.Binary;
using UniversalParser.Core.Model;
using UniversalParser.Core.Parsing;

namespace UniversalParser.Core.Formats.Gguf;

/// <summary>
/// Builds the GGUF tree: header, one node per metadata key/value pair, one node per tensor info,
/// and one explicit node for the aligned tensor-data region. Only the header area is read while
/// building; a 4 GB weights blob costs no payload read.
/// </summary>
internal sealed class GgufDocumentParser
{
    private readonly ParseContext _context;
    private readonly IRandomAccessSource _source;
    private readonly DiagnosticBag _diagnostics;

    public GgufDocumentParser(ParseContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        _context = context;
        _source = context.Source;
        _diagnostics = context.Diagnostics;
    }

    public FormatNode Parse()
    {
        var fileRange = new SourceRange(0, _source.Length);

        // GGUF states that models are little-endian by default and that there is currently no way to
        // detect big-endian files. "GGUF" followed by version 1..3 is only plausible in one order, so
        // the version word decides the byte order instead of guessing.
        var littleEndian = DetectLittleEndian(out var version);
        if (littleEndian is null)
        {
            _diagnostics.Warning(
                DiagnosticCodes.InvalidSignature,
                "The GGUF version word is not a supported version in either byte order.",
                new SourceRange(0, Math.Min(_source.Length, GgufConstants.HeaderLength)));
            return CreateRoot(fileRange, ImmutableArray<FormatNode>.Empty, new Summary(0, 0, 0, true, default));
        }

        var reader = new GgufReader(
            _source,
            GgufConstants.MagicLength,
            Math.Max(0, _source.Length - GgufConstants.MagicLength),
            littleEndian.Value);

        // The cursor starts right after the magic, so the version word is consumed first; skipping it
        // would shift every following field by four bytes.
        if (!reader.TryUInt32(out _))
        {
            _diagnostics.Warning(
                DiagnosticCodes.TruncatedHeader,
                "The GGUF header is truncated.",
                new SourceRange(0, Math.Min(_source.Length, GgufConstants.HeaderLength)));
            return CreateRoot(fileRange, ImmutableArray<FormatNode>.Empty, new Summary(version, 0, 0, littleEndian.Value, default));
        }

        if (!reader.TryUInt64(out var tensorCount) || !reader.TryUInt64(out var metadataCount))
        {
            _diagnostics.Warning(
                DiagnosticCodes.TruncatedHeader,
                "The GGUF header is truncated.",
                new SourceRange(0, Math.Min(_source.Length, GgufConstants.HeaderLength)));
            return CreateRoot(fileRange, ImmutableArray<FormatNode>.Empty, new Summary(version, 0, 0, littleEndian.Value, default));
        }

        if (version != GgufConstants.SupportedVersion)
        {
            _diagnostics.Warning(
                DiagnosticCodes.UnsupportedVersion,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"GGUF version {version} is not the documented version {GgufConstants.SupportedVersion}; parsing continues."),
                new SourceRange(4, 4));
        }

        var children = ImmutableArray.CreateBuilder<FormatNode>();
        children.Add(new FormatNode(
            "Header",
            NodeKind.Leaf,
            new SourceRange(0, GgufConstants.HeaderLength),
            formatId: GgufParser.IdValue,
            stableId: "gguf:header"));

        var summary = new Summary(version, tensorCount, metadataCount, littleEndian.Value, default);
        var metadataParsed = ParseMetadata(children, reader, metadataCount, ref summary);
        var tensorInfosStart = reader.Position;
        var tensorsParsed = ParseTensorInfos(children, reader, tensorCount, tensorInfosStart);

        // Where the header ends and the aligned tensor-data region begins is defined by the byte
        // position, not by how many entries were readable, so the region node is always emitted.
        AddTensorDataNode(children, reader.Position);

        _ = metadataParsed;
        _ = tensorsParsed;
        return CreateRoot(fileRange, children.ToImmutable(), summary);
    }

    private bool? DetectLittleEndian(out uint version)
    {
        version = 0;
        Span<byte> header = stackalloc byte[GgufConstants.HeaderLength];
        if (_source.Length < GgufConstants.HeaderLength)
        {
            return null;
        }

        var read = SourceRead.ReadAtMost(_source, 0, header);
        if (read < GgufConstants.HeaderLength || !header[..4].SequenceEqual(GgufConstants.MagicBytes))
        {
            return null;
        }

        var little = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(header[4..]);
        var big = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(header[4..]);

        if (little is >= 1 and <= GgufConstants.SupportedVersion)
        {
            version = little;
            return true;
        }

        if (big is >= 1 and <= GgufConstants.SupportedVersion)
        {
            version = big;
            return false;
        }

        // Neither order is a plausible version; report the little-endian reading, which is the
        // documented default when a file carries no big-endian marker.
        version = little;
        return null;
    }

    private int ParseMetadata(
        ImmutableArray<FormatNode>.Builder children,
        GgufReader reader,
        ulong declared,
        ref Summary summary)
    {
        var parsed = 0;
        for (ulong index = 0; index < declared; index++)
        {
            _context.ThrowIfCancellationRequested();
            _context.ReportProgress("GGUF", reader.Position, _source.Length);

            var start = reader.Position;
            if (!reader.TryString(_context.Limits.MaxStringBytes, out var keyBytes, out var keyLength, out _))
            {
                _diagnostics.Warning(
                    DiagnosticCodes.TruncatedHeader,
                    string.Create(CultureInfo.InvariantCulture, $"Metadata entry {index} has a truncated key."),
                    new SourceRange(start, Math.Min(_source.Length - start, 8)));
                break;
            }

            var key = GgufReader.FormatString(keyBytes, keyLength);
            if (!reader.TryUInt32(out var valueType))
            {
                _diagnostics.Warning(
                    DiagnosticCodes.TruncatedHeader,
                    string.Create(CultureInfo.InvariantCulture, $"Metadata entry '{key}' has no value type."),
                    new SourceRange(start, _source.Length - start));
                break;
            }

            if (!TryReadValue(reader, valueType, out var inlineValue))
            {
                _diagnostics.Warning(
                    DiagnosticCodes.TruncatedPayload,
                    string.Create(CultureInfo.InvariantCulture, $"Metadata entry '{key}' has a truncated value."),
                    new SourceRange(start, _source.Length - start));
                break;
            }

            summary = CaptureSummary(summary, key, inlineValue);

            children.Add(new FormatNode(
                "Metadata",
                NodeKind.Leaf,
                SourceRange.FromBounds(start, reader.Position),
                formatId: GgufParser.IdValue,
                stableId: string.Create(CultureInfo.InvariantCulture, $"gguf:meta:{start}")));
            parsed++;
        }

        if ((ulong)parsed < declared)
        {
            _diagnostics.Warning(
                DiagnosticCodes.TruncatedChild,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"The header declares {declared:N0} metadata entries but only {parsed:N0} could be read."),
                new SourceRange(0, _source.Length));
        }

        return parsed;
    }

    private int ParseTensorInfos(
        ImmutableArray<FormatNode>.Builder children,
        GgufReader reader,
        ulong declared,
        long infosStart)
    {
        var parsed = 0;
        for (ulong index = 0; index < declared; index++)
        {
            _context.ThrowIfCancellationRequested();
            _context.ReportProgress("GGUF", reader.Position, _source.Length);

            var start = reader.Position;
            if (!reader.TryString(_context.Limits.MaxStringBytes, out _, out _, out _)
                || !reader.TryUInt32(out var dimensions))
            {
                _diagnostics.Warning(
                    DiagnosticCodes.TruncatedHeader,
                    string.Create(CultureInfo.InvariantCulture, $"Tensor info {index} is truncated."),
                    new SourceRange(start, _source.Length - start));
                break;
            }

            // n_dimensions is documented as at most 4, but the field is a u32; bound the loop by the
            // remaining bytes so a hostile count cannot spin.
            if (dimensions > 8)
            {
                _diagnostics.Warning(
                    DiagnosticCodes.SchemaMismatch,
                    string.Create(CultureInfo.InvariantCulture, $"Tensor info {index} declares {dimensions} dimensions."),
                    new SourceRange(start, reader.Position - start));
            }

            var ok = true;
            for (var dimension = 0u; dimension < dimensions && ok; dimension++)
            {
                ok = reader.TrySkip(8);
            }

            ok = ok && reader.TryUInt32(out _) && reader.TrySkip(8);
            if (!ok)
            {
                _diagnostics.Warning(
                    DiagnosticCodes.TruncatedPayload,
                    string.Create(CultureInfo.InvariantCulture, $"Tensor info {index} is truncated."),
                    new SourceRange(start, _source.Length - start));
                break;
            }

            children.Add(new FormatNode(
                "TensorInfo",
                NodeKind.Leaf,
                SourceRange.FromBounds(start, reader.Position),
                formatId: GgufParser.IdValue,
                stableId: string.Create(CultureInfo.InvariantCulture, $"gguf:tensor-info:{start}")));
            parsed++;
        }

        if ((ulong)parsed < declared)
        {
            _diagnostics.Warning(
                DiagnosticCodes.TruncatedChild,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"The header declares {declared:N0} tensors but only {parsed:N0} tensor infos could be read."),
                new SourceRange(infosStart, _source.Length - infosStart));
        }

        return parsed;
    }

    private void AddTensorDataNode(ImmutableArray<FormatNode>.Builder children, long headerEnd)
    {
        if (headerEnd >= _source.Length)
        {
            return;
        }

        var alignment = ReadAlignment();
        var padding = (alignment - (headerEnd % alignment)) % alignment;
        var dataStart = Math.Min(_source.Length, headerEnd + padding);

        if (dataStart > headerEnd)
        {
            children.Add(new FormatNode(
                "<padding>",
                NodeKind.Padding,
                new SourceRange(headerEnd, dataStart - headerEnd),
                formatId: GgufParser.IdValue,
                stableId: "gguf:padding"));
        }

        if (dataStart < _source.Length)
        {
            children.Add(new FormatNode(
                "TensorData",
                NodeKind.Leaf,
                new SourceRange(dataStart, _source.Length - dataStart),
                formatId: GgufParser.IdValue,
                stableId: "gguf:tensor-data"));
        }
    }

    /// <summary>
    /// Reads <c>general.alignment</c>. GGUF defaults to 32 and requires a multiple of 8; an invalid
    /// value falls back to the default with a diagnostic.
    /// </summary>
    private long ReadAlignment()
    {
        var value = GgufParser.ReadAlignment(_source, _context.Limits, out var valid);
        if (!valid)
        {
            _diagnostics.Warning(
                DiagnosticCodes.SchemaMismatch,
                $"general.alignment is not a multiple of 8; {GgufConstants.DefaultAlignment} is used instead.",
                new SourceRange(0, Math.Min(_source.Length, GgufConstants.HeaderLength)));
            return GgufConstants.DefaultAlignment;
        }

        return value;
    }

    /// <summary>
    /// Reads a metadata value to keep the cursor aligned, returning the inline text for the scalar
    /// and string cases so the root summary does not need a second pass over the file.
    /// </summary>
    private static bool TryReadValue(GgufReader reader, uint type, out string? inline)
    {
        inline = null;
        if (type == GgufConstants.MetadataTypeString)
        {
            if (!reader.TryString(256, out var bytes, out var length, out _))
            {
                return false;
            }

            inline = GgufReader.FormatString(bytes, length);
            return true;
        }

        if (type == GgufConstants.MetadataTypeArray)
        {
            return TrySkipArray(reader);
        }

        var width = GgufConstants.ScalarWidth(type);
        if (width == 0)
        {
            return false;
        }

        Span<byte> buffer = stackalloc byte[8];
        var slice = buffer[..width];
        if (!reader.TryReadBytes(slice))
        {
            return false;
        }

        inline = GgufFormatting.FormatScalar(type, slice, reader.LittleEndian);
        return true;
    }

    private static bool TrySkipArray(GgufReader reader)
    {
        if (!reader.TryUInt32(out var elementType) || !reader.TryUInt64(out var count))
        {
            return false;
        }

        if (elementType == GgufConstants.MetadataTypeString)
        {
            for (ulong index = 0; index < count; index++)
            {
                if (!reader.TryString(0, out _, out _, out _))
                {
                    return false;
                }
            }

            return true;
        }

        if (elementType == GgufConstants.MetadataTypeArray)
        {
            // Nested arrays are allowed by the specification; recurse through the same routine.
            for (ulong index = 0; index < count; index++)
            {
                if (!TrySkipArray(reader))
                {
                    return false;
                }
            }

            return true;
        }

        var width = GgufConstants.ScalarWidth(elementType);
        if (width == 0 || count > (ulong)long.MaxValue / (ulong)width)
        {
            return false;
        }

        return reader.TrySkip((long)count * width);
    }

    private static Summary CaptureSummary(Summary summary, string key, string? inline)
    {
        if (inline is null)
        {
            return summary;
        }

        return key switch
        {
            "general.architecture" => summary with { Info = summary.Info with { Architecture = inline } },
            "general.name" => summary with { Info = summary.Info with { Name = inline } },
            "general.size_label" => summary with { Info = summary.Info with { SizeLabel = inline } },
            "general.file_type" => summary with { Info = summary.Info with { FileType = inline } },
            "general.quantization_version" => summary with { Info = summary.Info with { QuantizationVersion = inline } },
            _ => summary,
        };
    }

    private static FormatNode CreateRoot(SourceRange range, ImmutableArray<FormatNode> children, Summary summary) =>
        new(
            GgufParser.DisplayNameValue,
            NodeKind.Container,
            range,
            range,
            children,
            GgufParser.IdValue,
            GgufParser.FormatRootStableId(summary));

    /// <summary>Root-level values captured during the single header pass.</summary>
    internal readonly record struct Summary(
        uint Version,
        ulong TensorCount,
        ulong MetadataCount,
        bool LittleEndian,
        GgufRootInfo Info);

    /// <summary>Descriptive values surfaced on the root without re-reading the file.</summary>
    internal readonly record struct GgufRootInfo(
        string? Architecture = null,
        string? Name = null,
        string? SizeLabel = null,
        string? FileType = null,
        string? QuantizationVersion = null)
    {
        public bool IsEmpty => Architecture is null
            && Name is null
            && SizeLabel is null
            && FileType is null
            && QuantizationVersion is null;
    }
}
