using System.Buffers.Binary;
using System.Text;
using UniversalParser.Core.Binary;
using UniversalParser.Core.Formats.Cri;
using UniversalParser.Core.Model;
using UniversalParser.Core.Parsing;
using UniversalParser.Core.Validation;

namespace UniversalParser.Tests.Formats;

/// <summary>
/// CRI USM (Sofdec2) regression coverage: chunk framing, the CRID header table, stream header
/// tables, seek tables and the padded comment chunks. Samples are built in memory, so the test
/// never depends on <c>fixtures/USM</c>.
/// </summary>
public sealed class CriUsmParserTests
{
    [Fact]
    public void CridHeaderAndStreamChunksBuildAContainerTree()
    {
        var usm = BuildUsm();
        using var source = new MemorySource(usm);
        var engine = new ParserEngine(ParserRegistry.CreateDefault());
        var document = engine.Parse(source, "sample.usm");

        Assert.Equal("usm", document.Parser.Id);
        Assert.Equal(ProbeConfidence.Strong, document.Probe.Confidence);
        Assert.Empty(NodeTreeValidator.Validate(document.Root, source.Length, requirePayloadCoverage: true));

        var crid = Assert.Single(document.Root.Children, static child => child.Name == "CridHeader");
        Assert.Equal(NodeKind.Container, crid.Kind);
        var dirTable = Assert.Single(crid.Children, static child => child.Name == "CriTable");
        var dirFields = engine.ParseNode(source, document, dirTable).Fields;
        Assert.Contains(dirFields, static field => field.Key == "Name" && field.Value == "CRIUSF_DIR_STREAM");
        Assert.Contains(dirFields, static field => field.Key == "<RowCount>" && field.Value == "2");
        Assert.Contains(dirFields, static field => field.Key == "Row[0].stmid" && field.Value == "1079199318 (@SFV)");
        Assert.Contains(dirFields, static field => field.Key == "Row[1].stmid" && field.Value == "1079199297 (@SFA)");
        Assert.Contains(dirFields, static field => field.Key == "Row[1].filename" && field.Value == "audio.hca");

        var video = document.Root.Children.First(static child => child.Name == "VideoChunk" && child.Kind == NodeKind.Container);
        var videoFields = engine.ParseNode(source, document, video).Fields;
        Assert.Contains(videoFields, static field => field.Key == "Length");
        Assert.Contains(videoFields, static field => field.Key == "HeaderSize" && field.Value == "24");
        Assert.Contains(videoFields, static field => field.Key == "ChunkType" && field.Value == "1 (Header)");
        Assert.Contains(videoFields, static field => field.Key == "FrameRate" && field.Value == "30000");
        Assert.DoesNotContain(videoFields, static field => field.Kind == FieldKind.Note);

        var videoTable = Assert.Single(video.Children, static child => child.Name == "CriTable");
        var videoTableFields = engine.ParseNode(source, document, videoTable).Fields;
        Assert.Contains(videoTableFields, static field => field.Key == "Name" && field.Value == "VIDEO_HDRINFO");
        Assert.Contains(videoTableFields, static field => field.Key == "Row[0].mpeg_codec" && field.Value == "9 (VP9)");
        Assert.Contains(videoTableFields, static field => field.Key == "Row[0].width" && field.Value == "1280");

        var audioTable = document.Root.Children
            .Where(static child => child.Name == "AudioChunk")
            .SelectMany(static child => child.Children)
            .First(static child => child.Name == "CriTable");
        var audioTableFields = engine.ParseNode(source, document, audioTable).Fields;
        Assert.Contains(audioTableFields, static field => field.Key == "Name" && field.Value == "AUDIO_HDRINFO");
        Assert.Contains(audioTableFields, static field => field.Key == "Row[0].audio_codec" && field.Value == "4 (HCA)");
    }

    [Fact]
    public void DataChunksAreLeavesWithoutTables()
    {
        var usm = BuildUsm();
        using var source = new MemorySource(usm);
        var engine = new ParserEngine(ParserRegistry.CreateDefault());
        var document = engine.Parse(source, "sample.usm");

        var dataChunks = document.Root.Children
            .Where(static child => child.Name is "VideoChunk" or "AudioChunk")
            .Where(static child => child.Range.Length > 0x100)
            .ToArray();
        Assert.NotEmpty(dataChunks);
        Assert.All(dataChunks, static chunk => Assert.Equal(NodeKind.Leaf, chunk.Kind));

        var fields = engine.ParseNode(source, document, dataChunks[0]).Fields;
        Assert.Contains(fields, static field => field.Key == "ChunkType" && field.Value == "0 (Data)");
        Assert.Contains(fields, static field => field.Key == "<PayloadLength>");
    }

    [Fact]
    public void SeekTableRowsCarryFrameOffsets()
    {
        var usm = BuildUsm();
        using var source = new MemorySource(usm);
        var engine = new ParserEngine(ParserRegistry.CreateDefault());
        var document = engine.Parse(source, "sample.usm");

        var seekTable = document.Root.Children
            .SelectMany(static child => child.Children)
            .Single(child => child.Name == "CriTable" && ChildTableNameIs(engine, source, document, child, "VIDEO_SEEKINFO"));

        var fields = engine.ParseNode(source, document, seekTable).Fields;
        Assert.Contains(fields, static field => field.Key == "Name" && field.Value == "VIDEO_SEEKINFO");
        Assert.Contains(fields, static field => field.Key == "Row[0].ofs_byte" && field.Value == "2048");
        Assert.Contains(fields, static field => field.Key == "Row[0].ofs_frmid" && field.Value == "0");
        Assert.Contains(fields, static field => field.Key == "Row[1].ofs_frmid" && field.Value == "60");
    }

    [Fact]
    public void EveryDeclaredTableRowIsEmittedWithoutARecordLimit()
    {
        // 250 rows deliberately exceeds any private "first N rows" cap a parser might invent.
        const int rowCount = 250;
        var rows = new Dictionary<string, object>[rowCount];
        for (var index = 0; index < rowCount; index++)
        {
            rows[index] = Row(("ofs_byte", (ulong)(2048 + (index * 4096))), ("ofs_frmid", index * 60));
        }

        var seekTable = BuildTable(
            "VIDEO_SEEKINFO",
            columns:
            [
                TableColumn.Row("ofs_byte", CriUtfType.UInt64),
                TableColumn.Row("ofs_frmid", CriUtfType.SInt32),
            ],
            rows: rows);

        var usm = BuildChunk("CRID", payloadType: 1, channel: 0, payload: seekTable, headerSize: 24, padding: 0);
        using var source = new MemorySource(usm);
        var engine = new ParserEngine(ParserRegistry.CreateDefault());
        var document = engine.Parse(source, "manyrows.usm");

        var table = Assert.Single(Assert.Single(document.Root.Children).Children);
        var fields = engine.ParseNode(source, document, table).Fields;

        Assert.Contains(fields, static field => field.Key == "<RowCount>" && field.Value == "250");
        Assert.Contains(fields, static field => field.Key == $"Row[{rowCount - 1}].ofs_frmid"
            && field.Value == ((rowCount - 1) * 60).ToString(System.Globalization.CultureInfo.InvariantCulture));
        Assert.DoesNotContain(fields, static field => field.Kind == FieldKind.Warning);
        Assert.DoesNotContain(fields, static field => field.Kind == FieldKind.Note);
        Assert.DoesNotContain(document.Diagnostics, static diagnostic => diagnostic.Code == DiagnosticCodes.LimitRecords);
    }

    [Fact]
    public void CommentChunkTextIsNotReportedAsABrokenTable()
    {
        var usm = BuildUsm();
        using var source = new MemorySource(usm);
        var engine = new ParserEngine(ParserRegistry.CreateDefault());
        var document = engine.Parse(source, "sample.usm");

        var comment = document.Root.Children.Single(
            static child => child.Name == "VideoChunk" && child.Children.Length == 0 && child.Range.Length <= 0x80);
        var fields = engine.ParseNode(source, document, comment).Fields;
        Assert.Contains(fields, static field => field.Key == "ChunkType" && field.Value == "2 (Comment)");
        Assert.DoesNotContain(fields, static field => field.Kind == FieldKind.Note);
    }

    [Fact]
    public void TruncatedChunkIsClampedAndReported()
    {
        var usm = BuildUsm();
        var truncated = usm[..(usm.Length - 40)];
        using var source = new MemorySource(truncated);
        var engine = new ParserEngine(ParserRegistry.CreateDefault());
        var document = engine.Parse(source, "truncated.usm");

        Assert.Empty(NodeTreeValidator.Validate(document.Root, source.Length, requirePayloadCoverage: true));
        Assert.Contains(document.Diagnostics, static diagnostic => diagnostic.Code == DiagnosticCodes.TruncatedPayload);
    }

    [Fact]
    public void ZeroLengthChunkStopsTheWalkInsteadOfLooping()
    {
        var header = BuildChunk("@SFV", payloadType: 0, channel: 0, payload: [], headerSize: 24, padding: 0, lengthOverride: 0);
        using var source = new MemorySource(Concat(BuildCrid(), header));
        var engine = new ParserEngine(ParserRegistry.CreateDefault());
        var document = engine.Parse(source, "zero.usm");

        Assert.Contains(document.Diagnostics, static diagnostic => diagnostic.Code == DiagnosticCodes.InvalidLength);
        Assert.Empty(NodeTreeValidator.Validate(document.Root, source.Length));
    }

    [Fact]
    public void NonCriDataFallsBackToRaw()
    {
        var bytes = new byte[512];
        bytes.AsSpan().Fill(0x5A);
        using var source = new MemorySource(bytes);
        var engine = new ParserEngine(ParserRegistry.CreateDefault());
        var document = engine.Parse(source, "notusm.bin");

        Assert.Equal("raw", document.Parser.Id);
    }

    private static bool ChildTableNameIs(
        ParserEngine engine,
        IRandomAccessSource source,
        ParseDocument document,
        FormatNode node,
        string name)
    {
        var fields = engine.ParseNode(source, document, node).Fields;
        return fields.Any(field => field.Key == "Name" && field.Value == name);
    }

    // ---- sample builders -------------------------------------------------------------------

    /// <summary>
    /// Builds a minimal USM: CRID header with a two-row directory table, a video header table, an
    /// audio header table, a video seek table, comment chunks and two small data chunks.
    /// </summary>
    private static byte[] BuildUsm()
    {
        var directory = BuildTable(
            "CRIUSF_DIR_STREAM",
            columns:
            [
                TableColumn.Row("stmid", CriUtfType.UInt32),
                TableColumn.Row("chno", CriUtfType.UInt16),
                TableColumn.Row("filename", CriUtfType.String),
            ],
            rows:
            [
                Row(("stmid", 1079199318u), ("chno", 0), ("filename", "video.ivf")),
                Row(("stmid", 1079199297u), ("chno", 0), ("filename", "audio.hca")),
            ]);

        var videoHeader = BuildTable(
            "VIDEO_HDRINFO",
            columns:
            [
                TableColumn.Row("width", CriUtfType.UInt32),
                TableColumn.Row("height", CriUtfType.UInt32),
                TableColumn.Row("mpeg_codec", CriUtfType.UInt8),
                TableColumn.Row("total_frames", CriUtfType.UInt32),
                TableColumn.Row("framerate_n", CriUtfType.UInt32),
                TableColumn.Row("framerate_d", CriUtfType.UInt32),
            ],
            rows:
            [
                Row(
                    ("width", 1280u),
                    ("height", 720u),
                    ("mpeg_codec", 9),
                    ("total_frames", 120u),
                    ("framerate_n", 30000u),
                    ("framerate_d", 1000u)),
            ]);

        var audioHeader = BuildTable(
            "AUDIO_HDRINFO",
            columns:
            [
                TableColumn.Row("audio_codec", CriUtfType.UInt8),
                TableColumn.Row("sampling_rate", CriUtfType.UInt32),
                TableColumn.Row("total_samples", CriUtfType.UInt32),
                TableColumn.Row("num_channels", CriUtfType.UInt8),
            ],
            rows:
            [
                Row(("audio_codec", 4), ("sampling_rate", 48000u), ("total_samples", 96000u), ("num_channels", 2)),
            ]);

        var seekInfo = BuildTable(
            "VIDEO_SEEKINFO",
            columns:
            [
                TableColumn.Row("ofs_byte", CriUtfType.UInt64),
                TableColumn.Row("ofs_frmid", CriUtfType.SInt32),
                TableColumn.WithConstant("num_skip", CriUtfType.SInt16, 0),
                TableColumn.WithConstant("resv", CriUtfType.SInt16, 0),
            ],
            rows:
            [
                Row(("ofs_byte", 2048UL), ("ofs_frmid", 0)),
                Row(("ofs_byte", 8192UL), ("ofs_frmid", 60)),
            ]);

        var videoData = new byte[0x120];
        videoData.AsSpan().Fill(0x11);
        var audioData = new byte[0x100];
        audioData.AsSpan().Fill(0x22);

        return Concat(
            BuildChunk("CRID", payloadType: 1, channel: 0, payload: directory, headerSize: 24, padding: 8),
            BuildChunk("@SFV", payloadType: 1, channel: 0, payload: videoHeader, headerSize: 24, padding: 0),
            BuildChunk("@SFA", payloadType: 1, channel: 0, payload: audioHeader, headerSize: 24, padding: 0),
            BuildChunk("@SFV", payloadType: 2, channel: 0, payload: CommentText(), headerSize: 24, padding: 0),
            BuildChunk("@SFV", payloadType: 3, channel: 0, payload: seekInfo, headerSize: 24, padding: 0),
            BuildChunk("@SFV", payloadType: 0, channel: 0, payload: videoData, headerSize: 24, padding: 0),
            BuildChunk("@SFA", payloadType: 0, channel: 0, payload: audioData, headerSize: 24, padding: 0));
    }

    private static byte[] BuildCrid() => BuildChunk(
        "CRID",
        payloadType: 1,
        channel: 0,
        payload: BuildTable(
            "CRIUSF_DIR_STREAM",
            columns: [TableColumn.Row("stmid", CriUtfType.UInt32)],
            rows: [Row(("stmid", 0u))]),
        headerSize: 24,
        padding: 0);

    private static byte[] CommentText()
    {
        var text = Encoding.ASCII.GetBytes("#HEADER END     ===============\0");
        var padded = new byte[(text.Length + 0x1F) / 0x20 * 0x20];
        text.CopyTo(padded, 0);
        return padded;
    }

    /// <summary>
    /// Writes one USM chunk: 8-byte prefix plus the 0x10-byte header body. <c>HeaderSize</c> counts
    /// from offset 8, so the payload starts at <c>8 + headerSize</c>.
    /// </summary>
    private static byte[] BuildChunk(
        string id,
        ushort payloadType,
        byte channel,
        byte[] payload,
        ushort headerSize,
        ushort padding,
        int? lengthOverride = null)
    {
        // The declared length starts counting at offset 8 and includes the header body, payload and
        // padding bytes. Padding is written as zero fill so the next chunk stays aligned.
        var declaredLength = headerSize + payload.Length + padding;
        var chunk = new byte[8 + declaredLength];
        Encoding.ASCII.GetBytes(id).CopyTo(chunk, 0);
        BinaryPrimitives.WriteUInt32BigEndian(chunk.AsSpan(4), (uint)(lengthOverride ?? declaredLength));
        BinaryPrimitives.WriteUInt16BigEndian(chunk.AsSpan(8), headerSize);
        BinaryPrimitives.WriteUInt16BigEndian(chunk.AsSpan(0x0A), padding);
        chunk[0x0C] = channel;
        BinaryPrimitives.WriteUInt16BigEndian(chunk.AsSpan(0x0E), payloadType);
        BinaryPrimitives.WriteUInt32BigEndian(chunk.AsSpan(0x10), 0);
        BinaryPrimitives.WriteUInt32BigEndian(chunk.AsSpan(0x14), 30000);
        payload.CopyTo(chunk, 8 + headerSize);
        return chunk;
    }

    /// <summary>Serializes a minimal but valid @@UTF table (header, schema, rows, strings).</summary>
    private static byte[] BuildTable(
        string name,
        TableColumn[] columns,
        Dictionary<string, object>[] rows)
    {
        var strings = new List<byte>();
        strings.AddRange([(byte)'<', (byte)'N', (byte)'U', (byte)'L', (byte)'L', (byte)'>', 0]);
        var nameOffset = strings.Count;
        strings.AddRange(Encoding.Latin1.GetBytes(name));
        strings.Add(0);

        var columnNameOffsets = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var column in columns)
        {
            columnNameOffsets[column.Name] = strings.Count;
            strings.AddRange(Encoding.Latin1.GetBytes(column.Name));
            strings.Add(0);
        }

        // Row-string values share the same pool.
        var stringValues = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var row in rows)
        {
            foreach (var column in columns)
            {
                if (column.Type == CriUtfType.String && row.TryGetValue(column.Name, out var value))
                {
                    var text = (string)value;
                    stringValues.TryAdd(text, strings.Count);
                    strings.AddRange(Encoding.Latin1.GetBytes(text));
                    strings.Add(0);
                }
            }
        }

        var schema = new List<byte>();
        foreach (var column in columns)
        {
            schema.Add((byte)(0x10 | (column.HasConstant ? 0x20 : 0x40) | (int)column.Type));
            WriteUInt32(schema, (uint)columnNameOffsets[column.Name]);
            if (column.HasConstant)
            {
                WriteValue(schema, column.Type, column.Constant!);
            }
        }

        var rowWidth = columns.Where(static column => !column.HasConstant)
            .Sum(static column => CriUtfConstants.ValueSize(column.Type));
        var rowBytes = new List<byte>();
        foreach (var row in rows)
        {
            foreach (var column in columns)
            {
                if (column.HasConstant)
                {
                    continue;
                }

                WriteValue(rowBytes, column.Type, column.Name == "filename" || column.Type == CriUtfType.String
                    ? stringValues[(string)row[column.Name]]
                    : row[column.Name]);
            }
        }

        var headerLength = 0x20;
        var schemaOffset = headerLength;
        var rowsOffset = schemaOffset + schema.Count;
        var stringsOffset = rowsOffset + rowBytes.Count;
        var dataOffset = stringsOffset + strings.Count;

        // dataOffset is the total table size measured from the "@UTF" magic; the size field stores
        // that total minus the 8-byte prefix.
        var table = new byte[dataOffset];
        Encoding.ASCII.GetBytes("@UTF").CopyTo(table, 0);
        BinaryPrimitives.WriteUInt32BigEndian(table.AsSpan(4), (uint)(dataOffset - 8));
        BinaryPrimitives.WriteUInt16BigEndian(table.AsSpan(8), 0);
        BinaryPrimitives.WriteUInt16BigEndian(table.AsSpan(0x0A), (ushort)(rowsOffset - 8));
        BinaryPrimitives.WriteUInt32BigEndian(table.AsSpan(0x0C), (uint)(stringsOffset - 8));
        BinaryPrimitives.WriteUInt32BigEndian(table.AsSpan(0x10), (uint)(dataOffset - 8));
        BinaryPrimitives.WriteUInt32BigEndian(table.AsSpan(0x14), (uint)nameOffset);
        BinaryPrimitives.WriteUInt16BigEndian(table.AsSpan(0x18), (ushort)columns.Length);
        BinaryPrimitives.WriteUInt16BigEndian(table.AsSpan(0x1A), (ushort)rowWidth);
        BinaryPrimitives.WriteUInt32BigEndian(table.AsSpan(0x1C), (uint)rows.Length);
        // All section offsets below are absolute from the table start; the header fields store the
        // same value minus the 8-byte "@UTF"+size prefix.
        schema.CopyTo(table, schemaOffset);
        rowBytes.CopyTo(table, rowsOffset);
        strings.CopyTo(table, stringsOffset);
        return table;
    }

    private static void WriteValue(List<byte> destination, CriUtfType type, object value)
    {
        switch (type)
        {
            case CriUtfType.UInt8:
                destination.Add(Convert.ToByte(value, System.Globalization.CultureInfo.InvariantCulture));
                break;
            case CriUtfType.SInt8:
                destination.Add(unchecked((byte)Convert.ToSByte(value, System.Globalization.CultureInfo.InvariantCulture)));
                break;
            case CriUtfType.UInt16:
                WriteUInt16(destination, Convert.ToUInt16(value, System.Globalization.CultureInfo.InvariantCulture));
                break;
            case CriUtfType.SInt16:
                WriteUInt16(destination, unchecked((ushort)Convert.ToInt16(value, System.Globalization.CultureInfo.InvariantCulture)));
                break;
            case CriUtfType.UInt32:
            case CriUtfType.String:
                WriteUInt32(destination, Convert.ToUInt32(value, System.Globalization.CultureInfo.InvariantCulture));
                break;
            case CriUtfType.SInt32:
                WriteUInt32(destination, unchecked((uint)Convert.ToInt32(value, System.Globalization.CultureInfo.InvariantCulture)));
                break;
            case CriUtfType.UInt64:
                WriteUInt64(destination, Convert.ToUInt64(value, System.Globalization.CultureInfo.InvariantCulture));
                break;
            case CriUtfType.SInt64:
                WriteUInt64(destination, unchecked((ulong)Convert.ToInt64(value, System.Globalization.CultureInfo.InvariantCulture)));
                break;
            default:
                throw new NotSupportedException($"Test builder does not write {type}.");
        }
    }

    private static void WriteUInt16(List<byte> destination, ushort value)
    {
        Span<byte> buffer = stackalloc byte[2];
        BinaryPrimitives.WriteUInt16BigEndian(buffer, value);
        destination.AddRange(buffer.ToArray());
    }

    private static void WriteUInt32(List<byte> destination, uint value)
    {
        Span<byte> buffer = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(buffer, value);
        destination.AddRange(buffer.ToArray());
    }

    private static void WriteUInt64(List<byte> destination, ulong value)
    {
        Span<byte> buffer = stackalloc byte[8];
        BinaryPrimitives.WriteUInt64BigEndian(buffer, value);
        destination.AddRange(buffer.ToArray());
    }

    private static Dictionary<string, object> Row(params (string Key, object Value)[] cells)
    {
        var row = new Dictionary<string, object>(StringComparer.Ordinal);
        foreach (var (key, value) in cells)
        {
            row[key] = value;
        }

        return row;
    }

    private sealed record TableColumn(string Name, CriUtfType Type, bool HasConstant, object? Constant)
    {
        public static TableColumn Row(string name, CriUtfType type) => new(name, type, false, null);

        public static TableColumn WithConstant(string name, CriUtfType type, object value) => new(name, type, true, value);
    }

    private static byte[] Concat(params byte[][] parts)
    {
        var total = parts.Sum(static part => part.Length);
        var result = new byte[total];
        var offset = 0;
        foreach (var part in parts)
        {
            part.CopyTo(result, offset);
            offset += part.Length;
        }

        return result;
    }
}
