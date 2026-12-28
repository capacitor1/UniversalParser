using System.Buffers.Binary;
using System.Text;
using UniversalParser.Core.Binary;
using UniversalParser.Core.Model;
using UniversalParser.Core.Parsing;
using UniversalParser.Core.Validation;

namespace UniversalParser.Tests.Formats;

/// <summary>
/// Blu-ray playlist (<c>MPLS</c>) and clip-information (<c>CLPI</c>) coverage: the section tables, the
/// self-sized records, the mark tables and the CPI EP map. Every sample is built in memory.
/// </summary>
public sealed class BluRayParserTests
{
    [Fact]
    public void PlayListWithThreeItemsAndOneMarkTableParses()
    {
        var file = BuildMpls(
            items: [("00000", 188_955_000, 194_157_697), ("00001", 194_152_500, 401_023_539)],
            subPaths: 1,
            marks: [(1, 0, 188_955_000u)]);

        var (document, source) = Parse(file, "00000.mpls");
        using (source)
        {
            Assert.Equal("mpls", document.Parser.Id);
            Assert.Equal("Blu-ray Playlist (MPLS)", document.Root.Name);
            Assert.Empty(NodeTreeValidator.Validate(document.Root, source.Length, requirePayloadCoverage: true));

            Assert.Equal(
                ["Header", "AppInfoPlayList", "PlayList", "PlayListMark"],
                document.Root.Children.Select(static node => node.Name));

            var playList = document.Root.Children[2];
            Assert.Equal(NodeKind.Container, playList.Kind);
            Assert.Equal(
                ["<padding>", "PlayListHeader", "PlayItem[0]", "PlayItem[1]", "SubPath[0]"],
                playList.Children.Select(static node => node.Name));

            var engine = new ParserEngine(ParserRegistry.CreateDefault());
            var markTable = engine.ParseNode(source, document, document.Root.Children.Single(static node => node.Name == "PlayListMark"));
            Assert.Empty(markTable.Diagnostics);
            Assert.Equal("1", FieldValue(markTable, "number_of_marks"));
            Assert.Equal("1 (entry mark)", FieldValue(markTable, "mark[0].mark_type"));
            Assert.Equal("188955000", FieldValue(markTable, "mark[0].mark_time_stamp"));
            Assert.Equal("4199.000", FieldValue(markTable, "<mark[0].mark_time_seconds>"));
            Assert.Equal("65535", FieldValue(markTable, "mark[0].entry_ES_PID"));
        }
    }

    [Fact]
    public void PlayItemExposesTimingStreamsAndLanguages()
    {
        var file = BuildMpls(
            items: [("00000", 188_955_000, 194_157_697)],
            subPaths: 0,
            marks: []);

        var (document, source) = Parse(file, "single.mpls");
        using (source)
        {
            var engine = new ParserEngine(ParserRegistry.CreateDefault());
            var playList = document.Root.Children[2];
            var item = playList.Children.First(static node => node.Name == "PlayItem[0]");
            var result = engine.ParseNode(source, document, item);

            Assert.Empty(result.Diagnostics);
            Assert.Equal("00000", FieldValue(result, "Clip_Information_file_name"));
            Assert.Equal("M2TS", FieldValue(result, "Clip_codec_identifier"));
            Assert.Equal("188955000", FieldValue(result, "IN_time"));
            Assert.Equal("4199.000", FieldValue(result, "<IN_time_seconds>"));
            Assert.Equal("194157697", FieldValue(result, "OUT_time"));
            Assert.Equal("4314.615", FieldValue(result, "<OUT_time_seconds>"));
            Assert.Equal("none", FieldValue(result, "UO_mask"));

            Assert.Equal("1", FieldValue(result, "STN_table.number_of_primary_video_streams"));
            Assert.Equal("1 (primary)", FieldValue(result, "primary_video_streams[0].stream_type"));
            Assert.Equal("4113", FieldValue(result, "primary_video_streams[0].PID"));
            Assert.Equal("0x1B (MPEG-4 AVC)", FieldValue(result, "primary_video_streams[0].coding_type"));
            Assert.Equal("6 (1080p)", FieldValue(result, "primary_video_streams[0].video_format"));
            Assert.Equal("1 (23.976 fps)", FieldValue(result, "primary_video_streams[0].frame_rate"));

            Assert.Equal("0x86 (DTS-HD Master Audio)", FieldValue(result, "primary_audio_streams[0].coding_type"));
            Assert.Equal("6 (5.1 channels)", FieldValue(result, "primary_audio_streams[0].audio_format"));
            Assert.Equal("jpn", FieldValue(result, "primary_audio_streams[0].language"));

            Assert.Equal("0x90 (Presentation Graphics)", FieldValue(result, "PG_streams[0].coding_type"));
            Assert.Equal("jpn", FieldValue(result, "PG_streams[0].language"));
        }
    }

    [Fact]
    public void UndefinedConnectionConditionIsReportedWithoutGuessing()
    {
        var file = BuildMpls(items: [("00001", 0, 45_000)], subPaths: 0, marks: [], connectionCondition: 2);

        var (document, source) = Parse(file, "bad-cc.mpls");
        using (source)
        {
            var engine = new ParserEngine(ParserRegistry.CreateDefault());
            var item = document.Root.Children[2].Children.First(static node => node.Name == "PlayItem[0]");
            var result = engine.ParseNode(source, document, item);

            Assert.Contains(result.Diagnostics, static diagnostic => diagnostic.Code == DiagnosticCodes.SchemaMismatch);
            Assert.Equal("00001", FieldValue(result, "Clip_Information_file_name"));
        }
    }

    [Fact]
    public void TruncatedPlayItemIsClampedAndReported()
    {
        var file = BuildMpls(items: [("00000", 0, 45_000)], subPaths: 0, marks: []);
        // Shorten the PlayItem record so its declared length runs past the section.
        var playList = 0x3A;
        var itemLengthOffset = playList + 4 + 6;
        BinaryPrimitives.WriteUInt16BigEndian(file.AsSpan(itemLengthOffset, 2), 400);

        var (document, source) = Parse(file, "truncated.mpls");
        using (source)
        {
            Assert.Empty(NodeTreeValidator.Validate(document.Root, source.Length));
            Assert.Contains(document.Diagnostics, static diagnostic => diagnostic.Code == DiagnosticCodes.TruncatedPayload);
            Assert.Contains(document.Root.Children, static node => node.Name == "PlayList");
        }
    }

    [Fact]
    public void EmptyMarkTableIsAllowed()
    {
        var file = BuildMpls(items: [("00000", 0, 45_000)], subPaths: 0, marks: []);

        var (document, source) = Parse(file, "no-marks.mpls");
        using (source)
        {
            var engine = new ParserEngine(ParserRegistry.CreateDefault());
            var result = engine.ParseNode(source, document, document.Root.Children[3]);
            Assert.Empty(result.Diagnostics);
            Assert.Equal("0", FieldValue(result, "number_of_marks"));
            Assert.DoesNotContain(result.Fields, static field => field.Key.StartsWith("mark[", StringComparison.Ordinal));
        }
    }

    // ---- CLPI -------------------------------------------------------------------------------

    [Fact]
    public void ClipInfoSequenceAndProgramInfoParse()
    {
        var file = BuildClpi();

        var (document, source) = Parse(file, "00000.clpi");
        using (source)
        {
            Assert.Equal("clpi", document.Parser.Id);
            Assert.Equal("Blu-ray Clip Information (CLPI)", document.Root.Name);
            Assert.Empty(NodeTreeValidator.Validate(document.Root, source.Length, requirePayloadCoverage: true));
            Assert.Equal(
                ["Header", "ClipInfo", "SequenceInfo", "ProgramInfo", "CPI", "ClipMark"],
                document.Root.Children.Select(static node => node.Name));

            var engine = new ParserEngine(ParserRegistry.CreateDefault());

            var clipInfo = engine.ParseNode(source, document, document.Root.Children[1]);
            Assert.Empty(clipInfo.Diagnostics);
            Assert.Equal("1 (transport stream)", FieldValue(clipInfo, "clip_stream_type"));
            Assert.Equal("1 (main transport stream)", FieldValue(clipInfo, "application_type"));
            Assert.Equal("6000000", FieldValue(clipInfo, "TS_recording_rate"));
            Assert.Equal("2222176", FieldValue(clipInfo, "number_of_source_packets"));
            Assert.Equal("0x80", FieldValue(clipInfo, "TS_type_info.validity"));
            Assert.Equal("HDMV", FieldValue(clipInfo, "TS_type_info.format_identifier"));

            var sequence = engine.ParseNode(source, document, document.Root.Children[2]);
            Assert.Empty(sequence.Diagnostics);
            Assert.Equal("1", FieldValue(sequence, "number_of_ATC_sequences"));
            Assert.Equal("4315", FieldValue(sequence, "ATC_sequence[0].SPN_ATC_start"));
            Assert.Equal("4097", FieldValue(sequence, "ATC_sequence[0].STC_sequence[0].PCR_PID"));
            Assert.Equal("4199.000", FieldValue(sequence, "<ATC_sequence[0].STC_sequence[0].presentation_start_seconds>"));

            var program = engine.ParseNode(source, document, document.Root.Children[3]);
            Assert.Empty(program.Diagnostics);
            Assert.Equal("1", FieldValue(program, "number_of_programs"));
            Assert.Equal("256", FieldValue(program, "program[0].program_map_PID"));
            Assert.Equal("2", FieldValue(program, "program[0].number_of_streams"));
            Assert.Equal("0x1B (MPEG-4 AVC)", FieldValue(program, "program[0].stream[0].coding_type"));
            Assert.Equal("6 (1080p)", FieldValue(program, "program[0].stream[0].video_format"));
            Assert.Equal("0x86 (DTS-HD Master Audio)", FieldValue(program, "program[0].stream[1].coding_type"));
            Assert.Equal("jpn", FieldValue(program, "program[0].stream[1].language"));
        }
    }

    [Fact]
    public void CpiExposesTheEpMap()
    {
        var file = BuildClpi();

        var (document, source) = Parse(file, "cpi.clpi");
        using (source)
        {
            var engine = new ParserEngine(ParserRegistry.CreateDefault());
            var cpi = engine.ParseNode(source, document, document.Root.Children[4]);

            Assert.True(cpi.Diagnostics.IsEmpty, string.Join("; ", cpi.Diagnostics.Select(static d => d.Message)));
            Assert.Equal("1", FieldValue(cpi, "CPI_type"));
            Assert.Equal("1", FieldValue(cpi, "EP_map.number_of_stream_PID"));
            Assert.Equal("4113", FieldValue(cpi, "EP_map.entry[0].PID"));
            Assert.Equal("4", FieldValue(cpi, "EP_map.entry[0].number_of_EP_coarse"));
            Assert.Equal("2", FieldValue(cpi, "EP_map.entry[0].number_of_EP_fine"));
            Assert.Equal("14", FieldValue(cpi, "EP_map.entry[0].EP_map_start"));
            // The EP map holds the 4-byte fine offset plus four 8-byte coarse entries, so fine data
            // starts 36 bytes after the coarse table begins at offset 10 + 4 = 14.
            Assert.Equal("36", FieldValue(cpi, "EP_map.entry[0].fine_table_start"));

            Assert.Equal("0", FieldValue(cpi, "EP_map.entry[0].EP_coarse[0].ref_ep_fine_id"));
            Assert.Equal("720", FieldValue(cpi, "EP_map.entry[0].EP_coarse[0].PTS_EP_coarse"));
            Assert.Equal("4", FieldValue(cpi, "EP_map.entry[0].EP_coarse[0].SPN_EP_coarse"));
        }
    }

    [Fact]
    public void ZeroLengthClipMarkIsAccepted()
    {
        var file = BuildClpi();

        var (document, source) = Parse(file, "marks.clpi");
        using (source)
        {
            var engine = new ParserEngine(ParserRegistry.CreateDefault());
            var marks = engine.ParseNode(source, document, document.Root.Children.Single(static node => node.Name == "ClipMark"));
            Assert.Empty(marks.Diagnostics);
            Assert.DoesNotContain(marks.Fields, static field => field.Key == "number_of_marks");
        }
    }

    // ---- sample builders --------------------------------------------------------------------

    private static (ParseDocument Document, MemorySource Source) Parse(byte[] file, string name)
    {
        var source = new MemorySource(file);
        var engine = new ParserEngine(ParserRegistry.CreateDefault());
        return (engine.Parse(source, name), source);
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

    /// <summary>
    /// Minimal MPLS: header, AppInfoPlayList, PlayList with two items and an optional sub-path, and a
    /// mark table. The STN table is the same in every item.
    /// </summary>
    private static byte[] BuildMpls(
        (string Clip, uint In, uint Out)[] items,
        int subPaths,
        (byte Type, ushort Ref, uint Time)[] marks,
        int connectionCondition = 1)
    {
        var appInfo = new List<byte>();
        appInfo.AddRange(U32(14));
        appInfo.Add(0);
        appInfo.Add(1);
        appInfo.AddRange(U16(0));
        appInfo.AddRange(new byte[8]);
        appInfo.Add(0x40);
        appInfo.Add(0);

        var itemRecords = new List<byte[]>();
        foreach (var (clip, inTime, outTime) in items)
        {
            itemRecords.Add(BuildPlayItem(clip, inTime, outTime, connectionCondition));
        }

        var playList = new List<byte>();
        playList.AddRange(U32(0)); // patched below
        playList.AddRange(U16(0));
        playList.AddRange(U16((ushort)itemRecords.Count));
        playList.AddRange(U16((ushort)subPaths));
        foreach (var record in itemRecords)
        {
            playList.AddRange(record);
        }

        if (subPaths > 0)
        {
            playList.AddRange(BuildSubPath());
        }

        var playListLength = playList.Count - 4;
        var lengthBytes = U32((uint)playListLength);
        for (var index = 0; index < 4; index++)
        {
            playList[index] = lengthBytes[index];
        }

        var markTable = new List<byte>();
        markTable.AddRange(U16((ushort)marks.Length));
        foreach (var (type, reference, time) in marks)
        {
            markTable.Add(0);
            markTable.Add(type);
            markTable.AddRange(U16(reference));
            markTable.AddRange(U32(time));
            markTable.AddRange(U16(0xFFFF));
            markTable.AddRange(U32(0));
        }

        var markLength = markTable.Count;
        // Header is 40 bytes: type indicator, three offsets and 20 reserved bytes.
        var playListOffset = 40 + appInfo.Count;
        var markOffset = playListOffset + playList.Count;

        var file = new List<byte>();
        file.AddRange(Encoding.ASCII.GetBytes("MPLS0200"));
        file.AddRange(U32((uint)playListOffset));
        file.AddRange(U32((uint)markOffset));
        file.AddRange(U32(0));
        file.AddRange(new byte[20]);
        file.AddRange(appInfo);
        file.AddRange(playList);
        file.AddRange(U32((uint)markLength));
        file.AddRange(markTable);
        return file.ToArray();
    }

    private static byte[] BuildPlayItem(string clip, uint inTime, uint outTime, int connectionCondition)
    {
        var body = new List<byte>();
        body.AddRange(Encoding.ASCII.GetBytes(clip));
        body.AddRange(Encoding.ASCII.GetBytes("M2TS"));
        body.AddRange(U16((ushort)connectionCondition));
        body.Add(0); // ref_to_STC_id
        body.AddRange(U32(inTime));
        body.AddRange(U32(outTime));
        body.AddRange(new byte[8]); // UO mask
        body.Add(0); // random_access_flag
        body.Add(0); // still_mode
        body.AddRange(U16(0));
        body.AddRange(BuildStnTable());

        var record = new List<byte>();
        record.AddRange(U16((ushort)body.Count));
        record.AddRange(body);
        return record.ToArray();
    }

    /// <summary>STN table with one AVC video, one DTS-HD MA Japanese audio and one PG stream.</summary>
    private static byte[] BuildStnTable()
    {
        var table = new List<byte>();
        table.AddRange(new byte[2]);
        table.AddRange([1, 1, 1, 0, 0, 0, 0, 0]);
        table.AddRange(new byte[4]);

        table.AddRange(StreamEntry(1, 0x1011, [0x1B, 0x61]));
        table.AddRange(StreamEntry(1, 0x1100, [0x86, 0x61, (byte)'j', (byte)'p', (byte)'n']));
        table.AddRange(StreamEntry(1, 0x1200, [0x90, (byte)'j', (byte)'p', (byte)'n', 0]));

        var body = new List<byte>();
        body.AddRange(U16((ushort)table.Count));
        body.AddRange(table);
        return body.ToArray();
    }

    private static byte[] StreamEntry(byte streamType, ushort pid, byte[] attribute)
    {
        var pidRecord = new List<byte> { streamType };
        pidRecord.AddRange(U16(pid));
        return Sized(pidRecord.ToArray(), attribute);
    }

    private static byte[] Sized(byte[] pidRecord, byte[] attribute)
    {
        var record = new List<byte> { (byte)pidRecord.Length };
        record.AddRange(pidRecord);
        record.Add((byte)attribute.Length);
        record.AddRange(attribute);
        return record.ToArray();
    }

    private static byte[] BuildSubPath()
    {
        var subItem = new List<byte>();
        subItem.AddRange(Encoding.ASCII.GetBytes("00017"));
        subItem.AddRange(Encoding.ASCII.GetBytes("M2TS"));
        subItem.Add(0); // is_multi_clip
        subItem.AddRange(new byte[3]);
        subItem.Add(0); // ref_to_STC_id
        subItem.AddRange(U32(27_000_000));
        subItem.AddRange(U32(27_001_876));
        subItem.AddRange(U16(0));
        subItem.AddRange(U32(0));

        var record = new List<byte>();
        record.AddRange(U16((ushort)subItem.Count));
        record.AddRange(subItem);

        var subPath = new List<byte>();
        subPath.Add(0);
        subPath.Add(3);
        subPath.AddRange(U16(0));
        subPath.Add(0);
        subPath.Add(1);
        subPath.AddRange(record);

        var section = new List<byte>();
        section.AddRange(U32((uint)subPath.Count));
        section.AddRange(subPath);
        return section.ToArray();
    }

    private static byte[] BuildClpi()
    {
        var clipInfo = new List<byte>();
        clipInfo.AddRange(new byte[2]);
        clipInfo.Add(1);
        clipInfo.Add(1);
        clipInfo.AddRange(U32(0));
        clipInfo.AddRange(U32(6_000_000));
        clipInfo.AddRange(U32(2_222_176));
        clipInfo.AddRange(new byte[128]);

        var tsTypeInfo = new List<byte>();
        tsTypeInfo.Add(0x80);
        tsTypeInfo.AddRange(Encoding.ASCII.GetBytes("HDMV"));
        clipInfo.AddRange(U16((ushort)tsTypeInfo.Count));
        clipInfo.AddRange(tsTypeInfo);
        clipInfo.AddRange(U16(0)); // trailing audio format block with zero length
        clipInfo.AddRange(U32(0));

        var clipInfoSection = new List<byte>();
        clipInfoSection.AddRange(U32((uint)clipInfo.Count));
        clipInfoSection.AddRange(clipInfo);

        var sequenceBody = new List<byte>();
        sequenceBody.Add(0);
        sequenceBody.Add(1);
        sequenceBody.AddRange(U32(4315));
        sequenceBody.Add(1);
        sequenceBody.Add(0);
        sequenceBody.AddRange(U16(0x1001));
        sequenceBody.AddRange(U32(4315));
        sequenceBody.AddRange(U32(188_955_000));
        sequenceBody.AddRange(U32(194_157_697));

        var sequenceSection = new List<byte>();
        sequenceSection.AddRange(U32((uint)sequenceBody.Count));
        sequenceSection.AddRange(sequenceBody);

        var programBody = BuildProgramInfo();
        var programSection = new List<byte>();
        programSection.AddRange(U32((uint)programBody.Length));
        programSection.AddRange(programBody);

        var cpiBody = BuildCpi();
        var cpiSection = new List<byte>();
        cpiSection.AddRange(U32((uint)cpiBody.Length));
        cpiSection.AddRange(cpiBody);

        var markSection = U32(0);

        var sequenceOffset = 40 + clipInfoSection.Count;
        var programOffset = sequenceOffset + sequenceSection.Count;
        var cpiOffset = programOffset + programSection.Count;
        var markOffset = cpiOffset + cpiSection.Count;

        var file = new List<byte>();
        file.AddRange(Encoding.ASCII.GetBytes("HDMV0200"));
        file.AddRange(U32((uint)sequenceOffset));
        file.AddRange(U32((uint)programOffset));
        file.AddRange(U32((uint)cpiOffset));
        file.AddRange(U32((uint)markOffset));
        file.AddRange(U32(0));
        file.AddRange(new byte[12]);
        file.AddRange(clipInfoSection);
        file.AddRange(sequenceSection);
        file.AddRange(programSection);
        file.AddRange(cpiSection);
        file.AddRange(markSection);
        return file.ToArray();
    }

    /// <summary>One program with one AVC stream and one DTS-HD MA stream, each carrying a 12-byte ISRC.</summary>
    private static byte[] BuildProgramInfo()
    {
        var body = new List<byte>();
        body.Add(0);
        body.Add(1);
        body.AddRange(U32(0));
        body.AddRange(U16(0x0100));
        body.Add(2);
        body.Add(0);

        var video = new List<byte> { 0x1B, 0x61, 0x30 };
        video.AddRange(new byte[17]);
        video.AddRange(new byte[12]);
        body.AddRange(U16(0x1011));
        body.Add((byte)video.Count);
        body.AddRange(video);

        var audio = new List<byte> { 0x86, 0x61, (byte)'j', (byte)'p', (byte)'n' };
        audio.AddRange(new byte[16]);
        audio.AddRange(new byte[12]);
        body.AddRange(U16(0x1100));
        body.Add((byte)audio.Count);
        body.AddRange(audio);
        return body.ToArray();
    }

    /// <summary>CPI with one stream: 4 coarse entries of 8 bytes and 2 fine entries of 4 bytes.</summary>
    private static byte[] BuildCpi()
    {
        var body = new List<byte>();
        body.AddRange(U16(0x0001)); // 12 reserved bits + CPI_type 1
        body.Add(0);
        body.Add(1);
        body.AddRange(U16(0x1011));
        body.AddRange(U16(0x0004)); // type 0, coarse count 4
        // 18-bit fine count: 2 reserved bits and the high 2 bits in the first word, low 16 in the next.
        body.AddRange(U16((2 - 2) >> 16)); // high 2 bits of 2
        body.AddRange(U16(2 & 0xFFFF));    // low 16 bits of 2

        // The EP map offset is relative to the byte right after the CPI_type word: 2 bytes of map
        // header plus this 12-byte entry record put the EP map at offset 14.
        body.AddRange(U32(14));

        var coarse = new List<byte>();
        for (var index = 0; index < 4; index++)
        {
            // 18-bit fine id, 14-bit PTS, 32-bit SPN, packed into 64 bits from the most significant bit.
            var value = ((ulong)(index * 4) << 46) | ((ulong)(720 + index) << 32) | 4u;
            coarse.AddRange(U32((uint)(value >> 32)));
            coarse.AddRange(U32((uint)value));
        }

        var fine = new List<byte>();
        for (var index = 0; index < 2; index++)
        {
            var value = (uint)(index << 28) | (1u << 25) | ((uint)(825 + index) << 14) | (uint)(4 + index);
            fine.AddRange(U32(value));
        }

        // The fine-table offset is relative to the EP map start and sits in its first four bytes.
        var fineStart = 4 + coarse.Count;
        var epMap = new List<byte>();
        epMap.AddRange(U32((uint)fineStart));
        epMap.AddRange(coarse);
        epMap.AddRange(fine);

        body.AddRange(epMap);
        return body.ToArray();
    }

    private static byte[] U16(ushort value)
    {
        var bytes = new byte[2];
        BinaryPrimitives.WriteUInt16BigEndian(bytes, value);
        return bytes;
    }

    private static byte[] U32(uint value)
    {
        var bytes = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, value);
        return bytes;
    }
}
