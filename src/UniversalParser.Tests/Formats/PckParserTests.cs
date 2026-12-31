using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using UniversalParser.Core.Binary;
using UniversalParser.Core.Model;
using UniversalParser.Core.Parsing;
using UniversalParser.Core.Validation;

namespace UniversalParser.Tests.Formats;

/// <summary>
/// Wwise File Package (PCK) coverage: AKPK header/tables, nested BNK bank entries, nested RIFF
/// stream/external entries, explicit data gaps and malformed table entries. Samples are built in
/// memory.
/// </summary>
public sealed class PckParserTests
{
    [Fact]
    public void PckHeaderTablesAndNestedBnkRiffParse()
    {
        var bankData = BuildBnk(BuildRiffWave(sampleRate: 8000));
        var streamData = BuildRiffWave(sampleRate: 16000);
        var externalData = BuildRiffWave(sampleRate: 32000);
        var languages = BuildLanguages((0, "sfx", true), (1, "english", false));
        var entries = new[]
        {
            new TestEntry(TestKind.Bank, 0x11223344, bankData, LanguageId: 0),
            new TestEntry(TestKind.Stream, 0x55667788, streamData, LanguageId: 1),
            new TestEntry(TestKind.External, 0x0102030405060708, externalData, LanguageId: 1),
        };
        var file = BuildPck(entries, languages: languages);
        using var source = new MemorySource(file);
        var engine = new ParserEngine(ParserRegistry.CreateDefault());
        var document = engine.Parse(source, "sample.pck");

        Assert.Equal("pck", document.Parser.Id);
        Assert.Equal("Wwise File Package (PCK)", document.Root.Name);
        Assert.Empty(document.Diagnostics);
        Assert.Empty(NodeTreeValidator.Validate(document.Root, source.Length, requirePayloadCoverage: true));
        Assert.Equal(["Header", "Data"], document.Root.Children.Select(static node => node.Name));

        var headerNode = document.Root.Children[0];
        Assert.Equal(
            ["PackageHeader", "Languages", "BankIndex", "StreamIndex", "ExternalIndex"],
            headerNode.Children.Select(static node => node.Name));
        var headerResult = engine.ParseNode(source, document, headerNode.Children[0]);
        Assert.Equal("PackageHeader 'AKPK'", headerResult.Title);
        Assert.Equal("1", FieldValue(headerResult, "version"));
        Assert.Equal(languages.Length.ToString(CultureInfo.InvariantCulture), FieldValue(headerResult, "languagesSize"));
        var dataStart = 8 + BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(4, 4));
        Assert.Equal(dataStart.ToString(CultureInfo.InvariantCulture), FieldValue(headerResult, "<DataOffset>"));
        Assert.Empty(headerResult.Diagnostics);

        var languagesResult = engine.ParseNode(source, document, headerNode.Children[1]);
        Assert.Equal("Languages", languagesResult.Title);
        Assert.Equal("2", FieldValue(languagesResult, "count"));
        Assert.Equal("0", FieldValue(languagesResult, "Language[0].languageId"));
        Assert.Equal("sfx\\0", FieldValue(languagesResult, "Language[0].name"));
        Assert.Equal("1", FieldValue(languagesResult, "Language[1].languageId"));
        Assert.Equal("english\\0", FieldValue(languagesResult, "Language[1].name"));

        var bankIndex = headerNode.Children[2];
        var bankEntry = Assert.Single(bankIndex.Children);
        Assert.Equal("BankIndexEntry[0]", bankEntry.Name);
        var bankEntryResult = engine.ParseNode(source, document, bankEntry);
        Assert.Equal("BankIndexEntry '0x11223344'", bankEntryResult.Title);
        Assert.Equal("1", FieldValue(bankEntryResult, "blockSize"));
        Assert.Equal(bankData.Length.ToString(CultureInfo.InvariantCulture), FieldValue(bankEntryResult, "size"));
        Assert.Equal("0", FieldValue(bankEntryResult, "languageId"));
        Assert.Null(FieldValue(bankEntryResult, "<Entry>"));

        var streamIndex = headerNode.Children[3];
        var streamEntry = Assert.Single(streamIndex.Children);
        Assert.Equal("StreamIndexEntry[0]", streamEntry.Name);
        var streamEntryResult = engine.ParseNode(source, document, streamEntry);
        Assert.Equal("StreamIndexEntry '0x55667788'", streamEntryResult.Title);
        Assert.Equal(0x55667788u.ToString(CultureInfo.InvariantCulture), FieldValue(streamEntryResult, "<Entry>"));

        var externalIndex = headerNode.Children[4];
        var externalEntry = Assert.Single(externalIndex.Children);
        Assert.Equal("ExternalIndexEntry[0]", externalEntry.Name);
        var externalEntryResult = engine.ParseNode(source, document, externalEntry);
        Assert.Equal("ExternalIndexEntry '0x0102030405060708'", externalEntryResult.Title);
        Assert.Equal(0x0102030405060708ul.ToString(CultureInfo.InvariantCulture), FieldValue(externalEntryResult, "<Entry>"));

        var dataNode = document.Root.Children[1];
        Assert.Equal(["Bank[0]", "Stream[0]", "External[0]"], dataNode.Children.Select(static node => node.Name));
        var dataResult = engine.ParseNode(source, document, dataNode);
        Assert.Equal("3", FieldValue(dataResult, "<EntryCount>"));

        var bankNode = dataNode.Children[0];
        var bankResult = engine.ParseNode(source, document, bankNode);
        Assert.Equal("Bank '0x11223344'", bankResult.Title);
        Assert.Equal("0", FieldValue(bankResult, "languageId"));
        Assert.Contains("<FileOffset>", bankResult.Fields.Select(static field => field.Key));
        Assert.Equal(["BKHD", "DIDX", "DATA", "HIRC"], bankNode.Children.Select(static node => node.Name));
        var dataChunk = bankNode.Children[2];
        var media = Assert.Single(dataChunk.Children);
        Assert.Equal("Media[0]", media.Name);
        var riff = Assert.Single(media.Children);
        Assert.Equal("RIFF:WAVE", riff.Name);
        var format = engine.ParseNode(source, document, riff.Children[0]);
        Assert.Equal("Format 'fmt '", format.Title);
        Assert.Equal("8000", FieldValue(format, "nSamplesPerSec"));

        var streamNode = dataNode.Children[1];
        var streamResult = engine.ParseNode(source, document, streamNode);
        Assert.Equal("Stream '0x55667788'", streamResult.Title);
        Assert.Equal("1", FieldValue(streamResult, "languageId"));
        var streamRiff = Assert.Single(streamNode.Children);
        Assert.Equal("RIFF:WAVE", streamRiff.Name);
        var streamFormat = engine.ParseNode(source, document, streamRiff.Children[0]);
        Assert.Equal("16000", FieldValue(streamFormat, "nSamplesPerSec"));

        var externalNode = dataNode.Children[2];
        var externalResult = engine.ParseNode(source, document, externalNode);
        Assert.Equal("External '0x0102030405060708'", externalResult.Title);
        var externalRiff = Assert.Single(externalNode.Children);
        Assert.Equal("RIFF:WAVE", externalRiff.Name);
        var externalFormat = engine.ParseNode(source, document, externalRiff.Children[0]);
        Assert.Equal("32000", FieldValue(externalFormat, "nSamplesPerSec"));

        var rootResult = engine.ParseNode(source, document, document.Root);
        Assert.Equal("1", FieldValue(rootResult, "<BankCount>"));
        Assert.Equal("1", FieldValue(rootResult, "<StreamCount>"));
        Assert.Equal("1", FieldValue(rootResult, "<ExternalCount>"));
    }

    [Fact]
    public void PckProbeAcceptsAkpkAndOldHeaderVariant()
    {
        var bankData = BuildBnk(BuildRiffWave(sampleRate: 8000));
        var entries = new[] { new TestEntry(TestKind.Bank, 0x11223344, bankData) };
        var modern = BuildPck(entries);
        var registry = ParserRegistry.CreateDefault();
        using (var source = new MemorySource(modern))
        {
            var detection = registry.Detect(source, ParseLimits.Default);
            Assert.Equal("pck", detection.Parser.Id);
            Assert.Equal(ProbeConfidence.Strong, detection.Probe.Confidence);
        }

        var old = BuildPck(entries, hasExternals: false);
        using (var source = new MemorySource(old))
        {
            var detection = registry.Detect(source, ParseLimits.Default);
            Assert.Equal("pck", detection.Parser.Id);
            Assert.Equal(ProbeConfidence.Strong, detection.Probe.Confidence);
            var engine = new ParserEngine(registry);
            var document = engine.Parse(source, "old.pck");
            Assert.Empty(document.Diagnostics);
            Assert.Empty(NodeTreeValidator.Validate(document.Root, source.Length, requirePayloadCoverage: true));
            Assert.Equal(
                ["PackageHeader", "Languages", "BankIndex", "StreamIndex"],
                document.Root.Children[0].Children.Select(static node => node.Name));
            var headerResult = engine.ParseNode(source, document, document.Root.Children[0].Children[0]);
            Assert.Null(FieldValue(headerResult, "externalsSize"));
        }

        using (var source = new MemorySource(Encoding.ASCII.GetBytes("RIFF\x04\x00\x00\x00WAVE")))
        {
            var detection = registry.Detect(source, ParseLimits.Default);
            Assert.NotEqual("pck", detection.Parser.Id);
        }

        using (var source = new MemorySource(Combine("AKPK"u8.ToArray(), Le32(20), new byte[4])))
        {
            var detection = registry.Detect(source, ParseLimits.Default);
            Assert.Equal("pck", detection.Parser.Id);
            Assert.Equal(ProbeConfidence.Weak, detection.Probe.Confidence);
        }

        var inconsistent = (byte[])modern.Clone();
        PatchUInt32(inconsistent, 4, BinaryPrimitives.ReadUInt32LittleEndian(inconsistent.AsSpan(4, 4)) + 4);
        using (var source = new MemorySource(inconsistent))
        {
            var detection = registry.Detect(source, ParseLimits.Default);
            Assert.Equal("pck", detection.Parser.Id);
            Assert.Equal(ProbeConfidence.Weak, detection.Probe.Confidence);
        }

        var version2 = BuildPck(entries, version: 2);
        using (var source = new MemorySource(version2))
        {
            var detection = registry.Detect(source, ParseLimits.Default);
            Assert.Equal("pck", detection.Parser.Id);
            Assert.Equal(ProbeConfidence.Weak, detection.Probe.Confidence);
        }
    }

    [Fact]
    public void PckGapsAndTrailingDataStayExplicit()
    {
        var entries = new[]
        {
            new TestEntry(TestKind.Bank, 1, BuildBnk(BuildRiffWave(sampleRate: 8000)), GapBefore: new byte[4]),
            new TestEntry(TestKind.Stream, 2, BuildRiffWave(sampleRate: 16000), GapBefore: [1, 2, 3]),
        };
        var file = BuildPck(entries, trailingData: new byte[5]);
        using var source = new MemorySource(file);
        var engine = new ParserEngine(ParserRegistry.CreateDefault());
        var document = engine.Parse(source, "gaps.pck");

        Assert.Equal("pck", document.Parser.Id);
        Assert.Empty(document.Diagnostics);
        Assert.Empty(NodeTreeValidator.Validate(document.Root, source.Length, requirePayloadCoverage: true));
        var dataNode = document.Root.Children[1];
        Assert.Equal(
            ["<padding>", "Bank[0]", "<unparsed data>", "Stream[0]", "<padding>"],
            dataNode.Children.Select(static node => node.Name));
        Assert.Equal(NodeKind.Padding, dataNode.Children[0].Kind);
        Assert.Equal(4, dataNode.Children[0].Range.Length);
        Assert.Equal(NodeKind.Unparsed, dataNode.Children[2].Kind);
        Assert.Equal(3, dataNode.Children[2].Range.Length);
        Assert.Equal(NodeKind.Padding, dataNode.Children[4].Kind);
        Assert.Equal(5, dataNode.Children[4].Range.Length);
        Assert.Equal("2", FieldValue(engine.ParseNode(source, document, dataNode), "<EntryCount>"));
    }

    [Fact]
    public void PckMalformedEntriesAndSignaturesStayExplicit()
    {
        var entries = new[]
        {
            new TestEntry(TestKind.Bank, 0x11111111, [1, 2, 3, 4]),
            new TestEntry(TestKind.Stream, 0x22222222, [5, 6, 7, 8]),
        };
        var file = BuildPck(entries);
        using (var source = new MemorySource(file))
        {
            var engine = new ParserEngine(ParserRegistry.CreateDefault());
            var document = engine.Parse(source, "signatures.pck");
            Assert.Empty(NodeTreeValidator.Validate(document.Root, source.Length, requirePayloadCoverage: true));
            Assert.Equal(2, document.Diagnostics.Count(static diagnostic => diagnostic.Code == DiagnosticCodes.InvalidSignature));
            var dataNode = document.Root.Children[1];
            Assert.Equal(["Bank[0]", "Stream[0]"], dataNode.Children.Select(static node => node.Name));
            Assert.Equal("<unparsed data>", Assert.Single(dataNode.Children[0].Children).Name);
            Assert.Equal("<unparsed data>", Assert.Single(dataNode.Children[1].Children).Name);
            var bankResult = engine.ParseNode(source, document, dataNode.Children[0]);
            Assert.Equal("Bank '0x11111111'", bankResult.Title);
        }

        var languages = BuildLanguages((0, "sfx", true));
        var bankData = BuildBnk(BuildRiffWave(sampleRate: 8000));
        var single = BuildPck([new TestEntry(TestKind.Bank, 0x33333333, bankData)], languages: languages);
        var bankTableOffset = 28 + languages.Length;
        var bankEntryOffset = bankTableOffset + 4;
        var outOfRange = (byte[])single.Clone();
        PatchUInt32(outOfRange, bankEntryOffset + 12, uint.MaxValue);
        using (var source = new MemorySource(outOfRange))
        {
            var engine = new ParserEngine(ParserRegistry.CreateDefault());
            var document = engine.Parse(source, "out-of-range.pck");
            Assert.Empty(NodeTreeValidator.Validate(document.Root, source.Length, requirePayloadCoverage: true));
            Assert.Contains(document.Diagnostics, static diagnostic => diagnostic.Code == DiagnosticCodes.InvalidLength);
            var dataNode = document.Root.Children[1];
            Assert.Equal("<unparsed data>", Assert.Single(dataNode.Children).Name);
            var entry = engine.ParseNode(source, document, document.Root.Children[0].Children[2].Children[0]);
            Assert.Equal("BankIndexEntry '0x33333333'", entry.Title);
        }

        var truncatedSize = (byte[])single.Clone();
        PatchUInt32(truncatedSize, bankEntryOffset + 8, (uint)bankData.Length + 50);
        using (var source = new MemorySource(truncatedSize))
        {
            var engine = new ParserEngine(ParserRegistry.CreateDefault());
            var document = engine.Parse(source, "truncated-size.pck");
            Assert.Empty(NodeTreeValidator.Validate(document.Root, source.Length, requirePayloadCoverage: true));
            Assert.Contains(document.Diagnostics, static diagnostic => diagnostic.Code == DiagnosticCodes.TruncatedPayload);
            var bankNode = Assert.Single(document.Root.Children[1].Children, static node => node.Name == "Bank[0]");
            var bankResult = engine.ParseNode(source, document, bankNode);
            Assert.Equal("Bank '0x33333333'", bankResult.Title);
            Assert.Contains(bankResult.Diagnostics, static diagnostic => diagnostic.Code == DiagnosticCodes.TruncatedPayload);
        }
    }

    [Fact]
    public void PckOverlappingEntriesAreSkippedWithDiagnostics()
    {
        var entries = new[]
        {
            new TestEntry(TestKind.Bank, 1, BuildBnk(BuildRiffWave(sampleRate: 8000))),
            new TestEntry(TestKind.Stream, 2, BuildRiffWave(sampleRate: 16000)),
        };
        var file = BuildPck(entries);
        var languages = BuildLanguages((0, "sfx", true));
        var bankTableOffset = 28 + languages.Length;
        var bankEntryOffset = bankTableOffset + 4;
        var streamTableOffset = bankTableOffset + 4 + 20;
        var streamEntryOffset = streamTableOffset + 4;
        var overlapping = (byte[])file.Clone();
        var bankStartBlock = BinaryPrimitives.ReadUInt32LittleEndian(overlapping.AsSpan(bankEntryOffset + 12, 4));
        PatchUInt32(overlapping, streamEntryOffset + 12, bankStartBlock);
        using var source = new MemorySource(overlapping);
        var engine = new ParserEngine(ParserRegistry.CreateDefault());
        var document = engine.Parse(source, "overlap.pck");

        Assert.Empty(NodeTreeValidator.Validate(document.Root, source.Length, requirePayloadCoverage: true));
        Assert.Contains(document.Diagnostics, static diagnostic => diagnostic.Code == DiagnosticCodes.InvalidLength);
        var dataNode = document.Root.Children[1];
        Assert.Contains(dataNode.Children, static node => node.Name == "Bank[0]");
        Assert.DoesNotContain(dataNode.Children, static node => node.Name == "Stream[0]");
    }

    private enum TestKind
    {
        Bank,
        Stream,
        External,
    }

    private sealed record TestEntry(
        TestKind Kind,
        ulong Id,
        byte[] Data,
        uint LanguageId = 0,
        byte[]? GapBefore = null);

    private static byte[] BuildPck(
        TestEntry[] entries,
        bool hasExternals = true,
        byte[]? languages = null,
        byte[]? trailingData = null,
        uint version = 1)
    {
        languages ??= BuildLanguages((0, "sfx", true));
        var banks = entries.Where(static entry => entry.Kind == TestKind.Bank).ToArray();
        var streams = entries.Where(static entry => entry.Kind == TestKind.Stream).ToArray();
        var externals = entries.Where(static entry => entry.Kind == TestKind.External).ToArray();
        var bankTableSize = 4 + (20 * banks.Length);
        var streamTableSize = 4 + (20 * streams.Length);
        var externalTableSize = hasExternals ? 4 + (24 * externals.Length) : 0;
        var headerSize = (hasExternals ? 20 : 16) + languages.Length + bankTableSize + streamTableSize + externalTableSize;
        long dataStart = 8L + headerSize;

        var offsets = new Dictionary<TestEntry, long>();
        var data = new List<byte>();
        var cursor = dataStart;
        foreach (var entry in entries)
        {
            if (entry.GapBefore is { Length: > 0 } gap)
            {
                data.AddRange(gap);
                cursor += gap.Length;
            }

            offsets[entry] = cursor;
            data.AddRange(entry.Data);
            cursor += entry.Data.Length;
        }

        if (trailingData is { Length: > 0 })
        {
            data.AddRange(trailingData);
        }

        var bankTable = BuildIndexTable(banks, offsets, wideIds: false);
        var streamTable = BuildIndexTable(streams, offsets, wideIds: false);
        var externalTable = hasExternals ? BuildIndexTable(externals, offsets, wideIds: true) : [];

        var header = new List<byte>();
        header.AddRange("AKPK"u8.ToArray());
        header.AddRange(Le32((uint)headerSize));
        header.AddRange(Le32(version));
        header.AddRange(Le32((uint)languages.Length));
        header.AddRange(Le32((uint)bankTable.Length));
        header.AddRange(Le32((uint)streamTable.Length));
        if (hasExternals)
        {
            header.AddRange(Le32((uint)externalTable.Length));
        }

        header.AddRange(languages);
        header.AddRange(bankTable);
        header.AddRange(streamTable);
        if (hasExternals)
        {
            header.AddRange(externalTable);
        }

        Assert.Equal(dataStart, header.Count);
        header.AddRange(data);
        return header.ToArray();
    }

    private static byte[] BuildIndexTable(
        TestEntry[] entries,
        Dictionary<TestEntry, long> offsets,
        bool wideIds)
    {
        var table = new List<byte>();
        table.AddRange(Le32((uint)entries.Length));
        foreach (var entry in entries)
        {
            if (wideIds)
            {
                table.AddRange(Le64(entry.Id));
            }
            else
            {
                table.AddRange(Le32((uint)entry.Id));
            }

            table.AddRange(Le32(1));
            table.AddRange(Le32((uint)entry.Data.Length));
            table.AddRange(Le32((uint)offsets[entry]));
            table.AddRange(Le32(entry.LanguageId));
        }

        return table.ToArray();
    }

    private static byte[] BuildLanguages(params (uint Id, string Name, bool Wide)[] languages)
    {
        var entryCount = languages.Length;
        var entries = new List<byte>();
        entries.AddRange(Le32((uint)entryCount));
        var names = new List<byte>();
        var nameOffset = 4 + (8 * entryCount);
        foreach (var language in languages)
        {
            entries.AddRange(Le32((uint)nameOffset));
            entries.AddRange(Le32(language.Id));
            var encoded = language.Wide
                ? Encoding.Unicode.GetBytes(language.Name + "\0")
                : Encoding.UTF8.GetBytes(language.Name + "\0");
            names.AddRange(encoded);
            nameOffset += encoded.Length;
        }

        entries.AddRange(names);
        return entries.ToArray();
    }

    private static byte[] BuildBnk(byte[] media)
    {
        var header = new List<byte>();
        header.AddRange(Le32(150));
        header.AddRange(Le32(1));
        header.AddRange(Le32(0));
        header.AddRange(Le16(16));
        header.AddRange(Le16(0));
        header.AddRange(Le32(9172));
        header.AddRange(Le32(0));
        header.AddRange(new byte[16]);
        var didx = new List<byte>();
        didx.AddRange(Le32(0x0BADF00D));
        didx.AddRange(Le32(0));
        didx.AddRange(Le32((uint)media.Length));
        var hirc = new List<byte>();
        hirc.AddRange(Le32(1));
        hirc.Add(2);
        hirc.AddRange(Le32(4));
        hirc.AddRange(Le32(0x01020304));
        return Combine(
            Chunk("BKHD", header.ToArray()),
            Chunk("DIDX", didx.ToArray()),
            Chunk("DATA", media),
            Chunk("HIRC", hirc.ToArray()));
    }

    private static byte[] BuildRiffWave(uint sampleRate)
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
        payload.AddRange(Chunk("data", [1, 2, 3, 4]));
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

    private static byte[] Le64(ulong value)
    {
        var bytes = new byte[8];
        BinaryPrimitives.WriteUInt64LittleEndian(bytes, value);
        return bytes;
    }

    private static void PatchUInt32(byte[] file, int offset, uint value) =>
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(offset, 4), value);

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
