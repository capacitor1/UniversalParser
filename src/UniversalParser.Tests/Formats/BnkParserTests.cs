using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using UniversalParser.Core.Binary;
using UniversalParser.Core.Model;
using UniversalParser.Core.Parsing;
using UniversalParser.Core.Validation;

namespace UniversalParser.Tests.Formats;

/// <summary>
/// Wwise SoundBank (BNK) coverage: chunk framing, BKHD/DIDX fields, embedded RIFF media parsed
/// through the shared RIFF parser, and HIRC object framing. Samples are built in memory.
/// </summary>
public sealed class BnkParserTests
{
    [Fact]
    public void BankChunksAndEmbeddedRiffMediaParse()
    {
        var riff1 = RiffWave(sampleRate: 8000);
        var riff2 = RiffWave(sampleRate: 16000);
        var bankHeader = BankHeader();
        var didx = new List<byte>();
        didx.AddRange(MediaEntry(0xAABBCCDD, 0, (uint)riff1.Length));
        didx.AddRange(MediaEntry(0x11223344, (uint)(riff1.Length + 4), (uint)riff2.Length));

        var data = new List<byte>();
        data.AddRange(riff1);
        data.AddRange(new byte[4]);
        data.AddRange(riff2);

        var hirc = new List<byte>();
        hirc.AddRange(Le32(2));
        hirc.AddRange(HircObject(2, 0x01020304));
        hirc.AddRange(HircObject(4, 0x05060708));

        var file = Combine(
            Chunk("BKHD", bankHeader),
            Chunk("DIDX", didx.ToArray()),
            Chunk("DATA", data.ToArray()),
            Chunk("HIRC", hirc.ToArray()));

        using var source = new MemorySource(file);
        var engine = new ParserEngine(ParserRegistry.CreateDefault());
        var document = engine.Parse(source, "sample.bnk");

        Assert.Equal("bnk", document.Parser.Id);
        Assert.Equal("Wwise SoundBank (BNK)", document.Root.Name);
        Assert.Empty(document.Diagnostics);
        Assert.Empty(NodeTreeValidator.Validate(document.Root, source.Length, requirePayloadCoverage: true));
        Assert.Equal(["BKHD", "DIDX", "DATA", "HIRC"], document.Root.Children.Select(static node => node.Name));
        Assert.Equal(
            [NodeKind.Leaf, NodeKind.Leaf, NodeKind.Container, NodeKind.Container],
            document.Root.Children.Select(static node => node.Kind));
        Assert.Equal("4", FieldValue(engine.ParseNode(source, document, document.Root), "<ChunkCount>"));

        var bkhd = engine.ParseNode(source, document, document.Root.Children[0]);
        Assert.Equal("BankHeader 'BKHD'", bkhd.Title);
        Assert.Empty(bkhd.Diagnostics);
        Assert.Equal("150", FieldValue(bkhd, "dwBankGeneratorVersion"));
        Assert.Equal("305419896", FieldValue(bkhd, "dwSoundBankID"));
        Assert.Equal("16", FieldValue(bkhd, "uAlignment"));
        Assert.Equal("9172", FieldValue(bkhd, "dwProjectID"));
        Assert.Equal("0", FieldValue(bkhd, "dwBankType"));
        Assert.Equal("00 01 02 03 04 05 06 07 08 09 0A 0B 0C 0D 0E 0F", FieldValue(bkhd, "Hash"));
        Assert.Equal("4", FieldValue(bkhd, "<PaddingLength>"));

        var didxResult = engine.ParseNode(source, document, document.Root.Children[1]);
        Assert.Equal("DataIndex 'DIDX'", didxResult.Title);
        Assert.Equal("2864434397", FieldValue(didxResult, "MediaIndex[0].id"));
        Assert.Equal("0", FieldValue(didxResult, "MediaIndex[0].offset"));
        Assert.Equal(riff1.Length.ToString(CultureInfo.InvariantCulture), FieldValue(didxResult, "MediaIndex[0].size"));
        Assert.Equal("287454020", FieldValue(didxResult, "MediaIndex[1].id"));
        Assert.Equal((riff1.Length + 4).ToString(CultureInfo.InvariantCulture), FieldValue(didxResult, "MediaIndex[1].offset"));

        var dataNode = document.Root.Children[2];
        Assert.Equal(NodeKind.Container, dataNode.Kind);
        Assert.Equal(["Media[0]", "<padding>", "Media[1]"], dataNode.Children.Select(static node => node.Name));
        Assert.Equal(4, dataNode.Children[1].Range.Length);
        Assert.Equal("2", FieldValue(engine.ParseNode(source, document, dataNode), "<MediaCount>"));

        var media = dataNode.Children[0];
        var mediaResult = engine.ParseNode(source, document, media);
        Assert.Equal("Media '0xAABBCCDD'", mediaResult.Title);
        Assert.Null(FieldValue(mediaResult, "MediaID"));
        Assert.Equal("0", FieldValue(mediaResult, "Offset"));
        Assert.Equal(riff1.Length.ToString(CultureInfo.InvariantCulture), FieldValue(mediaResult, "Size"));

        var riff = Assert.Single(media.Children);
        Assert.Equal("RIFF:WAVE", riff.Name);
        Assert.Equal(["fmt ", "data"], riff.Children.Select(static node => node.Name));
        var format = engine.ParseNode(source, document, riff.Children[0]);
        Assert.Equal("Format 'fmt '", format.Title);
        Assert.Equal("0x0001", FieldValue(format, "wFormatTag"));
        Assert.Equal("1", FieldValue(format, "nChannels"));
        Assert.Equal("8000", FieldValue(format, "nSamplesPerSec"));
        Assert.Empty(format.Diagnostics);

        var hircNode = document.Root.Children[3];
        Assert.Equal(NodeKind.Container, hircNode.Kind);
        Assert.Equal(["Sound", "Event"], hircNode.Children.Select(static node => node.Name));
        var hircResult = engine.ParseNode(source, document, hircNode);
        Assert.Equal("HircSection 'HIRC'", hircResult.Title);
        Assert.Equal("2", FieldValue(hircResult, "dwNumObjects"));

        var sound = engine.ParseNode(source, document, hircNode.Children[0]);
        Assert.Equal("Sound '0x01020304'", sound.Title);
        Assert.Equal("2 (Sound)", FieldValue(sound, "type"));
        Assert.Equal("4", FieldValue(sound, "size"));
        Assert.Equal("0", FieldValue(sound, "<PayloadLength>"));

        var evt = engine.ParseNode(source, document, hircNode.Children[1]);
        Assert.Equal("Event '0x05060708'", evt.Title);
        Assert.Equal("4 (Event)", FieldValue(evt, "type"));
    }

    [Fact]
    public void BnkProbeAcceptsBkhdAndRejectsOtherSignatures()
    {
        var registry = ParserRegistry.CreateDefault();
        using (var source = new MemorySource(Chunk("BKHD", BankHeader())))
        {
            var detection = registry.Detect(source, ParseLimits.Default);
            Assert.Equal("bnk", detection.Parser.Id);
            Assert.Equal(ProbeConfidence.Strong, detection.Probe.Confidence);
        }

        using (var source = new MemorySource(Encoding.ASCII.GetBytes("RIFF\x04\x00\x00\x00WAVE")))
        {
            var detection = registry.Detect(source, ParseLimits.Default);
            Assert.NotEqual("bnk", detection.Parser.Id);
        }

        using (var source = new MemorySource(Combine("BKHD"u8.ToArray(), Le32(40), new byte[12])))
        {
            var detection = registry.Detect(source, ParseLimits.Default);
            Assert.Equal("bnk", detection.Parser.Id);
            Assert.Equal(ProbeConfidence.Weak, detection.Probe.Confidence);
        }

        using (var source = new MemorySource(Chunk("BKHD", BankHeader(version: 0))))
        {
            var detection = registry.Detect(source, ParseLimits.Default);
            Assert.Equal("bnk", detection.Parser.Id);
            Assert.Equal(ProbeConfidence.Weak, detection.Probe.Confidence);
        }

        using (var source = new MemorySource(Chunk("BKHD", new byte[12])))
        {
            var detection = registry.Detect(source, ParseLimits.Default);
            Assert.Equal("bnk", detection.Parser.Id);
            Assert.Equal(ProbeConfidence.Weak, detection.Probe.Confidence);
        }
    }

    [Fact]
    public void UnknownAndKnownUnparsedChunksStayExplicit()
    {
        var file = Combine(
            Chunk("BKHD", BankHeader()),
            Chunk("STID", [1, 2, 3]),
            Chunk("ZZZZ", [4, 5, 6, 7, 8]),
            [9, 10, 11]);
        using var source = new MemorySource(file);
        var engine = new ParserEngine(ParserRegistry.CreateDefault());
        var document = engine.Parse(source, "unknown.bnk");

        Assert.Equal("bnk", document.Parser.Id);
        Assert.Equal(
            ["BKHD", "STID", "ZZZZ", "<trailing data>"],
            document.Root.Children.Select(static node => node.Name));
        Assert.Equal(NodeKind.Unparsed, document.Root.Children[1].Kind);
        Assert.Equal(NodeKind.Unparsed, document.Root.Children[2].Kind);
        Assert.Contains(document.Diagnostics, static diagnostic => diagnostic.Code == DiagnosticCodes.TruncatedHeader);
        Assert.Empty(NodeTreeValidator.Validate(document.Root, source.Length, requirePayloadCoverage: true));

        var known = engine.ParseNode(source, document, document.Root.Children[1]);
        Assert.Equal("StringTable 'STID'", known.Title);
        Assert.Equal("3", FieldValue(known, "<UnparsedPayloadLength>"));
        Assert.Empty(known.Diagnostics);

        var unknown = engine.ParseNode(source, document, document.Root.Children[2]);
        Assert.Equal("UnknownChunk 'ZZZZ'", unknown.Title);
        Assert.Equal("5", FieldValue(unknown, "<PayloadLength>"));
        Assert.Contains(unknown.Fields, static field => field.Kind == FieldKind.Note);
        Assert.Contains(unknown.Diagnostics, static diagnostic => diagnostic.Code == DiagnosticCodes.UnparsedPayload);
    }

    [Fact]
    public void ZeroFillStopsRootChunkScan()
    {
        var file = Combine(Chunk("BKHD", BankHeader()), new byte[16]);
        using var source = new MemorySource(file);
        var engine = new ParserEngine(ParserRegistry.CreateDefault());
        var document = engine.Parse(source, "zero-fill.bnk");

        Assert.Equal(["BKHD", "<zero fill>"], document.Root.Children.Select(static node => node.Name));
        Assert.Contains(document.Diagnostics, static diagnostic => diagnostic.Code == DiagnosticCodes.InvalidLength);
        Assert.Empty(NodeTreeValidator.Validate(document.Root, source.Length, requirePayloadCoverage: true));
        var synthetic = engine.ParseNode(source, document, document.Root.Children[1]);
        Assert.Equal("<zero fill>", synthetic.Title);
        Assert.Equal("16", FieldValue(synthetic, "<Length>"));
    }

    [Fact]
    public void DataIndexEdgeCasesAndMediaGapsAreExplicit()
    {
        var riff1 = RiffWave(sampleRate: 8000);
        var riff2 = RiffWave(sampleRate: 16000);
        var didx = new List<byte>();
        didx.AddRange(MediaEntry(1, 0, (uint)riff1.Length));
        didx.AddRange(MediaEntry(2, (uint)(riff1.Length + 4), (uint)riff2.Length));
        didx.AddRange(MediaEntry(3, (uint)(riff1.Length + 4 + riff2.Length + 8), 8));
        didx.AddRange(MediaEntry(4, (uint)(riff1.Length + 4 + riff2.Length + 16), 200));
        didx.AddRange(MediaEntry(5, 500, 10));
        didx.AddRange(MediaEntry(6, 0, 8));

        var data = new List<byte>();
        data.AddRange(riff1);
        data.AddRange([0xAA, 0xBB, 0xCC, 0xDD]);
        data.AddRange(riff2);
        data.AddRange(new byte[8]);
        data.AddRange("NOPE1234"u8.ToArray());
        data.AddRange("RIFF"u8.ToArray());
        data.AddRange(Le32(100));
        data.AddRange("WA"u8.ToArray());

        var file = Combine(
            Chunk("BKHD", BankHeader()),
            Chunk("DIDX", didx.ToArray()),
            Chunk("DATA", data.ToArray()));
        using var source = new MemorySource(file);
        var engine = new ParserEngine(ParserRegistry.CreateDefault());
        var document = engine.Parse(source, "edge.bnk");

        Assert.Equal("bnk", document.Parser.Id);
        Assert.Empty(NodeTreeValidator.Validate(document.Root, source.Length, requirePayloadCoverage: true));
        Assert.Contains(document.Diagnostics, static diagnostic => diagnostic.Code == DiagnosticCodes.InvalidLength);
        Assert.Contains(document.Diagnostics, static diagnostic => diagnostic.Code == DiagnosticCodes.TruncatedPayload);
        Assert.Contains(document.Diagnostics, static diagnostic => diagnostic.Code == DiagnosticCodes.InvalidSignature);

        var dataNode = document.Root.Children[2];
        Assert.Equal(
            ["Media[0]", "<unparsed data>", "Media[1]", "<padding>", "Media[2]", "Media[3]"],
            dataNode.Children.Select(static node => node.Name));
        Assert.Equal(NodeKind.Unparsed, dataNode.Children[1].Kind);
        Assert.Equal(NodeKind.Padding, dataNode.Children[3].Kind);
        Assert.Equal("4", FieldValue(engine.ParseNode(source, document, dataNode), "<MediaCount>"));

        var nonRiff = engine.ParseNode(source, document, dataNode.Children[4]);
        Assert.Equal("Media '0x00000003'", nonRiff.Title);
        Assert.Equal("108", FieldValue(nonRiff, "Offset"));
        Assert.Equal("8", FieldValue(nonRiff, "Size"));
        var nonRiffChild = Assert.Single(dataNode.Children[4].Children);
        Assert.Equal("<unparsed data>", nonRiffChild.Name);
        Assert.Equal(NodeKind.Unparsed, nonRiffChild.Kind);

        var truncatedMedia = dataNode.Children[5];
        Assert.Equal(10, truncatedMedia.Range.Length);
        var truncatedRiff = Assert.Single(truncatedMedia.Children);
        Assert.Equal("RIFF", truncatedRiff.Name);
        Assert.Equal(10, truncatedRiff.Range.Length);

        var didxResult = engine.ParseNode(source, document, document.Root.Children[1]);
        Assert.Equal("6", FieldValue(didxResult, "MediaIndex[5].id"));
        Assert.Equal("0", FieldValue(didxResult, "MediaIndex[5].offset"));
    }

    [Fact]
    public void HircObjectsAndTrailingBytesStayExplicit()
    {
        var hirc = new List<byte>();
        hirc.AddRange(Le32(2));
        hirc.AddRange(HircObject(0x99, 0x01020304));
        hirc.AddRange(HircObject(2, 0x05060708));
        hirc.AddRange([0xAA, 0xBB, 0xCC]);

        var file = Combine(Chunk("BKHD", BankHeader()), Chunk("HIRC", hirc.ToArray()));
        using var source = new MemorySource(file);
        var engine = new ParserEngine(ParserRegistry.CreateDefault());
        var document = engine.Parse(source, "hirc.bnk");

        Assert.Empty(NodeTreeValidator.Validate(document.Root, source.Length, requirePayloadCoverage: true));
        Assert.Contains(document.Diagnostics, static diagnostic => diagnostic.Code == DiagnosticCodes.SchemaMismatch);
        var hircNode = document.Root.Children[1];
        Assert.Equal(
            ["HircObject0x99", "Sound", "<unparsed data>"],
            hircNode.Children.Select(static node => node.Name));

        var unknown = engine.ParseNode(source, document, hircNode.Children[0]);
        Assert.Equal("HircObject0x99 '0x01020304'", unknown.Title);
        Assert.Equal("153 (HircObject0x99)", FieldValue(unknown, "type"));
        Assert.Equal("4", FieldValue(unknown, "size"));
        Assert.Equal("0", FieldValue(unknown, "<PayloadLength>"));

        var synthetic = engine.ParseNode(source, document, hircNode.Children[2]);
        Assert.Equal("<unparsed data>", synthetic.Title);
        Assert.Equal("3", FieldValue(synthetic, "<Length>"));
    }

    [Fact]
    public void TruncatedHircObjectAndShortSectionStayVisible()
    {
        var hirc = new List<byte>();
        hirc.AddRange(Le32(2));
        hirc.AddRange(HircObject(3, 0x11111111));
        hirc.Add(2);
        hirc.AddRange(Le32(20));
        hirc.AddRange(Le32(0x22222222));

        var file = Combine(Chunk("BKHD", BankHeader()), Chunk("HIRC", hirc.ToArray()));
        using (var source = new MemorySource(file))
        {
            var engine = new ParserEngine(ParserRegistry.CreateDefault());
            var document = engine.Parse(source, "truncated-hirc.bnk");

            Assert.Empty(NodeTreeValidator.Validate(document.Root, source.Length, requirePayloadCoverage: true));
            Assert.Contains(document.Diagnostics, static diagnostic => diagnostic.Code == DiagnosticCodes.TruncatedPayload);
            var hircNode = document.Root.Children[1];
            Assert.Equal(["Action", "Sound"], hircNode.Children.Select(static node => node.Name));
            var sound = engine.ParseNode(source, document, hircNode.Children[1]);
            Assert.Equal("Sound '0x22222222'", sound.Title);
            Assert.Equal("20", FieldValue(sound, "size"));
            Assert.Equal("16", FieldValue(sound, "<PayloadLength>"));
            Assert.Contains(sound.Diagnostics, static diagnostic => diagnostic.Code == DiagnosticCodes.TruncatedPayload);
        }

        var shortFile = Combine(Chunk("BKHD", BankHeader()), Chunk("HIRC", [0x01, 0x02]));
        using (var source = new MemorySource(shortFile))
        {
            var engine = new ParserEngine(ParserRegistry.CreateDefault());
            var document = engine.Parse(source, "short-hirc.bnk");
            Assert.Empty(NodeTreeValidator.Validate(document.Root, source.Length, requirePayloadCoverage: true));
            var hircNode = document.Root.Children[1];
            Assert.Equal("HIRC", hircNode.Name);
            Assert.Equal(NodeKind.Leaf, hircNode.Kind);
            var result = engine.ParseNode(source, document, hircNode);
            Assert.Equal("HircSection 'HIRC'", result.Title);
            Assert.Equal("2", FieldValue(result, "size"));
            Assert.Null(FieldValue(result, "dwNumObjects"));
            Assert.Contains(result.Diagnostics, static diagnostic => diagnostic.Code == DiagnosticCodes.TruncatedPayload);
        }
    }

    [Fact]
    public void LegacyAndTruncatedBankHeadersReportFieldsTruthfully()
    {
        var legacy = new List<byte>();
        legacy.AddRange(Le32(120));
        legacy.AddRange(Le32(1));
        legacy.AddRange(Le32(0));
        legacy.AddRange(Le16(16));
        legacy.AddRange(Le16(0));
        legacy.AddRange(Le32(9172));
        var legacyFile = Chunk("BKHD", legacy.ToArray());
        using (var source = new MemorySource(legacyFile))
        {
            var engine = new ParserEngine(ParserRegistry.CreateDefault());
            var document = engine.Parse(source, "legacy.bnk");
            Assert.Empty(document.Diagnostics);
            Assert.Empty(NodeTreeValidator.Validate(document.Root, source.Length, requirePayloadCoverage: true));
            var result = engine.ParseNode(source, document, document.Root.Children[0]);
            Assert.Equal("120", FieldValue(result, "dwBankGeneratorVersion"));
            Assert.Equal("16", FieldValue(result, "uAlignment"));
            Assert.Equal("0", FieldValue(result, "uAltValues"));
            Assert.Equal("9172", FieldValue(result, "dwProjectID"));
            Assert.Null(FieldValue(result, "dwBankType"));
            Assert.Null(FieldValue(result, "Hash"));
            Assert.Null(FieldValue(result, "<PaddingLength>"));
            Assert.Empty(result.Diagnostics);
        }

        var shortHeader = new List<byte>();
        shortHeader.AddRange(Le32(150));
        shortHeader.AddRange(Le32(1));
        shortHeader.AddRange(Le32(0));
        shortHeader.AddRange(Le16(16));
        shortHeader.AddRange(Le16(0));
        shortHeader.AddRange(Le32(9172));
        var shortFile = Chunk("BKHD", shortHeader.ToArray());
        using (var source = new MemorySource(shortFile))
        {
            var engine = new ParserEngine(ParserRegistry.CreateDefault());
            var document = engine.Parse(source, "short-bkhd.bnk");
            Assert.Empty(document.Diagnostics);
            Assert.Empty(NodeTreeValidator.Validate(document.Root, source.Length, requirePayloadCoverage: true));
            var result = engine.ParseNode(source, document, document.Root.Children[0]);
            Assert.Equal("150", FieldValue(result, "dwBankGeneratorVersion"));
            Assert.Equal("9172", FieldValue(result, "dwProjectID"));
            Assert.Null(FieldValue(result, "dwBankType"));
            Assert.Null(FieldValue(result, "Hash"));
            Assert.Contains(result.Diagnostics, static diagnostic => diagnostic.Code == DiagnosticCodes.TruncatedPayload);
        }

        var truncatedFile = Combine("BKHD"u8.ToArray(), Le32(40), new byte[12]);
        using (var source = new MemorySource(truncatedFile))
        {
            var engine = new ParserEngine(ParserRegistry.CreateDefault());
            var document = engine.Parse(source, "truncated-chunk.bnk");
            Assert.Contains(document.Diagnostics, static diagnostic => diagnostic.Code == DiagnosticCodes.TruncatedPayload);
            Assert.Empty(NodeTreeValidator.Validate(document.Root, source.Length, requirePayloadCoverage: true));
            var result = engine.ParseNode(source, document, document.Root.Children[0]);
            Assert.Equal("BankHeader 'BKHD'", result.Title);
            Assert.Equal("40", FieldValue(result, "size"));
            Assert.Contains(result.Diagnostics, static diagnostic => diagnostic.Code == DiagnosticCodes.TruncatedPayload);
        }
    }

    private static byte[] BankHeader(uint version = 150)
    {
        var payload = new List<byte>();
        payload.AddRange(Le32(version));
        payload.AddRange(Le32(0x12345678));
        payload.AddRange(Le32(0));
        payload.AddRange(Le16(16));
        payload.AddRange(Le16(0));
        payload.AddRange(Le32(9172));
        payload.AddRange(Le32(0));
        for (byte value = 0; value < 16; value++)
        {
            payload.Add(value);
        }

        payload.AddRange(new byte[4]);
        return payload.ToArray();
    }

    private static byte[] MediaEntry(uint id, uint offset, uint size)
    {
        var entry = new List<byte>();
        entry.AddRange(Le32(id));
        entry.AddRange(Le32(offset));
        entry.AddRange(Le32(size));
        return entry.ToArray();
    }

    private static byte[] HircObject(byte type, uint id)
    {
        var obj = new List<byte> { type };
        obj.AddRange(Le32(4));
        obj.AddRange(Le32(id));
        return obj.ToArray();
    }

    private static byte[] RiffWave(uint sampleRate)
    {
        var fmt = new List<byte>();
        fmt.AddRange(Le16(1));
        fmt.AddRange(Le16(1));
        fmt.AddRange(Le32(sampleRate));
        fmt.AddRange(Le32(sampleRate * 2));
        fmt.AddRange(Le16(2));
        fmt.AddRange(Le16(16));

        var payload = new List<byte>();
        payload.AddRange("WAVE"u8.ToArray());
        payload.AddRange(Chunk("fmt ", fmt.ToArray()));
        payload.AddRange(Chunk("data", [0x01, 0x02, 0x03, 0x04]));

        var riff = new List<byte>();
        riff.AddRange("RIFF"u8.ToArray());
        riff.AddRange(Le32((uint)payload.Count));
        riff.AddRange(payload);
        return riff.ToArray();
    }

    private static byte[] Chunk(string tag, byte[] payload)
    {
        var chunk = new List<byte>();
        chunk.AddRange(Encoding.ASCII.GetBytes(tag));
        chunk.AddRange(Le32((uint)payload.Length));
        chunk.AddRange(payload);
        return chunk.ToArray();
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
