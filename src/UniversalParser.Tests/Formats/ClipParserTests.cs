using System.Buffers.Binary;
using System.Text;
using UniversalParser.Core.Binary;
using UniversalParser.Core.Model;
using UniversalParser.Core.Parsing;
using UniversalParser.Core.Validation;

namespace UniversalParser.Tests.Formats;

/// <summary>
/// CLIP regression coverage: the container chain, the head chunk fields, external payload kinds, the
/// tile/block container, the embedded SQLite database, and the failure modes a damaged file produces.
/// Samples are built in memory; real clip files are far too large for a test fixture.
/// </summary>
public sealed class ClipParserTests
{

    [Fact]
    public void ContainerBuildsACoveredTree()
    {
        var clip = BuildClip();
        using var source = new MemorySource(clip);
        var engine = new ParserEngine(ParserRegistry.CreateDefault());
        var document = engine.Parse(source, "art.clip");

        Assert.Equal("clip", document.Parser.Id);
        Assert.Equal(ProbeConfidence.Strong, document.Probe.Confidence);
        Assert.Empty(NodeTreeValidator.Validate(document.Root, source.Length, requirePayloadCoverage: true));

        var names = document.Root.Children.Select(static child => child.Name).ToArray();
        Assert.Equal("FileHeader", names[0]);
        Assert.Equal("HeaderChunk", names[1]);
        Assert.Equal("BlockData", names[2]);
        Assert.Equal("SqliteChunk", names[3]);
        Assert.Equal("FooterChunk", names[4]);
    }

    [Fact]
    public void FileHeaderAndHeadChunkExposeTheirFields()
    {
        var clip = BuildClip();
        using var source = new MemorySource(clip);
        var engine = new ParserEngine(ParserRegistry.CreateDefault());
        var document = engine.Parse(source, "art.clip");

        var header = Assert.Single(document.Root.Children, static child => child.Name == "FileHeader");
        var headerFields = engine.ParseNode(source, document, header).Fields;
        var expectedSize = clip.Length.ToString(System.Globalization.CultureInfo.InvariantCulture);
        Assert.Contains(headerFields, field => field.Key == "FileSize" && field.Value == expectedSize);
        Assert.Contains(headerFields, static field => field.Key == "FirstChunkOffset" && field.Value == "24");
        Assert.Contains(headerFields, static field => field.Key == "<HeaderLength>" && field.Value == "24");

        var head = Assert.Single(document.Root.Children, static child => child.Name == "HeaderChunk");
        var headFields = engine.ParseNode(source, document, head).Fields;
        Assert.Contains(headFields, static field => field.Key == "FormatValue" && field.Value == "256");
        Assert.Contains(headFields, static field => field.Key == "FileIdentifierLength" && field.Value == "16");
        Assert.Contains(headFields, static field => field.Key == "FileIdentifier" && field.Value == "00112233445566778899AABBCCDDEEFF");
        Assert.Contains(headFields, static field => field.Key == "<SqliteChunkPresent>" && field.Value == "yes");
    }

    [Fact]
    public void TilesExposeTheirAttributesWithoutDecoding()
    {
        var clip = BuildClip();
        using var source = new MemorySource(clip);
        var engine = new ParserEngine(ParserRegistry.CreateDefault());
        var document = engine.Parse(source, "art.clip");

        var blockData = Assert.Single(document.Root.Children, static child => child.Name == "BlockData");
        Assert.Equal(NodeKind.Container, blockData.Kind);

        var tiles = blockData.Children.Where(static child => child.Name.StartsWith("Tile[", StringComparison.Ordinal)).ToArray();
        Assert.Equal(2, tiles.Length);

        var first = engine.ParseNode(source, document, tiles[0]).Fields;
        Assert.Contains(first, static field => field.Key == "BlockIndex" && field.Value == "0");
        Assert.Contains(first, static field => field.Key == "ChannelCount" && field.Value == "5");
        Assert.Contains(first, static field => field.Key == "BlockWidth" && field.Value == "256");
        Assert.Contains(first, static field => field.Key == "BlockHeight" && field.Value == "256");
        Assert.Contains(first, static field => field.Key == "HasData" && field.Value == "1 (present)");
        Assert.Contains(first, static field => field.Key == "ZlibHeader" && field.Value == "78 01");
        Assert.Contains(first, static field => field.Key == "<UncompressedLength>" && field.Value == "327680");

        // The sample's tile body is a 6-byte zlib stream; the outer length is inner + 4. Reading the
        // inner length at the wrong offset would make these two values disagree.
        Assert.Contains(first, static field => field.Key == "CompressedLength" && field.Value == "6");
        Assert.Contains(first, static field => field.Key == "DataLength" && field.Value == "10");
        Assert.Contains(first, static field => field.Key == "<PayloadLength>" && field.Value == "6");

        // A misread inner length also desynchronises the end-label position, so this must stay clean.
        Assert.DoesNotContain(first, static field => field.Kind == FieldKind.Warning);

        // The tile payload is never inflated; the extent is a length, not a note.
        Assert.DoesNotContain(first, static field => field.Kind == FieldKind.Note);

        var empty = engine.ParseNode(source, document, tiles[1]).Fields;
        Assert.Contains(empty, static field => field.Key == "BlockIndex" && field.Value == "1");
        Assert.Contains(empty, static field => field.Key == "HasData" && field.Value == "0 (empty)");

        var status = Assert.Single(blockData.Children, static child => child.Name == "BlockStatus");
        var statusFields = engine.ParseNode(source, document, status).Fields;
        Assert.Contains(statusFields, static field => field.Key == "ElementCount" && field.Value == "2");
        Assert.Contains(statusFields, static field => field.Key == "<Summary>" && field.Value == "all 1");

        var checksum = Assert.Single(blockData.Children, static child => child.Name == "BlockCheckSum");
        var checksumFields = engine.ParseNode(source, document, checksum).Fields;
        Assert.Contains(checksumFields, static field => field.Key == "ElementCount" && field.Value == "2");
    }

    [Fact]
    public void EmbeddedDatabaseIsOpenedAndSummarised()
    {
        var clip = BuildClip();
        using var source = new MemorySource(clip);
        var engine = new ParserEngine(ParserRegistry.CreateDefault());
        var document = engine.Parse(source, "art.clip");

        var sqlite = Assert.Single(document.Root.Children, static child => child.Name == "SqliteChunk");
        var fields = engine.ParseNode(source, document, sqlite).Fields;

        Assert.Contains(fields, static field => field.Key == "PageSize" && field.Value == "512");
        Assert.Contains(fields, static field => field.Key == "SchemaFormat" && field.Value == "4");
        Assert.Contains(fields, static field => field.Key == "TextEncoding" && field.Value == "1 (UTF-8)");
        Assert.Contains(fields, static field => field.Key == "<TableCount>" && field.Value == "3");
        Assert.Contains(fields, static field => field.Key == "<Table:Canvas>");
        Assert.Contains(fields, static field => field.Key == "<Table:Layer>");
        Assert.Contains(fields, static field => field.Key == "<LayerCount>" && field.Value == "3");

        // Canvas dimensions come from the decoded row, not from a guess.
        Assert.Contains(fields, static field => field.Key == "<CanvasWidth>" && field.Value == "3700");
        Assert.Contains(fields, static field => field.Key == "<CanvasHeight>" && field.Value == "2300");
        Assert.Contains(fields, static field => field.Key == "<CanvasResolution>" && field.Value == "350");
    }

    [Fact]
    public void SingleRowQueryUsesTheSchemaColumnOrder()
    {
        // The Canvas table is declared with a column order that shifts between CSP releases; the reader
        // must follow the schema text rather than assume fixed positions.
        var clip = BuildClip(canvasColumnsReordered: true);
        using var source = new MemorySource(clip);
        var engine = new ParserEngine(ParserRegistry.CreateDefault());
        var document = engine.Parse(source, "art.clip");

        var sqlite = Assert.Single(document.Root.Children, static child => child.Name == "SqliteChunk");
        var fields = engine.ParseNode(source, document, sqlite).Fields;
        Assert.Contains(fields, static field => field.Key == "<CanvasWidth>" && field.Value == "1200");
        Assert.Contains(fields, static field => field.Key == "<CanvasHeight>" && field.Value == "900");
    }

    [Fact]
    public void ExternalPayloadKindsAreClassified()
    {
        var clip = BuildClip(includeCompressedBlob: true, includeWave: true);
        using var source = new MemorySource(clip);
        var engine = new ParserEngine(ParserRegistry.CreateDefault());
        var document = engine.Parse(source, "art.clip");

        Assert.Empty(NodeTreeValidator.Validate(document.Root, source.Length, requirePayloadCoverage: true));

        var blobs = document.Root.Children.Where(static child => child.Name == "CompressedBlob").ToArray();
        Assert.Single(blobs);
        var blobFields = engine.ParseNode(source, document, blobs[0]).Fields;
        Assert.Contains(blobFields, static field => field.Key == "ExternalId");
        Assert.Contains(blobFields, static field => field.Key == "CompressedLength" && field.Value == "8");
        Assert.Contains(blobFields, static field => field.Key == "ZlibHeader" && field.Value == "78 01");
        Assert.Contains(blobFields, static field => field.Key == "<Compression>" && field.Value == "zlib");
        Assert.Contains(blobFields, static field => field.Key == "<PayloadKind>" && field.Value == "CompressedBlob");

        var waves = document.Root.Children.Where(static child => child.Name == "WaveAudio").ToArray();
        Assert.Single(waves);
        Assert.Contains(
            engine.ParseNode(source, document, waves[0]).Fields,
            static field => field.Key == "<PayloadKind>" && field.Value == "WaveAudio");
    }

    [Fact]
    public void RawRangeCoversEachChunksOwnHeader()
    {
        // RawData is the node's full encoded range, header included (03-style-guide §8.1). A chunk node
        // whose raw range started at the body would hide its own tag and length from the hex view.
        var clip = BuildClip();
        using var source = new MemorySource(clip);
        var engine = new ParserEngine(ParserRegistry.CreateDefault());
        var document = engine.Parse(source, "art.clip");

        foreach (var name in new[] { "HeaderChunk", "SqliteChunk", "FooterChunk", "BlockData" })
        {
            var node = Assert.Single(document.Root.Children, child => child.Name == name);
            var result = engine.ParseNode(source, document, node);

            Assert.Equal(node.Range, result.RawRange);

            var head = new byte[8];
            Assert.True(source.Read(result.RawRange.Offset, head) >= 8);
            var tag = System.Text.Encoding.ASCII.GetString(head);
            Assert.True(
                tag is "CHNKHead" or "CHNKSQLi" or "CHNKFoot" or "CHNKExta",
                $"{name} raw range starts with '{tag}' instead of its own chunk tag.");
        }
    }

    [Fact]
    public void ExternalChunkHeaderFieldsAreReported()
    {
        var clip = BuildClip();
        using var source = new MemorySource(clip);
        var engine = new ParserEngine(ParserRegistry.CreateDefault());
        var document = engine.Parse(source, "art.clip");

        var blockData = Assert.Single(document.Root.Children, static child => child.Name == "BlockData");
        var fields = engine.ParseNode(source, document, blockData).Fields;
        Assert.Contains(fields, static field => field.Key == "ExternalIdLength" && field.Value == "40");
        Assert.Contains(fields, static field => field.Key == "ExternalId" && field.Value.StartsWith("extrnlid", StringComparison.Ordinal));
        // The count covers the tile nodes only; BlockStatus and BlockCheckSum are separate leaves.
        Assert.Contains(fields, static field => field.Key == "<TileCount>" && field.Value == "2");
    }

    [Fact]
    public void DeclaredFileSizeMismatchIsReported()
    {
        var clip = BuildClip();
        BinaryPrimitives.WriteUInt64BigEndian(clip.AsSpan(8), (ulong)clip.Length + 1000);
        using var source = new MemorySource(clip);
        var engine = new ParserEngine(ParserRegistry.CreateDefault());
        var document = engine.Parse(source, "bad.clip");

        Assert.Equal("clip", document.Parser.Id);
        Assert.Contains(document.Diagnostics, static diagnostic => diagnostic.Code == DiagnosticCodes.SchemaMismatch);
        // The tree is still complete: the mismatch is a diagnostic, not a parse failure.
        Assert.Empty(NodeTreeValidator.Validate(document.Root, source.Length, requirePayloadCoverage: true));
    }

    [Fact]
    public void TruncatedChunkIsClampedToTheFileEnd()
    {
        var clip = BuildClip();
        var truncated = clip[..(clip.Length - 200)];
        using var source = new MemorySource(truncated);
        var engine = new ParserEngine(ParserRegistry.CreateDefault());
        var document = engine.Parse(source, "cut.clip");

        Assert.Equal("clip", document.Parser.Id);
        Assert.Empty(NodeTreeValidator.Validate(document.Root, truncated.Length, requirePayloadCoverage: true));
        foreach (var child in document.Root.Children)
        {
            Assert.True(child.Range.End <= truncated.Length);
        }
    }

    [Fact]
    public void CorruptTileStillKeepsTheSectionVisible()
    {
        var clip = BuildClip();
        // Damage the second tile's index so the block walk cannot continue past it.
        var tileOffset = FindFirstTileOffset(clip);
        BinaryPrimitives.WriteUInt32BigEndian(clip.AsSpan(tileOffset), 0xFFFF_FFFF);

        using var source = new MemorySource(clip);
        var engine = new ParserEngine(ParserRegistry.CreateDefault());
        var document = engine.Parse(source, "damaged.clip");

        Assert.Equal("clip", document.Parser.Id);
        Assert.Empty(NodeTreeValidator.Validate(document.Root, source.Length, requirePayloadCoverage: true));
        var external = document.Root.Children.First(static child =>
            child.StableId?.StartsWith("clip:exta:", StringComparison.Ordinal) == true);
        // The unreadable remainder is an explicit gap, not a silent hole.
        Assert.Contains(external.Children, static child => child.Kind is NodeKind.Unparsed or NodeKind.Container);
    }

    [Fact]
    public void NonClipDataFallsBackToRaw()
    {
        var bytes = new byte[512];
        bytes.AsSpan().Fill(0x5A);
        using var source = new MemorySource(bytes);
        var engine = new ParserEngine(ParserRegistry.CreateDefault());
        var document = engine.Parse(source, "other.bin");

        Assert.Equal("raw", document.Parser.Id);
    }

    [Fact]
    public void MagicWithoutHeadChunkIsAWeakMatch()
    {
        var clip = BuildClip();
        Encoding.ASCII.GetBytes("CHNKXXXX").CopyTo(clip.AsSpan(24));
        using var source = new MemorySource(clip);
        var registry = ParserRegistry.CreateDefault();
        var detection = registry.Detect(source, ParseLimits.Default);

        Assert.Equal("clip", detection.Parser.Id);
        Assert.Equal(ProbeConfidence.Weak, detection.Probe.Confidence);
    }

    // ---- sample builder --------------------------------------------------------------------

    private static byte[] BuildClip(
        bool canvasColumnsReordered = false,
        bool includeCompressedBlob = false,
        bool includeWave = false)
    {
        var tileBuilder = new List<(int Index, bool HasData)>
        {
            (0, true),
            (1, false),
        };

        var blockData = BuildBlockData(tileBuilder);
        var database = DecodeDatabase(canvasColumnsReordered);
        var blobPayload = includeCompressedBlob ? BuildCompressedBlob() : null;
        var wavePayload = includeWave ? BuildWave() : null;

        // Lay out head, external chunks, database, footer; the head needs the database offset, so the
        // chunk sizes are computed first.
        var headChunk = new List<byte>();
        var extaChunks = new List<byte[]>();
        extaChunks.Add(BuildExternal("extrnlid00000000000000000000000000000001", blockData));
        if (blobPayload is not null)
        {
            extaChunks.Add(BuildExternal("extrnlid00000000000000000000000000000002", blobPayload));
        }

        if (wavePayload is not null)
        {
            extaChunks.Add(BuildExternal("extrnlid00000000000000000000000000000003", wavePayload));
        }

        var headLength = 16 + 40;
        var extaTotal = extaChunks.Sum(chunk => chunk.Length);
        var sqliteOffset = 24 + headLength + extaTotal;

        headChunk.AddRange(BuildChunk("CHNKHead", BuildHeadBody((ulong)sqliteOffset)));

        var file = new List<byte>();
        file.AddRange(Encoding.ASCII.GetBytes("CSFCHUNK"));
        file.AddRange(new byte[16]); // file size and first chunk offset are written below
        file.AddRange(headChunk);
        foreach (var chunk in extaChunks)
        {
            file.AddRange(chunk);
        }

        file.AddRange(BuildChunk("CHNKSQLi", database));
        file.AddRange(BuildChunk("CHNKFoot", []));

        var result = file.ToArray();
        BinaryPrimitives.WriteUInt64BigEndian(result.AsSpan(8), (ulong)result.Length);
        BinaryPrimitives.WriteUInt64BigEndian(result.AsSpan(16), ClipHeaderSize);
        return result;
    }

    private const int ClipHeaderSize = 24;

    private static byte[] BuildHeadBody(ulong sqliteOffset)
    {
        var body = new byte[40];
        BinaryPrimitives.WriteUInt64BigEndian(body, 256);
        BinaryPrimitives.WriteUInt64BigEndian(body.AsSpan(8), sqliteOffset);
        BinaryPrimitives.WriteUInt64BigEndian(body.AsSpan(16), 16);
        for (var index = 0; index < 16; index++)
        {
            body[24 + index] = (byte)((index * 0x11) & 0xFF);
        }

        return body;
    }

    private static byte[] BuildChunk(string tag, byte[] body)
    {
        var chunk = new byte[16 + body.Length];
        Encoding.ASCII.GetBytes(tag).CopyTo(chunk, 0);
        BinaryPrimitives.WriteUInt64BigEndian(chunk.AsSpan(8), (ulong)body.Length);
        body.CopyTo(chunk, 16);
        return chunk;
    }

    private static byte[] BuildExternal(string id, byte[] payload)
    {
        var idBytes = Encoding.ASCII.GetBytes(id);
        var body = new byte[8 + idBytes.Length + 8 + payload.Length];
        BinaryPrimitives.WriteUInt64BigEndian(body, (ulong)idBytes.Length);
        idBytes.CopyTo(body, 8);
        BinaryPrimitives.WriteUInt64BigEndian(body.AsSpan(8 + idBytes.Length), (ulong)payload.Length);
        payload.CopyTo(body, 16 + idBytes.Length);
        return BuildChunk("CHNKExta", body);
    }

    private static byte[] BuildCompressedBlob()
    {
        // A little-endian length, then a zlib stream header. The stream is never inflated.
        var payload = new byte[4 + 8];
        BinaryPrimitives.WriteUInt32LittleEndian(payload, 8);
        payload[4] = 0x78;
        payload[5] = 0x01;
        return payload;
    }

    private static byte[] BuildWave() =>
        [.. "RIFF"u8, .. new byte[4], .. "WAVE"u8, .. new byte[16]];

    /// <summary>One block container: begin/end pairs, then BlockStatus and BlockCheckSum.</summary>
    private static byte[] BuildBlockData(List<(int Index, bool HasData)> tiles)
    {
        var output = new List<byte>();
        foreach (var (index, hasData) in tiles)
        {
            var begin = new List<byte>();
            AppendLabel(begin, "BlockDataBeginChunk", withTotalLength: true, totalLength: 0);
            AppendUInt32(begin, (uint)index);
            AppendUInt16(begin, 5);                 // channel count
            AppendUInt16(begin, 0);                 // reserved
            AppendUInt32(begin, 256);               // width
            AppendUInt32(begin, 256);               // height
            AppendUInt32(begin, hasData ? 1u : 0u);
            if (hasData)
            {
                var compressed = new byte[] { 0x78, 0x01, 0x00, 0x00, 0x00, 0x01 };
                AppendUInt32(begin, (uint)(compressed.Length + 4));
                AppendUInt32LittleEndian(begin, (uint)compressed.Length);
                begin.AddRange(compressed);
            }

            AppendLabel(begin, "BlockDataEndChunk", withTotalLength: false, totalLength: 0);

            // Back-fill the total length in the buffer itself; writing into ToArray() would patch a copy.
            var block = begin.ToArray();
            BinaryPrimitives.WriteUInt32BigEndian(block.AsSpan(0), (uint)block.Length);
            output.AddRange(block);
        }

        AppendLabel(output, "BlockStatus", withTotalLength: false, totalLength: 0);
        AppendUInt32(output, 12);
        AppendUInt32(output, (uint)tiles.Count);
        AppendUInt32(output, 4);
        foreach (var _ in tiles)
        {
            AppendUInt32(output, 1);
        }

        AppendLabel(output, "BlockCheckSum", withTotalLength: false, totalLength: 0);
        AppendUInt32(output, 12);
        AppendUInt32(output, (uint)tiles.Count);
        AppendUInt32(output, 4);
        foreach (var tile in tiles)
        {
            AppendUInt32(output, (uint)(0x1000 + tile.Index));
        }

        return output.ToArray();
    }

    private static void AppendLabel(List<byte> destination, string label, bool withTotalLength, uint totalLength)
    {
        if (withTotalLength)
        {
            AppendUInt32(destination, totalLength);
        }

        AppendUInt32(destination, (uint)label.Length);
        destination.AddRange(Encoding.BigEndianUnicode.GetBytes(label));
    }

    private static void AppendUInt32(List<byte> destination, uint value)
    {
        Span<byte> buffer = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(buffer, value);
        destination.AddRange(buffer.ToArray());
    }

    private static void AppendUInt32LittleEndian(List<byte> destination, uint value)
    {
        Span<byte> buffer = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(buffer, value);
        destination.AddRange(buffer.ToArray());
    }

    private static void AppendUInt16(List<byte> destination, ushort value)
    {
        Span<byte> buffer = stackalloc byte[2];
        BinaryPrimitives.WriteUInt16BigEndian(buffer, value);
        destination.AddRange(buffer.ToArray());
    }

    // SQLite databases generated by the real engine (page size 512) and embedded as base64; a
    // hand-written page layout is too easy to get subtly wrong.
    private const string NormalDatabase =
        "U1FMaXRlIGZvcm1hdCAzAAIAAQEAQCAgAAAAAwAAAAQAAAAAAAAAAAAAAAQAAAAEAAAAAAAAAAAAAAABAAAAAAAAAAAAAAAAAAAA" +
        "AAAAAAAAAAAAAAAAAAAAAAAAAAADAC5q0A0AAAADAMMAAXkBGgDDAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAVQMHFxcXAYEJdGFibGVMYXllckxheWVyBENSRUFU" +
        "RSBUQUJMRSBMYXllcihfUFdfSUQgSU5URUdFUiBQUklNQVJZIEtFWSwgTGF5ZXJOYW1lIFRFWFQpXQIHFxsbAYERdGFibGVQcm9q" +
        "ZWN0UHJvamVjdANDUkVBVEUgVEFCTEUgUHJvamVjdChfUFdfSUQgSU5URUdFUiBQUklNQVJZIEtFWSwgUHJvamVjdE5hbWUgVEVY" +
        "VCmBBAEHFxkZAYFjdGFibGVDYW52YXNDYW52YXMCQ1JFQVRFIFRBQkxFIENhbnZhcyhfUFdfSUQgSU5URUdFUiBQUklNQVJZIEtF" +
        "WSwgQ2FudmFzV2lkdGggUkVBTCwgQ2FudmFzSGVpZ2h0IFJFQUwsIENhbnZhc1Jlc29sdXRpb24gUkVBTCkNAAAAAQHzAAHzAAAA" +
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAACwEFAAICAg50CPwBXg0AAAABAfgAAfgAAAAAAAAAAAAAAAAAAAAA" +
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAYBAwATYXJ0DQAAAAMB3AAB9AHoAdwAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAKAwMAG0xheWVyIDMK" +
        "AgMAG0xheWVyIDIKAQMAG0xheWVyIDE=";

    private const string ReorderedDatabase =
        "U1FMaXRlIGZvcm1hdCAzAAIAAQEAQCAgAAAAAwAAAAQAAAAAAAAAAAAAAAQAAAAEAAAAAAAAAAAAAAABAAAAAAAAAAAAAAAAAAAA" +
        "AAAAAAAAAAAAAAAAAAAAAAAAAAADAC5q0A0AAAADAMMAAXkBGgDDAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAVQMHFxcXAYEJdGFibGVMYXllckxheWVyBENSRUFU" +
        "RSBUQUJMRSBMYXllcihfUFdfSUQgSU5URUdFUiBQUklNQVJZIEtFWSwgTGF5ZXJOYW1lIFRFWFQpXQIHFxsbAYERdGFibGVQcm9q" +
        "ZWN0UHJvamVjdANDUkVBVEUgVEFCTEUgUHJvamVjdChfUFdfSUQgSU5URUdFUiBQUklNQVJZIEtFWSwgUHJvamVjdE5hbWUgVEVY" +
        "VCmBBAEHFxkZAYFjdGFibGVDYW52YXNDYW52YXMCQ1JFQVRFIFRBQkxFIENhbnZhcyhfUFdfSUQgSU5URUdFUiBQUklNQVJZIEtF" +
        "WSwgQ2FudmFzSGVpZ2h0IFJFQUwsIENhbnZhc1dpZHRoIFJFQUwsIENhbnZhc1Jlc29sdXRpb24gUkVBTCkNAAAAAQH0AAH0AAAA" +
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAoBBQACAgEDhASwSA0AAAABAfgAAfgAAAAAAAAAAAAAAAAAAAAA" +
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAYBAwATYXJ0DQAAAAMB3AAB9AHoAdwAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAKAwMAG0xheWVyIDMK" +
        "AgMAG0xheWVyIDIKAQMAG0xheWVyIDE=";

    /// <summary>Decodes one of the embedded databases.</summary>
    private static byte[] DecodeDatabase(bool reordered) =>
        Convert.FromBase64String(reordered ? ReorderedDatabase : NormalDatabase);

    /// <summary>Finds the first tile's total-length field so a test can damage it.</summary>
    private static int FindFirstTileOffset(byte[] clip)
    {
        var marker = Encoding.BigEndianUnicode.GetBytes("BlockDataBeginChunk");
        for (var index = 0; index + marker.Length + 8 <= clip.Length; index++)
        {
            if (clip.AsSpan(index, marker.Length).SequenceEqual(marker))
            {
                return index - 8;
            }
        }

        throw new InvalidOperationException("The sample has no block label.");
    }
}
