using System.Buffers.Binary;
using System.Text;
using UniversalParser.Core.Binary;
using UniversalParser.Core.Model;
using UniversalParser.Core.Parsing;
using UniversalParser.Core.Validation;

namespace UniversalParser.Tests.Formats;

/// <summary>
/// FMOD FSB5 coverage: base header, variable sample headers with extra chunks, name table, sample
/// data ranges, version 0 layout and explicit truncated/padding/trailing cases. Samples are built
/// in memory.
/// </summary>
public sealed class Fsb5ParserTests
{
    [Fact]
    public void Fsb5HeaderSampleHeadersNamesAndDataParse()
    {
        var file = BuildFsb5(
            version: 1,
            codec: 15,
            samples:
            [
                new SampleSpec(8, 1, 0, 1000, [new TestChunk(11, Combine(Le32(0x12345678), Le32(32)))]),
                new SampleSpec(
                    0,
                    0,
                    1,
                    500,
                    [new TestChunk(1, [2]), new TestChunk(2, Le32(96000)), new TestChunk(3, Combine(Le32(10), Le32(99)))]),
            ],
            names: ["one", "two"],
            data: Enumerable.Range(0, 128).Select(static value => (byte)value).ToArray());
        using var source = new MemorySource(file);
        var engine = new ParserEngine(ParserRegistry.CreateDefault());
        var document = engine.Parse(source, "sample.fsb");

        Assert.Equal("fsb5", document.Parser.Id);
        Assert.Equal("FMOD SoundBank (FSB5)", document.Root.Name);
        Assert.Empty(document.Diagnostics);
        Assert.Empty(NodeTreeValidator.Validate(document.Root, source.Length, requirePayloadCoverage: true));
        Assert.Equal(
            ["FileHeader", "SampleHeaders", "NameTable", "SampleData"],
            document.Root.Children.Select(static node => node.Name));

        var headerResult = engine.ParseNode(source, document, document.Root.Children[0]);
        Assert.Equal("FileHeader 'FSB5'", headerResult.Title);
        Assert.Equal("1", FieldValue(headerResult, "version"));
        Assert.Equal("2", FieldValue(headerResult, "sampleCount"));
        Assert.Equal("15 (Vorbis)", FieldValue(headerResult, "codec"));
        Assert.Equal("1", FieldValue(headerResult, "reserved"));
        Assert.Equal("0x00000000", FieldValue(headerResult, "flags"));
        Assert.Equal("00 01 02 03 04 05 06 07 08 09 0A 0B 0C 0D 0E 0F", FieldValue(headerResult, "hash"));
        Assert.Equal("10 11 12 13 14 15 16 17", FieldValue(headerResult, "subHash"));
        Assert.Equal("140", FieldValue(headerResult, "<SampleDataOffset>"));
        Assert.Empty(headerResult.Diagnostics);

        var sampleHeadersNode = document.Root.Children[1];
        Assert.Equal(
            ["SampleHeader[0]", "SampleHeader[1]", "<padding>"],
            sampleHeadersNode.Children.Select(static node => node.Name));
        Assert.Equal(NodeKind.Padding, sampleHeadersNode.Children[2].Kind);

        var firstHeader = engine.ParseNode(source, document, sampleHeadersNode.Children[0]);
        Assert.Equal("SampleHeader", firstHeader.Title);
        Assert.Equal("44100", FieldValue(firstHeader, "<SampleRate>"));
        Assert.Equal("2", FieldValue(firstHeader, "<Channels>"));
        Assert.Equal("0", FieldValue(firstHeader, "<DataOffset>"));
        Assert.Equal("1000", FieldValue(firstHeader, "<SampleFrames>"));
        Assert.Equal("1", FieldValue(firstHeader, "<ExtraChunkCount>"));
        Assert.Equal("11 (VorbisData)", FieldValue(firstHeader, "Chunk[0].type"));
        Assert.Equal("8", FieldValue(firstHeader, "Chunk[0].size"));
        Assert.Equal("0x12345678", FieldValue(firstHeader, "Chunk[0].crc32"));
        Assert.Equal("32", FieldValue(firstHeader, "Chunk[0].seekTableSize"));
        Assert.Empty(firstHeader.Diagnostics);

        var secondHeader = engine.ParseNode(source, document, sampleHeadersNode.Children[1]);
        Assert.Equal("96000", FieldValue(secondHeader, "<SampleRate>"));
        Assert.Equal("2", FieldValue(secondHeader, "<Channels>"));
        Assert.Equal("32", FieldValue(secondHeader, "<DataOffset>"));
        Assert.Equal("500", FieldValue(secondHeader, "<SampleFrames>"));
        Assert.Equal("3", FieldValue(secondHeader, "<ExtraChunkCount>"));
        Assert.Equal("2", FieldValue(secondHeader, "Chunk[0].channels"));
        Assert.Equal("96000", FieldValue(secondHeader, "Chunk[1].frequency"));
        Assert.Equal("10", FieldValue(secondHeader, "Chunk[2].loopStart"));
        Assert.Equal("99", FieldValue(secondHeader, "Chunk[2].loopEnd"));
        Assert.Empty(secondHeader.Diagnostics);

        var nameResult = engine.ParseNode(source, document, document.Root.Children[2]);
        Assert.Equal("NameTable", nameResult.Title);
        Assert.Equal("8", FieldValue(nameResult, "Sample[0].nameOffset"));
        Assert.Equal("one\\0", FieldValue(nameResult, "Sample[0].Name"));
        Assert.Equal("12", FieldValue(nameResult, "Sample[1].nameOffset"));
        Assert.Equal("two\\0", FieldValue(nameResult, "Sample[1].Name"));

        var dataNode = document.Root.Children[3];
        Assert.Equal(["SampleData[0]", "SampleData[1]"], dataNode.Children.Select(static node => node.Name));
        var firstData = engine.ParseNode(source, document, dataNode.Children[0]);
        Assert.Equal("SampleData", firstData.Title);
        Assert.Equal("0", FieldValue(firstData, "<DataOffset>"));
        Assert.Equal("32", FieldValue(firstData, "<PayloadLength>"));
        var secondData = engine.ParseNode(source, document, dataNode.Children[1]);
        Assert.Equal("32", FieldValue(secondData, "<DataOffset>"));
        Assert.Equal("96", FieldValue(secondData, "<PayloadLength>"));

        var rootResult = engine.ParseNode(source, document, document.Root);
        Assert.Equal("2", FieldValue(rootResult, "<SampleCount>"));
        Assert.Equal("2", FieldValue(rootResult, "<SampleDataCount>"));
        Assert.Equal("15 (Vorbis)", FieldValue(rootResult, "<Codec>"));
    }

    [Fact]
    public void Fsb5ProbeAcceptsFsb5AndRejectsOthers()
    {
        var registry = ParserRegistry.CreateDefault();
        var valid = BuildFsb5(samples: [new SampleSpec(9, 1, 0, 100, [])], data: new byte[32]);
        using (var source = new MemorySource(valid))
        {
            var detection = registry.Detect(source, ParseLimits.Default);
            Assert.Equal("fsb5", detection.Parser.Id);
            Assert.Equal(ProbeConfidence.Strong, detection.Probe.Confidence);
        }

        using (var source = new MemorySource(Encoding.ASCII.GetBytes("FS")))
        {
            var detection = registry.Detect(source, ParseLimits.Default);
            Assert.Equal("fsb5", detection.Parser.Id);
            Assert.Equal(ProbeConfidence.Weak, detection.Probe.Confidence);
        }

        using (var source = new MemorySource(Encoding.ASCII.GetBytes("FSB5").Concat(new byte[20]).ToArray()))
        {
            var detection = registry.Detect(source, ParseLimits.Default);
            Assert.Equal("fsb5", detection.Parser.Id);
            Assert.Equal(ProbeConfidence.Weak, detection.Probe.Confidence);
        }

        var version2 = BuildFsb5(version: 2, samples: [new SampleSpec(9, 1, 0, 100, [])], data: new byte[32]);
        using (var source = new MemorySource(version2))
        {
            var detection = registry.Detect(source, ParseLimits.Default);
            Assert.Equal("fsb5", detection.Parser.Id);
            Assert.Equal(ProbeConfidence.Weak, detection.Probe.Confidence);
        }

        var mismatch = valid.Concat(new byte[5]).ToArray();
        using (var source = new MemorySource(mismatch))
        {
            var detection = registry.Detect(source, ParseLimits.Default);
            Assert.Equal("fsb5", detection.Parser.Id);
            Assert.Equal(ProbeConfidence.Weak, detection.Probe.Confidence);
        }

        using (var source = new MemorySource(Encoding.ASCII.GetBytes("RIFF\x04\x00\x00\x00WAVE")))
        {
            var detection = registry.Detect(source, ParseLimits.Default);
            Assert.NotEqual("fsb5", detection.Parser.Id);
        }
    }

    [Fact]
    public void Fsb5DataGapsAndDuplicateOffsetsStayExplicit()
    {
        var data = new byte[192];
        var file = BuildFsb5(
            samples:
            [
                new SampleSpec(9, 1, 2, 100, []),
                new SampleSpec(9, 1, 4, 100, []),
            ],
            data: data);
        using (var source = new MemorySource(file))
        {
            var engine = new ParserEngine(ParserRegistry.CreateDefault());
            var document = engine.Parse(source, "gaps.fsb");
            Assert.Empty(document.Diagnostics);
            Assert.Empty(NodeTreeValidator.Validate(document.Root, source.Length, requirePayloadCoverage: true));
            var dataNode = document.Root.Children[^1];
            Assert.Equal(
                ["<padding>", "SampleData[0]", "SampleData[1]"],
                dataNode.Children.Select(static node => node.Name));
            Assert.Equal(NodeKind.Padding, dataNode.Children[0].Kind);
            Assert.Equal(64, dataNode.Children[0].Range.Length);
        }

        var duplicate = BuildFsb5(
            samples:
            [
                new SampleSpec(9, 1, 0, 100, []),
                new SampleSpec(9, 1, 0, 100, []),
            ],
            data: new byte[64]);
        using (var source = new MemorySource(duplicate))
        {
            var engine = new ParserEngine(ParserRegistry.CreateDefault());
            var document = engine.Parse(source, "duplicate.fsb");
            Assert.Contains(document.Diagnostics, static diagnostic => diagnostic.Code == DiagnosticCodes.InvalidLength);
            Assert.Empty(NodeTreeValidator.Validate(document.Root, source.Length, requirePayloadCoverage: true));
            var dataNode = document.Root.Children[^1];
            Assert.Equal("SampleData[0]", Assert.Single(dataNode.Children).Name);
        }
    }

    [Fact]
    public void Fsb5TruncatedAndTrailingSectionsStayExplicit()
    {
        var engine = new ParserEngine(ParserRegistry.CreateDefault());
        using (var source = new MemorySource(Encoding.ASCII.GetBytes("FSB5").Concat(new byte[20]).ToArray()))
        {
            var document = engine.Parse(source, "short-header.fsb");
            Assert.Contains(document.Diagnostics, static diagnostic => diagnostic.Code == DiagnosticCodes.TruncatedHeader);
            Assert.Empty(NodeTreeValidator.Validate(document.Root, source.Length, requirePayloadCoverage: true));
            var header = Assert.Single(document.Root.Children);
            Assert.Equal("FileHeader", header.Name);
            Assert.Equal(24, header.Range.Length);
            var headerResult = engine.ParseNode(source, document, header);
            Assert.Contains(headerResult.Diagnostics, static diagnostic => diagnostic.Code == DiagnosticCodes.TruncatedHeader);
        }

        var trailing = BuildFsb5(samples: [new SampleSpec(9, 1, 0, 100, [])], data: new byte[32])
            .Concat(new byte[] { 1, 2, 3, 4, 5 })
            .ToArray();
        using (var source = new MemorySource(trailing))
        {
            var document = engine.Parse(source, "trailing.fsb");
            Assert.Contains(document.Diagnostics, static diagnostic => diagnostic.Code == DiagnosticCodes.SchemaMismatch);
            Assert.Contains(document.Diagnostics, static diagnostic => diagnostic.Code == DiagnosticCodes.TrailingData);
            Assert.Empty(NodeTreeValidator.Validate(document.Root, source.Length, requirePayloadCoverage: true));
            var trailingNode = Assert.Single(document.Root.Children, static node => node.Name == "<trailing data>");
            Assert.Equal(5, trailingNode.Range.Length);
        }

        var outOfRange = BuildFsb5(samples: [new SampleSpec(9, 1, 10, 100, [])], data: Enumerable.Repeat((byte)0xAA, 64).ToArray());
        using (var source = new MemorySource(outOfRange))
        {
            var document = engine.Parse(source, "out-of-range.fsb");
            Assert.Contains(document.Diagnostics, static diagnostic => diagnostic.Code == DiagnosticCodes.InvalidLength);
            Assert.Empty(NodeTreeValidator.Validate(document.Root, source.Length, requirePayloadCoverage: true));
            var dataNode = document.Root.Children[^1];
            Assert.Equal("<unparsed data>", Assert.Single(dataNode.Children).Name);
        }
    }

    [Fact]
    public void Fsb5Version0HeaderAndInvalidRateIndexWork()
    {
        var version0 = BuildFsb5(
            version: 0,
            codec: 2,
            samples: [new SampleSpec(9, 1, 0, 100, [])],
            data: new byte[32]);
        using (var source = new MemorySource(version0))
        {
            var engine = new ParserEngine(ParserRegistry.CreateDefault());
            var document = engine.Parse(source, "v0.fsb");
            Assert.Empty(document.Diagnostics);
            Assert.Empty(NodeTreeValidator.Validate(document.Root, source.Length, requirePayloadCoverage: true));
            var headerResult = engine.ParseNode(source, document, document.Root.Children[0]);
            Assert.Equal("0", FieldValue(headerResult, "version"));
            Assert.Equal("2 (PCM16)", FieldValue(headerResult, "codec"));
            Assert.Equal("0", FieldValue(headerResult, "unknown1"));
            Assert.Equal("0", FieldValue(headerResult, "unknown2"));
            Assert.Equal("00 01 02 03 04 05 06 07 08 09 0A 0B 0C 0D 0E 0F", FieldValue(headerResult, "hash"));
            Assert.Equal("10 11 12 13 14 15 16 17", FieldValue(headerResult, "subHash"));
            var sampleHeader = engine.ParseNode(
                source,
                document,
                document.Root.Children[1].Children[0]);
            Assert.Equal("48000", FieldValue(sampleHeader, "<SampleRate>"));
            Assert.Equal("2", FieldValue(sampleHeader, "<Channels>"));
            Assert.Empty(sampleHeader.Diagnostics);
        }

        var invalidRate = BuildFsb5(samples: [new SampleSpec(12, 1, 0, 100, [])], data: new byte[32]);
        using (var source = new MemorySource(invalidRate))
        {
            var engine = new ParserEngine(ParserRegistry.CreateDefault());
            var document = engine.Parse(source, "invalid-rate.fsb");
            var sampleHeader = engine.ParseNode(
                source,
                document,
                document.Root.Children[1].Children[0]);
            Assert.Null(FieldValue(sampleHeader, "<SampleRate>"));
            Assert.Contains(sampleHeader.Diagnostics, static diagnostic => diagnostic.Code == DiagnosticCodes.SchemaMismatch);
        }
    }

    private sealed record TestChunk(uint Type, byte[] Payload);

    private sealed record SampleSpec(int RateIndex, int ChannelsCode, uint OffsetBlocks, uint SampleFrames, TestChunk[] Chunks);

    private static byte[] BuildFsb5(
        uint version = 1,
        uint codec = 15,
        uint flags = 0,
        SampleSpec[]? samples = null,
        string[]? names = null,
        byte[]? data = null,
        uint? declaredSampleCount = null,
        uint? declaredSampleHeadersSize = null,
        uint? declaredNameTableSize = null,
        uint? declaredSampleDataSize = null)
    {
        samples ??= [];
        data ??= [];
        var sampleHeaderBytes = new List<byte>();
        foreach (var sample in samples)
        {
            sampleHeaderBytes.AddRange(BuildSampleHeader(sample));
        }

        if (sampleHeaderBytes.Count > 0)
        {
            var padding = (32 - (sampleHeaderBytes.Count % 32)) % 32;
            sampleHeaderBytes.AddRange(new byte[padding]);
        }

        var nameTable = names is { Length: > 0 } ? BuildNameTable(names) : [];
        var baseHeaderSize = version == 0 ? 64 : 60;
        var header = new List<byte>();
        header.AddRange("FSB5"u8.ToArray());
        header.AddRange(Le32(version));
        header.AddRange(Le32(declaredSampleCount ?? (uint)samples.Length));
        header.AddRange(Le32(declaredSampleHeadersSize ?? (uint)sampleHeaderBytes.Count));
        header.AddRange(Le32(declaredNameTableSize ?? (uint)nameTable.Length));
        header.AddRange(Le32(declaredSampleDataSize ?? (uint)data.Length));
        header.AddRange(Le32(codec));
        header.AddRange(Le32(1));
        if (version == 0)
        {
            header.AddRange(Le32(0));
            header.AddRange(Le32(0));
            header.AddRange(Enumerable.Range(0, 16).Select(static value => (byte)value).ToArray());
            header.AddRange(Enumerable.Range(16, 8).Select(static value => (byte)value).ToArray());
        }
        else
        {
            header.AddRange(Le32(flags));
            header.AddRange(Enumerable.Range(0, 16).Select(static value => (byte)value).ToArray());
            header.AddRange(Enumerable.Range(16, 8).Select(static value => (byte)value).ToArray());
        }

        Assert.Equal(baseHeaderSize, header.Count);
        header.AddRange(sampleHeaderBytes);
        header.AddRange(nameTable);
        header.AddRange(data);
        return header.ToArray();
    }

    private static byte[] BuildSampleHeader(SampleSpec sample)
    {
        var mode = ((ulong)(sample.SampleFrames & 0x3FFF_FFFF) << 34)
            | ((ulong)(sample.OffsetBlocks & 0x07FF_FFFF) << 7)
            | ((ulong)(sample.ChannelsCode & 0x03) << 5)
            | ((ulong)(sample.RateIndex & 0x0F) << 1)
            | (sample.Chunks.Length > 0 ? 1UL : 0UL);
        var bytes = new List<byte>();
        bytes.AddRange(Le64(mode));
        for (var index = 0; index < sample.Chunks.Length; index++)
        {
            var chunk = sample.Chunks[index];
            var header = ((chunk.Type & 0x7F) << 25)
                | ((uint)(chunk.Payload.Length & 0x00FF_FFFF) << 1)
                | (index + 1 < sample.Chunks.Length ? 1U : 0U);
            bytes.AddRange(Le32(header));
            bytes.AddRange(chunk.Payload);
        }

        return bytes.ToArray();
    }

    private static byte[] BuildNameTable(string[] names)
    {
        var table = new List<byte>();
        var offset = 4 * names.Length;
        foreach (var name in names)
        {
            table.AddRange(Le32((uint)offset));
            offset += Encoding.UTF8.GetByteCount(name) + 1;
        }

        foreach (var name in names)
        {
            table.AddRange(Encoding.UTF8.GetBytes(name));
            table.Add(0);
        }

        return table.ToArray();
    }

    private static byte[] Combine(params byte[][] parts)
    {
        var file = new List<byte>();
        foreach (var part in parts)
        {
            file.AddRange(part);
        }

        return file.ToArray();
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
