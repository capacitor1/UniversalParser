using System.Buffers.Binary;
using System.Text;
using UniversalParser.Core.Binary;
using UniversalParser.Core.Model;
using UniversalParser.Core.Parsing;
using UniversalParser.Core.Validation;

namespace UniversalParser.Tests.Formats;

/// <summary>
/// ISOBMFF Nero chapter list ('chpl') coverage: the version 1 and version 0 layouts, the byte-wide
/// chapter count, 100-nanosecond start times, and that titles keep their UTF-8 text. Samples are
/// built in memory.
/// </summary>
public sealed class ChplParserTests
{
    [Fact]
    public void Version1ChapterListExposesEveryChapter()
    {
        var chapters = new List<(ulong Start, string Title)>
        {
            (0, "Opening"),
            (110_000_000, "はじめから"),
            (1_400_000_000, "プロローグ"),
        };
        var file = BuildMp4(BuildChpl(1, chapters));

        using var source = new MemorySource(file);
        var engine = new ParserEngine(ParserRegistry.CreateDefault());
        var document = engine.Parse(source, "chapters.mp4");

        Assert.Equal("isobmff", document.Parser.Id);
        Assert.Empty(NodeTreeValidator.Validate(document.Root, source.Length, requirePayloadCoverage: true));

        var chpl = FindChpl(document.Root);
        Assert.NotNull(chpl);
        Assert.Equal(NodeKind.Leaf, chpl!.Kind);

        var result = engine.ParseNode(source, document, chpl);
        Assert.Equal("ChapterList 'chpl'", result.Title);
        Assert.Empty(result.Diagnostics);

        Assert.Equal("1", FieldValue(result, "version"));
        Assert.Equal("0x000000", FieldValue(result, "flags"));
        Assert.Equal("0", FieldValue(result, "reserved"));
        Assert.Equal("3", FieldValue(result, "chapter_count"));

        Assert.Equal("0", FieldValue(result, "chapter[0].start_time"));
        Assert.Equal("0.000", FieldValue(result, "chapter[0].<start_time_seconds>"));
        Assert.Equal("Opening", FieldValue(result, "chapter[0].title"));

        Assert.Equal("110000000", FieldValue(result, "chapter[1].start_time"));
        Assert.Equal("11.000", FieldValue(result, "chapter[1].<start_time_seconds>"));
        Assert.Equal("15", FieldValue(result, "chapter[1].title_length"));
        Assert.Equal("はじめから", FieldValue(result, "chapter[1].title"));

        Assert.Equal("140.000", FieldValue(result, "chapter[2].<start_time_seconds>"));
        Assert.Equal("プロローグ", FieldValue(result, "chapter[2].title"));
    }

    [Fact]
    public void Version0HasNoReservedField()
    {
        var file = BuildMp4(BuildChpl(0, [(5_000_000_000, "One")]));

        using var source = new MemorySource(file);
        var engine = new ParserEngine(ParserRegistry.CreateDefault());
        var document = engine.Parse(source, "chapters-v0.mp4");

        var result = engine.ParseNode(source, document, FindChpl(document.Root)!);
        Assert.Equal("0", FieldValue(result, "version"));
        Assert.DoesNotContain(result.Fields, static field => field.Key == "reserved");
        Assert.Equal("1", FieldValue(result, "chapter_count"));
        Assert.Equal("500.000", FieldValue(result, "chapter[0].<start_time_seconds>"));
        Assert.Equal("One", FieldValue(result, "chapter[0].title"));
        Assert.Empty(result.Diagnostics);
    }

    [Fact]
    public void EmptyChapterListOnlyReportsItsCount()
    {
        var file = BuildMp4(BuildChpl(1, []));

        using var source = new MemorySource(file);
        var engine = new ParserEngine(ParserRegistry.CreateDefault());
        var document = engine.Parse(source, "empty.mp4");

        var result = engine.ParseNode(source, document, FindChpl(document.Root)!);
        Assert.Equal("0", FieldValue(result, "chapter_count"));
        Assert.DoesNotContain(result.Fields, static field => field.Key.StartsWith("chapter[", StringComparison.Ordinal));
        Assert.Empty(result.Diagnostics);
    }

    [Fact]
    public void TitleRunningPastTheBoxIsClampedAndReported()
    {
        // The chapter declares a 64-byte title but only four bytes follow.
        var payload = BuildChpl(1, [(1_000_000_000, "abcd")]);
        payload[^5] = 64;

        var file = BuildMp4(payload);
        using var source = new MemorySource(file);
        var engine = new ParserEngine(ParserRegistry.CreateDefault());
        var document = engine.Parse(source, "truncated.mp4");

        var chpl = FindChpl(document.Root)!;
        Assert.Equal((byte)64, file[chpl.Range.Offset + 8 + 4 + 4 + 1 + 8]);
        Assert.Empty(NodeTreeValidator.Validate(document.Root, source.Length, requirePayloadCoverage: true));

        var result = engine.ParseNode(source, document, chpl);
        Assert.Contains(result.Diagnostics, static diagnostic => diagnostic.Code == DiagnosticCodes.TruncatedPayload);
        Assert.Equal("abcd", FieldValue(result, "chapter[0].title"));
    }

    [Fact]
    public void UnknownVersionIsReportedAndNotGuessed()
    {
        var payload = BuildChpl(1, [(0, "First")]);
        payload[8] = 2; // first payload byte is the FullBox version

        var file = BuildMp4(payload);
        using var source = new MemorySource(file);
        var engine = new ParserEngine(ParserRegistry.CreateDefault());
        var document = engine.Parse(source, "v2.mp4");

        var result = engine.ParseNode(source, document, FindChpl(document.Root)!);
        Assert.Contains(result.Diagnostics, static diagnostic => diagnostic.Code == DiagnosticCodes.UnsupportedVersion);
        Assert.DoesNotContain(result.Fields, static field => field.Key == "chapter_count");
    }

    [Fact]
    public void ChapterCountIsOneByteNotFour()
    {
        // 40 chapters only fit because the count is a single byte; a 32-bit reader would see
        // 0x28000000 and walk off the box.
        var chapters = Enumerable.Range(0, 40)
            .Select(index => ((ulong)index * 10_000_000UL, string.Create(
                System.Globalization.CultureInfo.InvariantCulture,
                $"Chapter {index}")))
            .ToList();
        var file = BuildMp4(BuildChpl(1, chapters));

        using var source = new MemorySource(file);
        var engine = new ParserEngine(ParserRegistry.CreateDefault());
        var document = engine.Parse(source, "many.mp4");

        var result = engine.ParseNode(source, document, FindChpl(document.Root)!);
        Assert.Equal("40", FieldValue(result, "chapter_count"));
        Assert.Equal("Chapter 39", FieldValue(result, "chapter[39].title"));
        Assert.Equal("39.000", FieldValue(result, "chapter[39].<start_time_seconds>"));
        Assert.Empty(result.Diagnostics);
    }

    // ---- sample builder --------------------------------------------------------------------

    private static FormatNode? FindChpl(FormatNode root)
    {
        foreach (var child in root.Children)
        {
            if (child.Name == "chpl")
            {
                return child;
            }

            if (FindChpl(child) is { } nested)
            {
                return nested;
            }
        }

        return null;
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

    private static byte[] BuildChpl(byte version, IReadOnlyList<(ulong Start, string Title)> chapters)
    {
        var payload = new List<byte>();
        payload.Add(version);
        payload.AddRange([0, 0, 0]);
        if (version >= 1)
        {
            payload.AddRange([0, 0, 0, 0]);
        }

        payload.Add((byte)chapters.Count);
        foreach (var (start, title) in chapters)
        {
            var bytes = Encoding.UTF8.GetBytes(title);
            payload.AddRange(BigEndian(start));
            payload.Add((byte)bytes.Length);
            payload.AddRange(bytes);
        }

        return Box("chpl", payload.ToArray()).ToArray();
    }

    private static byte[] BigEndian(ulong value)
    {
        var bytes = new byte[8];
        BinaryPrimitives.WriteUInt64BigEndian(bytes, value);
        return bytes;
    }

    /// <summary>Minimal MP4: 'ftyp' plus 'moov'/'udta' holding the chapter box.</summary>
    private static byte[] BuildMp4(byte[] chpl)
    {
        var ftypPayload = new List<byte>();
        ftypPayload.AddRange(Encoding.ASCII.GetBytes("isom"));
        ftypPayload.AddRange([0, 0, 2, 0]); // minor_version
        ftypPayload.AddRange(Encoding.ASCII.GetBytes("isom"));
        ftypPayload.AddRange(Encoding.ASCII.GetBytes("mp41"));

        var udta = Box("udta", chpl);
        var moov = Box("moov", udta.ToArray());

        var file = new List<byte>();
        file.AddRange(Box("ftyp", ftypPayload.ToArray()));
        file.AddRange(moov);
        return file.ToArray();
    }

    private static List<byte> Box(string type, params byte[] payload)
    {
        var box = new List<byte>(payload.Length + 8);
        var size = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(size, (uint)(payload.Length + 8));
        box.AddRange(size);
        box.AddRange(Encoding.Latin1.GetBytes(type));
        box.AddRange(payload);
        return box;
    }
}
