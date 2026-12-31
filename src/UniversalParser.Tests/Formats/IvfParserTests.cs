using System.Buffers.Binary;
using System.Text;
using UniversalParser.Core.Binary;
using UniversalParser.Core.Model;
using UniversalParser.Core.Parsing;
using UniversalParser.Core.Validation;

namespace UniversalParser.Tests.Formats;

/// <summary>
/// IVF video container coverage: DKIF header, frame records, extra header bytes, declared frame
/// count hints and explicit truncated/zero-fill/trailing ranges. Samples are built in memory.
/// </summary>
public sealed class IvfParserTests
{
    [Fact]
    public void IvfHeaderAndFramesParse()
    {
        var file = BuildIvf(frames:
        [
            new FrameSpec(4, 0, [1, 2, 3, 4]),
            new FrameSpec(3, 3000, [5, 6, 7]),
        ]);
        using var source = new MemorySource(file);
        var engine = new ParserEngine(ParserRegistry.CreateDefault());
        var document = engine.Parse(source, "sample.ivf");

        Assert.Equal("ivf", document.Parser.Id);
        Assert.Equal("Indeo Video Format (IVF)", document.Root.Name);
        Assert.Empty(document.Diagnostics);
        Assert.Empty(NodeTreeValidator.Validate(document.Root, source.Length, requirePayloadCoverage: true));
        Assert.Equal(["FileHeader", "Frame[0]", "Frame[1]"], document.Root.Children.Select(static node => node.Name));
        Assert.All(document.Root.Children, static node => Assert.Equal(NodeKind.Leaf, node.Kind));

        var headerResult = engine.ParseNode(source, document, document.Root.Children[0]);
        Assert.Equal("FileHeader 'DKIF'", headerResult.Title);
        Assert.Equal("0", FieldValue(headerResult, "version"));
        Assert.Equal("32", FieldValue(headerResult, "headerLength"));
        Assert.Equal("VP90", FieldValue(headerResult, "codec"));
        Assert.Equal("VP9", FieldValue(headerResult, "<CodecName>"));
        Assert.Equal("1920", FieldValue(headerResult, "width"));
        Assert.Equal("1080", FieldValue(headerResult, "height"));
        Assert.Equal("30000", FieldValue(headerResult, "timebaseDenominator"));
        Assert.Equal("1000", FieldValue(headerResult, "timebaseNumerator"));
        Assert.Equal("2", FieldValue(headerResult, "frameCount"));
        Assert.Equal("0", FieldValue(headerResult, "unused"));
        Assert.Equal("30", FieldValue(headerResult, "<FrameRate>"));
        Assert.Empty(headerResult.Diagnostics);

        var firstFrame = engine.ParseNode(source, document, document.Root.Children[1]);
        Assert.Equal("Frame", firstFrame.Title);
        Assert.Equal("4", FieldValue(firstFrame, "size"));
        Assert.Equal("0", FieldValue(firstFrame, "timestamp"));
        Assert.Equal("4", FieldValue(firstFrame, "<PayloadLength>"));
        Assert.Empty(firstFrame.Diagnostics);

        var secondFrame = engine.ParseNode(source, document, document.Root.Children[2]);
        Assert.Equal("3", FieldValue(secondFrame, "size"));
        Assert.Equal("3000", FieldValue(secondFrame, "timestamp"));
        Assert.Equal("3", FieldValue(secondFrame, "<PayloadLength>"));

        var rootResult = engine.ParseNode(source, document, document.Root);
        Assert.Equal("2", FieldValue(rootResult, "<FrameCount>"));
        Assert.Equal("VP90 (VP9)", FieldValue(rootResult, "<Codec>"));
        Assert.Equal("1920", FieldValue(rootResult, "<ImageWidth>"));
        Assert.Equal("1080", FieldValue(rootResult, "<ImageHeight>"));
        Assert.Equal("30", FieldValue(rootResult, "<FrameRate>"));

        var ntscFile = BuildIvf(denominator: 24000, numerator: 1001, frames: [new FrameSpec(1, 0, [0])]);
        using var ntscSource = new MemorySource(ntscFile);
        var ntscDocument = engine.Parse(ntscSource, "ntsc.ivf");
        var ntscHeader = engine.ParseNode(ntscSource, ntscDocument, ntscDocument.Root.Children[0]);
        Assert.Equal("23.976", FieldValue(ntscHeader, "<FrameRate>"));
    }

    [Fact]
    public void IvfProbeAcceptsDkifAndRejectsOthers()
    {
        var registry = ParserRegistry.CreateDefault();
        using (var source = new MemorySource(BuildIvf(frames: [new FrameSpec(1, 0, [0])])))
        {
            var detection = registry.Detect(source, ParseLimits.Default);
            Assert.Equal("ivf", detection.Parser.Id);
            Assert.Equal(ProbeConfidence.Strong, detection.Probe.Confidence);
        }

        using (var source = new MemorySource(Encoding.ASCII.GetBytes("DK")))
        {
            var detection = registry.Detect(source, ParseLimits.Default);
            Assert.Equal("ivf", detection.Parser.Id);
            Assert.Equal(ProbeConfidence.Weak, detection.Probe.Confidence);
        }

        using (var source = new MemorySource(Encoding.ASCII.GetBytes("DKIF").Concat(new byte[20]).ToArray()))
        {
            var detection = registry.Detect(source, ParseLimits.Default);
            Assert.Equal("ivf", detection.Parser.Id);
            Assert.Equal(ProbeConfidence.Weak, detection.Probe.Confidence);
        }

        using (var source = new MemorySource(BuildIvf(version: 1)))
        {
            var detection = registry.Detect(source, ParseLimits.Default);
            Assert.Equal("ivf", detection.Parser.Id);
            Assert.Equal(ProbeConfidence.Weak, detection.Probe.Confidence);
        }

        using (var source = new MemorySource(BuildIvf(headerLength: 16)))
        {
            var detection = registry.Detect(source, ParseLimits.Default);
            Assert.Equal("ivf", detection.Parser.Id);
            Assert.Equal(ProbeConfidence.Weak, detection.Probe.Confidence);
        }

        using (var source = new MemorySource(BuildIvf(headerLength: 100)))
        {
            var detection = registry.Detect(source, ParseLimits.Default);
            Assert.Equal("ivf", detection.Parser.Id);
            Assert.Equal(ProbeConfidence.Weak, detection.Probe.Confidence);
        }

        using (var source = new MemorySource(Encoding.ASCII.GetBytes("RIFF\x04\x00\x00\x00WAVE")))
        {
            var detection = registry.Detect(source, ParseLimits.Default);
            Assert.NotEqual("ivf", detection.Parser.Id);
        }
    }

    [Fact]
    public void IvfExtraHeaderLengthIsExplicit()
    {
        var padded = BuildIvf(headerExtension: new byte[8], frames: [new FrameSpec(1, 0, [0])]);
        using (var source = new MemorySource(padded))
        {
            var engine = new ParserEngine(ParserRegistry.CreateDefault());
            var document = engine.Parse(source, "padded.ivf");
            Assert.Empty(document.Diagnostics);
            Assert.Empty(NodeTreeValidator.Validate(document.Root, source.Length, requirePayloadCoverage: true));
            Assert.Equal(["FileHeader", "<padding>", "Frame[0]"], document.Root.Children.Select(static node => node.Name));
            Assert.Equal(8, document.Root.Children[1].Range.Length);
            var headerResult = engine.ParseNode(source, document, document.Root.Children[0]);
            Assert.Equal("40", FieldValue(headerResult, "headerLength"));
        }

        var extended = BuildIvf(headerExtension: [1, 2, 3, 4], frames: [new FrameSpec(1, 0, [0])]);
        using (var source = new MemorySource(extended))
        {
            var engine = new ParserEngine(ParserRegistry.CreateDefault());
            var document = engine.Parse(source, "extended.ivf");
            Assert.Empty(document.Diagnostics);
            Assert.Empty(NodeTreeValidator.Validate(document.Root, source.Length, requirePayloadCoverage: true));
            Assert.Equal(["FileHeader", "<unparsed data>", "Frame[0]"], document.Root.Children.Select(static node => node.Name));
            Assert.Equal(NodeKind.Unparsed, document.Root.Children[1].Kind);
        }
    }

    [Fact]
    public void IvfTruncatedStructuresAndCountMismatchStayExplicit()
    {
        var engine = new ParserEngine(ParserRegistry.CreateDefault());
        var shortHeader = Encoding.ASCII.GetBytes("DKIF").Concat(new byte[20]).ToArray();
        using (var source = new MemorySource(shortHeader))
        {
            var document = engine.Parse(source, "short-header.ivf");
            Assert.Contains(document.Diagnostics, static diagnostic => diagnostic.Code == DiagnosticCodes.TruncatedHeader);
            Assert.Empty(NodeTreeValidator.Validate(document.Root, source.Length, requirePayloadCoverage: true));
            var header = Assert.Single(document.Root.Children);
            Assert.Equal("FileHeader", header.Name);
            Assert.Equal(24, header.Range.Length);
            var headerResult = engine.ParseNode(source, document, header);
            Assert.Contains(headerResult.Diagnostics, static diagnostic => diagnostic.Code == DiagnosticCodes.TruncatedHeader);
        }

        var truncatedFrame = BuildIvf(frameCount: 1, frames: [new FrameSpec(10, 0, [1, 2, 3])]);
        using (var source = new MemorySource(truncatedFrame))
        {
            var document = engine.Parse(source, "truncated-frame.ivf");
            Assert.Contains(document.Diagnostics, static diagnostic => diagnostic.Code == DiagnosticCodes.TruncatedPayload);
            Assert.Empty(NodeTreeValidator.Validate(document.Root, source.Length, requirePayloadCoverage: true));
            var frame = Assert.Single(document.Root.Children, static node => node.Name == "Frame[0]");
            Assert.Equal(15, frame.Range.Length);
            var frameResult = engine.ParseNode(source, document, frame);
            Assert.Equal("10", FieldValue(frameResult, "size"));
            Assert.Equal("3", FieldValue(frameResult, "<PayloadLength>"));
            Assert.Contains(frameResult.Diagnostics, static diagnostic => diagnostic.Code == DiagnosticCodes.TruncatedPayload);
        }

        var trailing = BuildIvf(frames: [new FrameSpec(1, 0, [0])]).Concat(new byte[5]).ToArray();
        using (var source = new MemorySource(trailing))
        {
            var document = engine.Parse(source, "trailing.ivf");
            Assert.Contains(document.Diagnostics, static diagnostic => diagnostic.Code == DiagnosticCodes.TruncatedHeader);
            Assert.Empty(NodeTreeValidator.Validate(document.Root, source.Length, requirePayloadCoverage: true));
            var trailingNode = Assert.Single(document.Root.Children, static node => node.Name == "<trailing data>");
            Assert.Equal(5, trailingNode.Range.Length);
        }

        var mismatchedCount = BuildIvf(frameCount: 2, frames: [new FrameSpec(1, 0, [0])]);
        using (var source = new MemorySource(mismatchedCount))
        {
            var document = engine.Parse(source, "count-mismatch.ivf");
            Assert.Contains(document.Diagnostics, static diagnostic => diagnostic.Code == DiagnosticCodes.SchemaMismatch);
            Assert.Empty(NodeTreeValidator.Validate(document.Root, source.Length, requirePayloadCoverage: true));
        }
    }

    [Fact]
    public void IvfZeroFillAndFrameCountPlaceholderStayExplicit()
    {
        var engine = new ParserEngine(ParserRegistry.CreateDefault());
        var zeroFill = BuildIvf().Concat(new byte[24]).ToArray();
        using (var source = new MemorySource(zeroFill))
        {
            var document = engine.Parse(source, "zero-fill.ivf");
            Assert.Contains(document.Diagnostics, static diagnostic => diagnostic.Code == DiagnosticCodes.InvalidLength);
            Assert.Empty(NodeTreeValidator.Validate(document.Root, source.Length, requirePayloadCoverage: true));
            var fill = Assert.Single(document.Root.Children, static node => node.Name == "<zero fill>");
            Assert.Equal(24, fill.Range.Length);
        }

        var placeholder = BuildIvf(frameCount: uint.MaxValue, frames: [new FrameSpec(1, 0, [0])]);
        using (var source = new MemorySource(placeholder))
        {
            var document = engine.Parse(source, "placeholder.ivf");
            Assert.Empty(document.Diagnostics);
            Assert.Empty(NodeTreeValidator.Validate(document.Root, source.Length, requirePayloadCoverage: true));
            var rootResult = engine.ParseNode(source, document, document.Root);
            Assert.Equal("1", FieldValue(rootResult, "<FrameCount>"));
        }
    }

    private sealed record FrameSpec(uint Size, ulong Timestamp, byte[] Payload);

    private static byte[] BuildIvf(
        byte[]? headerExtension = null,
        ushort? headerLength = null,
        uint? frameCount = null,
        ushort version = 0,
        string codec = "VP90",
        ushort width = 1920,
        ushort height = 1080,
        uint denominator = 30000,
        uint numerator = 1000,
        uint unused = 0,
        FrameSpec[]? frames = null)
    {
        frames ??= [];
        headerExtension ??= [];
        var actualHeaderLength = headerLength ?? (ushort)(32 + headerExtension.Length);
        var file = new List<byte>();
        file.AddRange("DKIF"u8.ToArray());
        file.AddRange(Le16(version));
        file.AddRange(Le16(actualHeaderLength));
        file.AddRange(Encoding.ASCII.GetBytes(codec));
        file.AddRange(Le16(width));
        file.AddRange(Le16(height));
        file.AddRange(Le32(denominator));
        file.AddRange(Le32(numerator));
        file.AddRange(Le32(frameCount ?? (uint)frames.Length));
        file.AddRange(Le32(unused));
        file.AddRange(headerExtension);
        foreach (var frame in frames)
        {
            file.AddRange(Le32(frame.Size));
            file.AddRange(Le64(frame.Timestamp));
            file.AddRange(frame.Payload);
        }

        return file.ToArray();
    }

    private static byte[] Le16(ushort value)
    {
        var bytes = new byte[2];
        BinaryPrimitives.WriteUInt16LittleEndian(bytes, value);
        return bytes;
    }

    private static byte[] Le32(uint value)
    {
        var bytes = new byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, value);
        return bytes;
    }

    private static byte[] Le64(ulong value)
    {
        var bytes = new byte[8];
        BinaryPrimitives.WriteUInt64LittleEndian(bytes, value);
        return bytes;
    }

    private static string? FieldValue(NodeParseResult result, string key)
    {
        foreach (var field in result.Fields)
        {
            if (field.Key == key)
            {
                return field.Value;
            }
        }

        return null;
    }
}
