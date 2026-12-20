using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Text;
using UniversalParser.Core.Binary;
using UniversalParser.Core.Formats.Gguf;
using UniversalParser.Core.Model;
using UniversalParser.Core.Parsing;
using UniversalParser.Core.Validation;

namespace UniversalParser.Tests.Formats;

/// <summary>
/// GGUF regression coverage: header layout, metadata scalars/strings/arrays, tensor infos, the
/// alignment gap before tensor data, and the root summary. Samples are built in memory.
/// </summary>
public sealed class GgufParserTests
{
    [Fact]
    public void HeaderMetadataAndTensorsBuildAContainerTree()
    {
        var gguf = BuildGguf();
        using var source = new MemorySource(gguf);
        var engine = new ParserEngine(ParserRegistry.CreateDefault());
        var document = engine.Parse(source, "model.gguf");

        Assert.Equal("gguf", document.Parser.Id);
        Assert.Equal(ProbeConfidence.Strong, document.Probe.Confidence);
        Assert.Empty(NodeTreeValidator.Validate(document.Root, source.Length, requirePayloadCoverage: true));

        var header = Assert.Single(document.Root.Children, static child => child.Name == "Header");
        var headerFields = engine.ParseNode(source, document, header).Fields;
        Assert.Contains(headerFields, static field => field.Key == "version" && field.Value == "3");
        Assert.Contains(headerFields, static field => field.Key == "tensor_count" && field.Value == "2");
        Assert.Contains(headerFields, static field => field.Key == "metadata_kv_count" && field.Value == "6");

        var metadata = document.Root.Children
            .Where(static child => child.Name == "Metadata")
            .ToImmutableArray();
        Assert.Equal(6, metadata.Length);

        var architecture = engine.ParseNode(source, document, metadata[0]).Fields;
        Assert.Contains(architecture, static field => field.Key == "key" && field.Value == "general.architecture");
        Assert.Contains(architecture, static field => field.Key == "value" && field.Value == "llama");

        var tensors = document.Root.Children
            .Where(static child => child.Name == "TensorInfo")
            .ToImmutableArray();
        Assert.Equal(2, tensors.Length);

        var weights = engine.ParseNode(source, document, tensors[0]).Fields;
        Assert.Contains(weights, static field => field.Key == "name" && field.Value == "token_embd.weight");
        Assert.Contains(weights, static field => field.Key == "n_dimensions" && field.Value == "2");
        Assert.Contains(weights, static field => field.Key == "dimensions[0]" && field.Value == "128");
        Assert.Contains(weights, static field => field.Key == "dimensions[1]" && field.Value == "64");
        Assert.Contains(weights, static field => field.Key == "type" && field.Value == "1 (F16)");
        Assert.Contains(weights, static field => field.Key == "offset" && field.Value == "0");
        Assert.Contains(weights, static field => field.Key == "<ElementCount>" && field.Value == "8192");
        Assert.Contains(weights, static field => field.Key == "<WeightDataLength>" && field.Value == "16384");
        Assert.DoesNotContain(weights, static field => field.Kind == FieldKind.Note);
    }

    [Fact]
    public void RootSummarisesArchitectureAndCounts()
    {
        var gguf = BuildGguf();
        using var source = new MemorySource(gguf);
        var engine = new ParserEngine(ParserRegistry.CreateDefault());
        var document = engine.Parse(source, "model.gguf");

        var fields = engine.ParseNode(source, document, document.Root).Fields;
        Assert.Contains(fields, static field => field.Key == "<Architecture>" && field.Value == "llama");
        Assert.Contains(fields, static field => field.Key == "<ModelName>" && field.Value == "Test Model");
        Assert.Contains(fields, static field => field.Key == "<SizeLabel>" && field.Value == "1B");
        Assert.Contains(fields, static field => field.Key == "<MetadataCount>" && field.Value == "6");
        Assert.Contains(fields, static field => field.Key == "<TensorCount>" && field.Value == "2");
        Assert.Contains(fields, static field => field.Key == "<TensorDataLength>" && field.Value != "0");
    }

    [Fact]
    public void AlignmentGapBecomesAnExplicitPaddingNode()
    {
        // A header that does not end on the 32-byte boundary forces a visible padding node.
        var gguf = BuildGguf(padHeaderToAlignment: false);
        using var source = new MemorySource(gguf);
        var engine = new ParserEngine(ParserRegistry.CreateDefault());
        var document = engine.Parse(source, "model.gguf");

        Assert.Empty(NodeTreeValidator.Validate(document.Root, source.Length, requirePayloadCoverage: true));
        var padding = document.Root.Children.Single(static child => child.Name == "<padding>");
        Assert.Equal(NodeKind.Padding, padding.Kind);
        Assert.InRange(padding.Range.Length, 1, 31);
        Assert.Contains(
            engine.ParseNode(source, document, padding).Fields,
            static field => field.Key == "<PaddingLength>");
    }

    [Fact]
    public void ScalarMetadataTypesAreDecoded()
    {
        var gguf = BuildGguf();
        using var source = new MemorySource(gguf);
        var engine = new ParserEngine(ParserRegistry.CreateDefault());
        var document = engine.Parse(source, "model.gguf");

        var metadata = document.Root.Children
            .Where(static child => child.Name == "Metadata")
            .ToImmutableArray();

        // general.quantization_version is a uint32 in the sample.
        var quant = metadata
            .Select(node => engine.ParseNode(source, document, node).Fields)
            .Single(fields => fields.Any(static field => field.Key == "key" && field.Value == "general.quantization_version"));
        Assert.Contains(quant, static field => field.Key == "value_type" && field.Value == "4 (uint32)");
        Assert.Contains(quant, static field => field.Key == "value" && field.Value == "2");

        // general.alignment is a uint32 too, used for the tensor-data offset.
        var alignment = metadata
            .Select(node => engine.ParseNode(source, document, node).Fields)
            .Single(fields => fields.Any(static field => field.Key == "key" && field.Value == "general.alignment"));
        Assert.Contains(alignment, static field => field.Key == "value" && field.Value == "32");
    }

    [Fact]
    public void EveryArrayElementIsEmittedWithoutARecordCap()
    {
        // 500 elements is well past any private "first N items" cap a parser might invent.
        const int elementCount = 500;
        var gguf = BuildGguf(arrayLength: elementCount);
        using var source = new MemorySource(gguf);
        var engine = new ParserEngine(ParserRegistry.CreateDefault());
        var document = engine.Parse(source, "model.gguf");

        var tokens = document.Root.Children
            .Where(static child => child.Name == "Metadata")
            .Select(node => engine.ParseNode(source, document, node).Fields)
            .Single(fields => fields.Any(static field => field.Key == "key" && field.Value == "tokenizer.ggml.tokens"));

        Assert.Contains(tokens, static field => field.Key == "<ElementCount>" && field.Value == "500");
        Assert.Contains(tokens, static field => field.Key == "value[0]" && field.Value == "token0");
        Assert.Contains(tokens, static field => field.Key == "value[499]" && field.Value == "token499");

        var valueFields = tokens.Count(static field => field.Key.StartsWith("value[", StringComparison.Ordinal));
        Assert.Equal(elementCount, valueFields);

        // No truncation marker of any kind may appear.
        Assert.DoesNotContain(tokens, static field => field.Key == "<RemainingElementCount>");
        Assert.DoesNotContain(tokens, static field => field.Kind is FieldKind.Warning or FieldKind.Note);
        Assert.DoesNotContain(document.Diagnostics, static diagnostic => diagnostic.Code == DiagnosticCodes.LimitRecords);
    }

    [Fact]
    public void TruncatedTensorDataIsClampedAndReported()
    {
        // Truncating inside the tensor-data region keeps the header intact, which is the case the
        // clamp is meant to cover.
        var gguf = BuildGguf();
        var dataStart = gguf.Length - 64;
        var truncated = gguf[..(dataStart + 32)];
        using var source = new MemorySource(truncated);
        var engine = new ParserEngine(ParserRegistry.CreateDefault());
        var document = engine.Parse(source, "truncated.gguf");

        // The header area is intact, so the tree stays valid; only the data region is shorter.
        Assert.Empty(NodeTreeValidator.Validate(document.Root, source.Length, requirePayloadCoverage: true));
        var data = document.Root.Children.Single(static child => child.Name == "TensorData");
        Assert.Equal(source.Length, data.Range.End);
        Assert.Contains(
            engine.ParseNode(source, document, data).Fields,
            static field => field.Key == "<TensorDataLength>");
    }

    [Fact]
    public void UnsupportedVersionIsStillParsedWithADiagnostic()
    {
        var gguf = BuildGguf(version: 2);
        using var source = new MemorySource(gguf);
        var engine = new ParserEngine(ParserRegistry.CreateDefault());
        var document = engine.Parse(source, "old.gguf");

        Assert.Equal("gguf", document.Parser.Id);
        Assert.Contains(document.Diagnostics, static diagnostic => diagnostic.Code == DiagnosticCodes.UnsupportedVersion);
    }

    [Fact]
    public void NonGgufDataFallsBackToRaw()
    {
        var bytes = new byte[256];
        bytes.AsSpan().Fill(0x33);
        using var source = new MemorySource(bytes);
        var engine = new ParserEngine(ParserRegistry.CreateDefault());
        var document = engine.Parse(source, "notgguf.bin");

        Assert.Equal("raw", document.Parser.Id);
    }

    // ---- sample builder --------------------------------------------------------------------

    private sealed record Meta(string Key, uint Type, object Value);

    /// <summary>
    /// Builds a small but structurally complete GGUF: five metadata entries, two tensor infos, the
    /// alignment gap and a tensor-data blob.
    /// </summary>
    private static byte[] BuildGguf(
        bool padHeaderToAlignment = true,
        int arrayLength = 3,
        uint version = 3)
    {
        var metadata = new List<Meta>
        {
            new("general.architecture", GgufConstants.MetadataTypeString, "llama"),
            new("general.name", GgufConstants.MetadataTypeString, "Test Model"),
            new("general.size_label", GgufConstants.MetadataTypeString, "1B"),
            new("general.quantization_version", GgufConstants.MetadataTypeUInt32, 2u),
            new("general.alignment", GgufConstants.MetadataTypeUInt32, 32u),
        };

        // The tokenizer array is added separately so tests can vary its length.
        if (arrayLength > 0)
        {
            metadata.Add(new Meta("tokenizer.ggml.tokens", GgufConstants.MetadataTypeArray, Enumerable.Range(0, arrayLength).Select(i => $"token{i}").ToArray()));
        }

        var body = new List<byte>();
        foreach (var meta in metadata)
        {
            WriteString(body, meta.Key);
            WriteUInt32(body, meta.Type);
            WriteValue(body, meta.Type, meta.Value);
        }

        var tensors = new List<byte>();
        WriteString(tensors, "token_embd.weight");
        WriteUInt32(tensors, 2);
        WriteUInt64(tensors, 128);
        WriteUInt64(tensors, 64);
        WriteUInt32(tensors, 1);  // F16
        WriteUInt64(tensors, 0);

        WriteString(tensors, "output.weight");
        WriteUInt32(tensors, 1);
        WriteUInt64(tensors, 128);
        WriteUInt32(tensors, 0);  // F32
        WriteUInt64(tensors, 16384);

        var file = new List<byte>();
        file.AddRange(Encoding.ASCII.GetBytes("GGUF"));
        WriteUInt32(file, version);
        WriteUInt64(file, 2);                     // tensor_count
        WriteUInt64(file, (ulong)metadata.Count); // metadata_kv_count
        file.AddRange(body);
        file.AddRange(tensors);

        if (padHeaderToAlignment)
        {
            var remainder = file.Count % 32;
            if (remainder != 0)
            {
                file.AddRange(new byte[32 - remainder]);
            }
        }

        // A short tensor-data blob; the tree only needs a non-empty region.
        file.AddRange(new byte[64]);
        return file.ToArray();
    }

    private static void WriteValue(List<byte> destination, uint type, object value)
    {
        switch (type)
        {
            case GgufConstants.MetadataTypeString:
                WriteString(destination, (string)value);
                break;
            case GgufConstants.MetadataTypeUInt32:
                WriteUInt32(destination, Convert.ToUInt32(value, System.Globalization.CultureInfo.InvariantCulture));
                break;
            case GgufConstants.MetadataTypeArray:
                {
                    // Arrays of strings only; the element type is written by the sample.
                    WriteUInt32(destination, GgufConstants.MetadataTypeString);
                    var items = (string[])value;
                    WriteUInt64(destination, (ulong)items.Length);
                    foreach (var item in items)
                    {
                        WriteString(destination, item);
                    }

                    break;
                }

            default:
                throw new NotSupportedException($"Test builder does not write metadata type {type}.");
        }
    }

    private static void WriteString(List<byte> destination, string value)
    {
        var bytes = Encoding.UTF8.GetBytes(value);
        WriteUInt64(destination, (ulong)bytes.Length);
        destination.AddRange(bytes);
    }

    private static void WriteUInt32(List<byte> destination, uint value)
    {
        Span<byte> buffer = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(buffer, value);
        destination.AddRange(buffer.ToArray());
    }

    private static void WriteUInt64(List<byte> destination, ulong value)
    {
        Span<byte> buffer = stackalloc byte[8];
        BinaryPrimitives.WriteUInt64LittleEndian(buffer, value);
        destination.AddRange(buffer.ToArray());
    }
}
