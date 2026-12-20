using System.Globalization;
using UniversalParser.Core.Binary;
using UniversalParser.Core.Model;
using UniversalParser.Core.Parsing;

namespace UniversalParser.Core.Formats.Gguf;

/// <summary>
/// Re-reads one GGUF node on demand: the header, one metadata pair, one tensor info, the alignment
/// padding, or the tensor-data region. Every declared metadata array element is emitted; tensor
/// payloads are never decoded.
/// </summary>
internal static class GgufNodeParser
{
    public static NodeParseResult Parse(ParseContext context, FormatNode node)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(node);

        var (version, tensorCount, metadataCount, littleEndian) = GgufParser.ParseRootCounts(node.StableId);

        if (node.StableId == "gguf:header")
        {
            return ParseHeader(context, node, littleEndian);
        }

        if (node.StableId == "gguf:padding")
        {
            return ParsePadding(context, node);
        }

        if (node.StableId == "gguf:tensor-data")
        {
            return ParseTensorData(context, node);
        }

        if (TryGetStableOffset(node.StableId, "gguf:meta:", out var metadataOffset))
        {
            return ParseMetadata(context, node, metadataOffset, littleEndian);
        }

        if (TryGetStableOffset(node.StableId, "gguf:tensor-info:", out var tensorOffset))
        {
            return ParseTensorInfo(context, node, tensorOffset, littleEndian);
        }

        return ParseRoot(node, version, tensorCount, metadataCount, littleEndian);
    }

    private static NodeParseResult ParseRoot(
        FormatNode node,
        uint version,
        ulong tensorCount,
        ulong metadataCount,
        bool littleEndian)
    {
        var fields = new FieldList(int.MaxValue);
        var info = GgufParser.ParseRootStableId(node.StableId);
        fields.Derived("<FileSize>", node.Range.Length, node.Range);
        fields.Raw("version", version, new SourceRange(4, 4));
        fields.Derived("<ByteOrder>", littleEndian ? "little-endian" : "big-endian", new SourceRange(4, 4));
        fields.Derived("<MetadataCount>", (long)Math.Min(metadataCount, long.MaxValue), node.Range);
        fields.Derived("<TensorCount>", (long)Math.Min(tensorCount, long.MaxValue), node.Range);
        fields.Derived(
            "<TensorDataLength>",
            node.Children.FirstOrDefault(static child => child.StableId == "gguf:tensor-data")?.Range.Length ?? 0,
            node.Range);

        if (!info.IsEmpty)
        {
            // The model identity is repeated here because it is the reason a user opened the file;
            // the node values are still available under each Metadata child.
            AppendIfSet(fields, "<Architecture>", info.Architecture, node.Range);
            AppendIfSet(fields, "<ModelName>", info.Name, node.Range);
            AppendIfSet(fields, "<SizeLabel>", info.SizeLabel, node.Range);
            AppendIfSet(fields, "<FileType>", info.FileType, node.Range);
            AppendIfSet(fields, "<QuantizationVersion>", info.QuantizationVersion, node.Range);
        }

        var title = string.IsNullOrEmpty(info.Architecture)
            ? node.Name
            : string.Create(CultureInfo.InvariantCulture, $"GGUF ({info.Architecture})");
        return Result(node, fields, title);
    }

    private static void AppendIfSet(FieldList fields, string key, string? value, SourceRange? range)
    {
        if (!string.IsNullOrEmpty(value))
        {
            fields.Derived(key, value, range);
        }
    }

    private static NodeParseResult ParseHeader(ParseContext context, FormatNode node, bool littleEndian)
    {
        var fields = context.CreateFieldList();
        var reader = new GgufReader(context.Source, node.Range.Offset, node.Range.Length, littleEndian);

        Span<byte> magic = stackalloc byte[GgufConstants.MagicLength];
        if (!reader.TryReadBytes(magic) || !magic.SequenceEqual(GgufConstants.MagicBytes))
        {
            fields.Warning(DiagnosticCodes.InvalidSignature, "The node does not start with the 'GGUF' magic.", node.Range);
            return Result(node, fields);
        }

        if (!reader.TryUInt32(out var version) || !reader.TryUInt64(out var tensorCount) || !reader.TryUInt64(out var metadataCount))
        {
            fields.Warning(DiagnosticCodes.TruncatedHeader, "The GGUF header is truncated.", node.Range);
            return Result(node, fields);
        }

        fields.Raw("version", version, new SourceRange(4, 4));
        fields.Raw("tensor_count", tensorCount, new SourceRange(8, 8));
        fields.Raw("metadata_kv_count", metadataCount, new SourceRange(16, 8));
        fields.Derived("<HeaderLength>", GgufConstants.HeaderLength, node.Range);
        fields.Derived("<ByteOrder>", littleEndian ? "little-endian" : "big-endian", node.Range);
        return Result(node, fields, "Header 'GGUF'");
    }

    private static NodeParseResult ParsePadding(ParseContext context, FormatNode node)
    {
        var fields = context.CreateFieldList();
        fields.Derived("<PaddingLength>", node.Range.Length, node.Range);
        return Result(node, fields);
    }

    private static NodeParseResult ParseTensorData(ParseContext context, FormatNode node)
    {
        var fields = context.CreateFieldList();
        fields.Derived("<TensorDataLength>", node.Range.Length, node.Range);
        return Result(node, fields);
    }

    private static NodeParseResult ParseMetadata(
        ParseContext context,
        FormatNode node,
        long offset,
        bool littleEndian)
    {
        // The global record budget from ParseLimits applies here; no additional per-format cap is
        // layered on top of it (D-048).
        var fields = context.CreateFieldList();
        var reader = new GgufReader(context.Source, offset, node.Range.End - offset, littleEndian);

        if (!reader.TryString(context.Limits.MaxStringBytes, out var keyBytes, out var keyLength, out var keyRange))
        {
            fields.Warning(DiagnosticCodes.TruncatedHeader, "The metadata key is truncated.", node.Range);
            return Result(node, fields);
        }

        var key = GgufFormatting.FormatString(keyBytes, keyLength);
        fields.Raw("key", key, keyRange);
        fields.Derived("<KeyByteLength>", keyLength, keyRange);

        if (!reader.TryUInt32(out var type))
        {
            fields.Warning(DiagnosticCodes.TruncatedHeader, "The metadata value type is truncated.", node.Range);
            return Result(node, fields);
        }

        fields.Raw("value_type", GgufFormatting.FormatMetadataType(type), reader.LastRange);
        AppendValue(context, fields, reader, type, littleEndian);
        return Result(node, fields, string.Create(CultureInfo.InvariantCulture, $"Metadata '{key}'"));
    }

    private static void AppendValue(
        ParseContext context,
        FieldList fields,
        GgufReader reader,
        uint type,
        bool littleEndian)
    {
        if (type == GgufConstants.MetadataTypeString)
        {
            if (!reader.TryString(context.Limits.MaxStringBytes, out var bytes, out var length, out var range))
            {
                fields.Warning(DiagnosticCodes.TruncatedPayload, "The string value is truncated.", reader.CurrentRange);
                return;
            }

            fields.Raw("value", GgufFormatting.FormatString(bytes, length), range);
            fields.Derived("<ValueByteLength>", length, range);
            return;
        }

        if (type == GgufConstants.MetadataTypeArray)
        {
            AppendArray(context, fields, reader, littleEndian);
            return;
        }

        var width = GgufConstants.ScalarWidth(type);
        if (width == 0)
        {
            fields.Warning(
                DiagnosticCodes.InvalidEncoding,
                string.Create(CultureInfo.InvariantCulture, $"Metadata value type {type} is not defined."),
                reader.CurrentRange);
            return;
        }

        Span<byte> buffer = stackalloc byte[8];
        var slice = buffer[..width];
        if (!reader.TryReadBytes(slice))
        {
            fields.Warning(DiagnosticCodes.TruncatedPayload, "The scalar value is truncated.", reader.CurrentRange);
            return;
        }

        fields.Raw("value", GgufFormatting.FormatScalar(type, slice, littleEndian), reader.LastRange);
    }

    private static void AppendArray(ParseContext context, FieldList fields, GgufReader reader, bool littleEndian)
    {
        if (!reader.TryUInt32(out var elementType) || !reader.TryUInt64(out var count))
        {
            fields.Warning(DiagnosticCodes.TruncatedHeader, "The array header is truncated.", reader.CurrentRange);
            return;
        }

        fields.Raw("element_type", GgufFormatting.FormatMetadataType(elementType), reader.LastRange);
        fields.Derived("<ElementCount>", (long)Math.Min(count, long.MaxValue), reader.LastRange);

        // Every declared element is emitted. The array length is data-driven and bounded by the
        // container, so no private cap is applied (D-048).
        Span<byte> elementBuffer = stackalloc byte[8];
        for (ulong index = 0; index < count; index++)
        {
            context.ThrowIfCancellationRequested();
            if (elementType == GgufConstants.MetadataTypeString)
            {
                if (!reader.TryString(context.Limits.MaxStringBytes, out var bytes, out var length, out var range))
                {
                    fields.Warning(DiagnosticCodes.TruncatedPayload, "An array string element is truncated.", reader.CurrentRange);
                    return;
                }

                fields.Raw(
                    string.Create(CultureInfo.InvariantCulture, $"value[{index}]"),
                    GgufFormatting.FormatString(bytes, length),
                    range);
                continue;
            }

            var width = GgufConstants.ScalarWidth(elementType);
            if (width == 0)
            {
                fields.Warning(
                    DiagnosticCodes.InvalidEncoding,
                    string.Create(CultureInfo.InvariantCulture, $"Array element type {elementType} is not defined."),
                    reader.CurrentRange);
                return;
            }

            var slice = elementBuffer[..width];
            if (!reader.TryReadBytes(slice))
            {
                fields.Warning(DiagnosticCodes.TruncatedPayload, "An array element is truncated.", reader.CurrentRange);
                return;
            }

            fields.Raw(
                string.Create(CultureInfo.InvariantCulture, $"value[{index}]"),
                GgufFormatting.FormatScalar(elementType, slice, littleEndian),
                reader.LastRange);
        }
    }

    private static NodeParseResult ParseTensorInfo(
        ParseContext context,
        FormatNode node,
        long offset,
        bool littleEndian)
    {
        var fields = context.CreateFieldList();
        var reader = new GgufReader(context.Source, offset, node.Range.End - offset, littleEndian);

        if (!reader.TryString(context.Limits.MaxStringBytes, out var nameBytes, out var nameLength, out var nameRange))
        {
            fields.Warning(DiagnosticCodes.TruncatedHeader, "The tensor name is truncated.", node.Range);
            return Result(node, fields);
        }

        var name = GgufFormatting.FormatString(nameBytes, nameLength);
        fields.Raw("name", name, nameRange);
        fields.Derived("<NameByteLength>", nameLength, nameRange);

        if (!reader.TryUInt32(out var dimensions))
        {
            fields.Warning(DiagnosticCodes.TruncatedHeader, "The tensor dimension count is truncated.", node.Range);
            return Result(node, fields);
        }

        fields.Raw("n_dimensions", dimensions, reader.LastRange);
        if (dimensions is 0 or > 4)
        {
            fields.Warning(
                DiagnosticCodes.SchemaMismatch,
                string.Create(CultureInfo.InvariantCulture, $"n_dimensions {dimensions} is outside the documented 1..4 range."),
                reader.LastRange);
        }

        long elements = dimensions == 0 ? 0 : 1;
        for (var dimension = 0u; dimension < dimensions; dimension++)
        {
            if (!reader.TryUInt64(out var size))
            {
                fields.Warning(DiagnosticCodes.TruncatedPayload, "A tensor dimension is truncated.", reader.CurrentRange);
                return Result(node, fields);
            }

            fields.Raw(string.Create(CultureInfo.InvariantCulture, $"dimensions[{dimension}]"), size, reader.LastRange);
            if (size == 0)
            {
                elements = 0;
            }
            else if (elements > 0)
            {
                elements = size <= (ulong)(long.MaxValue / elements) ? elements * (long)size : -1;
            }

            if (elements < 0)
            {
                // An overflowing element count is a format problem; report it rather than wrapping.
                fields.Warning(
                    DiagnosticCodes.LengthOverflow,
                    "The tensor dimension product exceeds the 64-bit element count.",
                    reader.LastRange);
            }
        }

        if (!reader.TryUInt32(out var tensorType) || !reader.TryUInt64(out var dataOffset))
        {
            fields.Warning(DiagnosticCodes.TruncatedPayload, "The tensor type or data offset is truncated.", reader.CurrentRange);
            return Result(node, fields);
        }

        fields.Raw("type", GgufFormatting.FormatTensorType(tensorType), reader.LastRange);
        fields.Raw("offset", dataOffset, reader.LastRange);
        if (elements >= 0)
        {
            fields.Derived("<ElementCount>", elements, node.Range);
        }

        fields.Derived("<BitsPerWeight>", GgufConstants.FormatBitsPerWeight(tensorType), node.Range);
        var (blockElements, blockBytes) = GgufConstants.BlockLayout(tensorType);
        if (blockElements > 0 && elements > 0)
        {
            var weightBytes = (double)elements / blockElements * blockBytes;
            fields.Derived("<WeightDataLength>", (long)Math.Ceiling(weightBytes), node.Range);
        }

        return Result(node, fields, string.Create(CultureInfo.InvariantCulture, $"TensorInfo '{name}'"));
    }

    private static bool TryGetStableOffset(string? stableId, string prefix, out long offset)
    {
        offset = 0;
        return stableId is not null
            && stableId.StartsWith(prefix, StringComparison.Ordinal)
            && long.TryParse(
                stableId.AsSpan(prefix.Length),
                NumberStyles.Integer,
                CultureInfo.InvariantCulture,
                out offset);
    }

    private static NodeParseResult Result(FormatNode node, FieldList fields, string? title = null) =>
        new(
            title ?? node.Name,
            node.Range,
            node.Range,
            fields.ToImmutable(),
            [.. fields.Diagnostics]);
}
