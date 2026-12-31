using System.Buffers.Binary;
using System.Text;
using UniversalParser.Core.Binary;
using UniversalParser.Core.Model;
using UniversalParser.Core.Parsing;
using UniversalParser.Core.Validation;

namespace UniversalParser.Tests.Formats;

/// <summary>
/// JPEG coverage for the three v1.3.0 behaviours: several complete JPEG streams concatenated in one
/// file, the <c>JP</c> APPn identifier parsed as a JPEG XT / JUMBF box stream, and the <c>MPF</c>
/// APPn identifier parsed as a CIPA DC-007 multi-picture index. Every sample is built in memory.
/// </summary>
public sealed class JpegContainerTests
{
    // ---- multi-stream container -------------------------------------------------------------

    [Fact]
    public void ConcatenatedStreamsBecomeSeparateImages()
    {
        var file = Combine(SingleStream("first"), SingleStream("second"), SingleStream("third"));

        var (document, source) = Parse(file, "multi.jpg");
        using (source)
        {
            Assert.Equal("jpeg", document.Parser.Id);
            Assert.Empty(NodeTreeValidator.Validate(document.Root, source.Length, requirePayloadCoverage: true));
            Assert.Equal("jpeg-root:grouped", document.Root.StableId);

            Assert.Equal(3, document.Root.Children.Length);
            Assert.Equal(["Image[0]", "Image[1]", "Image[2]"], document.Root.Children.Select(static node => node.Name));

            // Every stream keeps its own markers, and no image is reported as trailing data.
            foreach (var image in document.Root.Children)
            {
                Assert.Equal(NodeKind.Container, image.Kind);
                Assert.Equal(["SOI", "COM", "EOI"], image.Children.Select(static node => node.Name));
                Assert.DoesNotContain(image.Children, static node => node.Name == "<trailing data>");
            }

            // Children cover the parent exactly: adjacent streams do not overlap or leave holes.
            var first = document.Root.Children[0];
            var second = document.Root.Children[1];
            Assert.Equal(first.Range.End, second.Range.Offset);
            Assert.Equal(source.Length, document.Root.Children[^1].Range.End);
        }
    }

    [Fact]
    public void SingleStreamKeepsTheFlatMarkerList()
    {
        var (document, source) = Parse(SingleStream("only"), "single.jpg");
        using (source)
        {
            Assert.Equal("jpeg-root", document.Root.StableId);
            Assert.Equal(["SOI", "COM", "EOI"], document.Root.Children.Select(static node => node.Name));
        }
    }

    [Fact]
    public void BytesAfterTheFinalEoiAreStillTrailingData()
    {
        var file = Combine(SingleStream("one"), [0x00, 0x01, 0x02, 0x03]);

        var (document, source) = Parse(file, "trailing.jpg");
        using (source)
        {
            // A non-JPEG tail must not be mistaken for another image, so the root stays flat.
            Assert.Equal("jpeg-root", document.Root.StableId);
            var trailing = document.Root.Children[^1];
            Assert.Equal("<trailing data>", trailing.Name);
            Assert.Equal(4, trailing.Range.Length);
            Assert.Contains(
                document.Diagnostics,
                static diagnostic => diagnostic.Code == DiagnosticCodes.TrailingData);
        }
    }

    [Fact]
    public void FillBytesBeforeASoiStillStartANewImage()
    {
        // Fill bytes before a marker are legal, so they may precede the SOI of a later stream.
        var second = SingleStream("second");
        var file = Combine(SingleStream("first"), [0xFF, 0xFF], second);

        var (document, source) = Parse(file, "filled.jpg");
        using (source)
        {
            Assert.Equal("jpeg-root:grouped", document.Root.StableId);
            Assert.Equal(2, document.Root.Children.Length);
            Assert.Equal(second.Length + 2, document.Root.Children[1].Range.Length);
            Assert.Empty(NodeTreeValidator.Validate(document.Root, source.Length, requirePayloadCoverage: true));
        }
    }

    [Fact]
    public void UnrelatedFillerBetweenStreamsBecomesAnExplicitRange()
    {
        // Canon files put a short run of unrelated bytes between the thumbnail EOI and the next SOI.
        var filler = new byte[] { 0x00, 0xAE, 0xC2, 0x77, 0xFF, 0xD8, 0x00, 0x11 };
        var second = SingleStream("second");
        var file = Combine(SingleStream("first"), filler, second);

        var (document, source) = Parse(file, "canon-multi.jpg");
        using (source)
        {
            Assert.Equal("jpeg-root:grouped", document.Root.StableId);
            Assert.Equal(
                ["Image[0]", "<unparsed data>", "Image[1]"],
                document.Root.Children.Select(static node => node.Name));
            Assert.Empty(NodeTreeValidator.Validate(document.Root, source.Length, requirePayloadCoverage: true));

            var gap = document.Root.Children[1];
            Assert.Equal(NodeKind.Unparsed, gap.Kind);
            Assert.Equal(filler.Length, gap.Range.Length);
            Assert.Equal(second.Length, document.Root.Children[2].Range.Length);
            Assert.Contains(
                document.Diagnostics,
                static diagnostic => diagnostic.Code == DiagnosticCodes.TrailingData);
        }
    }

    [Fact]
    public void TrailingBytesAfterTheLastOfSeveralStreamsStayVisible()
    {
        var tail = new byte[] { 0xAA, 0xBB, 0xCC };
        var file = Combine(SingleStream("first"), [0x01, 0x02], SingleStream("second"), tail);

        var (document, source) = Parse(file, "tail-multi.jpg");
        using (source)
        {
            Assert.Equal(
                ["Image[0]", "<unparsed data>", "Image[1]", "<trailing data>"],
                document.Root.Children.Select(static node => node.Name));
            Assert.Equal(3, document.Root.Children[^1].Range.Length);
            Assert.Empty(NodeTreeValidator.Validate(document.Root, source.Length, requirePayloadCoverage: true));
        }
    }

    [Fact]
    public void ImageNodesCarryTheirOwnImageSummary()
    {
        var (document, source) = Parse(Combine(SingleStream("a"), SingleStream("b")), "two.jpg");
        using (source)
        {
            var engine = new ParserEngine(ParserRegistry.CreateDefault());
            var result = engine.ParseNode(source, document, document.Root.Children[1]);

            Assert.Equal("Image[1] '\\xFF\\xD8'", result.Title);
            Assert.Equal("3", FieldValue(result, "<MarkerCount>"));
            Assert.Equal("0", FieldValue(result, "<ScanCount>"));
            Assert.Equal(document.Root.Children[1].Range.Length.ToString(System.Globalization.CultureInfo.InvariantCulture), FieldValue(result, "<StreamLength>"));
        }
    }

    // ---- APPn JP / JUMBF --------------------------------------------------------------------

    [Fact]
    public void JpIdentifierIsDispatchedFromAnyAppNumber()
    {
        // The identifier, not the APP number, decides the body: APP5 here, not APP11.
        var file = SingleStream("body", BuildApp(0xE5, JpegXt(Jumbf())));
        var (document, source) = Parse(file, "jumbf-app5.jpg");
        using (source)
        {
            Assert.Empty(NodeTreeValidator.Validate(document.Root, source.Length, requirePayloadCoverage: true));

            var app = FindChild(document.Root, "APP5");
            Assert.Equal(NodeKind.Container, app.Kind);
            Assert.Equal("jumb", app.Children[0].Name);
            Assert.Equal("jumd", app.Children[0].Children[0].Name);

            var engine = new ParserEngine(ParserRegistry.CreateDefault());
            var result = engine.ParseNode(source, document, app);
            Assert.Empty(result.Diagnostics);
            Assert.Equal("JP", FieldValue(result, "Identifier"));
            Assert.Equal("1", FieldValue(result, "En"));
            Assert.Equal("1", FieldValue(result, "Z"));
            Assert.Equal("1", FieldValue(result, "<JumbfBoxCount>"));
            Assert.Equal("1", FieldValue(result, "<DescriptionBoxCount>"));

            var description = engine.ParseNode(source, document, app.Children[0].Children[0]);
            Assert.Equal("JUMBF Description Box 'jumd'", description.Title);
            Assert.Equal("C2PA Manifest Store", FieldValue(description, "<TypeName>"));
            Assert.Equal("3 (Requestable | Label)", FieldValue(description, "Toggles"));
            Assert.Equal("c2pa\\0", FieldValue(description, "Label"));
            Assert.Equal(
                "63327061-0011-0010-8000-00aa00389b71",
                FieldValue(description, "Type"));
        }
    }

    [Fact]
    public void PlainLettersJpAreNotClaimedAsJpegXt()
    {
        // "JP" followed by bytes that do not frame a JUMBF box must stay unparsed.
        var payload = new List<byte>(Encoding.ASCII.GetBytes("JP")) { 0, 0, 0, 0, 0, 1 };
        payload.AddRange(Encoding.ASCII.GetBytes("hello world"));
        var file = SingleStream("body", BuildApp(0xEB, payload.ToArray()));

        var (document, source) = Parse(file, "not-jumbf.jpg");
        using (source)
        {
            var app = FindChild(document.Root, "APP11");
            Assert.Equal(NodeKind.Unparsed, app.Kind);
            Assert.Empty(app.Children);
        }
    }

    [Fact]
    public void ContinuationPacketStaysALeafWithItsFragment()
    {
        // Packet 1 opens the superbox; packet 2 repeats the same box header with more payload.
        var box = Jumbf();
        var file = SingleStream(
            "body",
            BuildApp(0xEB, JpegXt(box, sequence: 1)),
            BuildApp(0xEB, ContinueJpegXt(box, sequence: 2)));

        var (document, source) = Parse(file, "two-packets.jpg");
        using (source)
        {
            var markers = document.Root.Children.Where(static node => node.Name == "APP11").ToArray();
            Assert.Equal(2, markers.Length);
            Assert.Equal(NodeKind.Container, markers[0].Kind);
            Assert.Equal(NodeKind.Leaf, markers[1].Kind);
            Assert.Empty(markers[1].Children);

            var engine = new ParserEngine(ParserRegistry.CreateDefault());
            var continuation = engine.ParseNode(source, document, markers[1]);
            Assert.Equal("2", FieldValue(continuation, "Z"));
            Assert.Equal("jumb", FieldValue(continuation, "TBox"));
            Assert.NotNull(FieldValue(continuation, "<UnparsedLength>"));

            // The first packet's superbox necessarily extends past its packet; that is the normal
            // multi-packet case and must not be reported as a parse error.
            Assert.DoesNotContain(
                document.Diagnostics,
                static diagnostic => diagnostic.Code == DiagnosticCodes.TruncatedPayload);
            Assert.Empty(engine.ParseNode(source, document, markers[0]).Diagnostics);
        }
    }

    // ---- APPn MPF ---------------------------------------------------------------------------

    [Fact]
    public void MpfIndexListsEveryIndividualImage()
    {
        // Mirrors the real sample: 0100 version, two images, the first with a zero offset.
        var file = SingleStream("body", BuildApp(0xE2, MultiPictureIndex(primarySize: 1234, secondOffset: 4096, secondSize: 567)));
        var (document, source) = Parse(file, "mpf.jpg");
        using (source)
        {
            var engine = new ParserEngine(ParserRegistry.CreateDefault());
            var app = FindChild(document.Root, "APP2");
            Assert.Equal(NodeKind.Leaf, app.Kind);

            var result = engine.ParseNode(source, document, app);
            Assert.Empty(result.Diagnostics);
            Assert.Equal("MPF\\0", FieldValue(result, "Identifier"));
            Assert.Equal("Multi-Picture Format (CIPA DC-007)", FieldValue(result, "<ApplicationFormat>"));
            Assert.Equal("49 49 2A 00 (II, little-endian)", FieldValue(result, "MP Endian"));
            Assert.Equal("8", FieldValue(result, "Offset to First IFD"));
            Assert.Equal("0100", FieldValue(result, "MPFVersion"));
            Assert.Equal("2", FieldValue(result, "NumberOfImages"));
            Assert.Equal("2", FieldValue(result, "<MPEntryCount>"));
            Assert.Equal("0", FieldValue(result, "MPIndexIFD.NextIFDOffset"));

            Assert.Equal(
                "0x00030000 (JPEG, Baseline MP Primary Image)",
                FieldValue(result, "MPEntry[0].Individual Image Attribute"));
            Assert.Equal("1234", FieldValue(result, "MPEntry[0].Individual Image Size"));
            Assert.Equal("0", FieldValue(result, "MPEntry[0].Individual Image Data Offset"));

            Assert.Equal("0x00000000 (JPEG, Undefined)", FieldValue(result, "MPEntry[1].Individual Image Attribute"));
            Assert.Equal("567", FieldValue(result, "MPEntry[1].Individual Image Size"));
            Assert.Equal("4096", FieldValue(result, "MPEntry[1].Individual Image Data Offset"));

            // Offsets are relative to the MP Endian field, which starts four bytes into the payload.
            var endianStart = app.Range.Offset + 2 + 2 + 4;
            Assert.Equal((endianStart + 4096).ToString(System.Globalization.CultureInfo.InvariantCulture), FieldValue(result, "<MPEntry[1].AbsoluteImageOffset>"));
        }
    }

    [Fact]
    public void MpfInANonStandardAppNumberIsStillDispatched()
    {
        var file = SingleStream("body", BuildApp(0xE7, MultiPictureIndex(1, 100, 10)));
        var (document, source) = Parse(file, "mpf-app7.jpg");
        using (source)
        {
            var engine = new ParserEngine(ParserRegistry.CreateDefault());
            var result = engine.ParseNode(source, document, FindChild(document.Root, "APP7"));
            Assert.Equal("Multi-Picture Format (CIPA DC-007)", FieldValue(result, "<ApplicationFormat>"));
            Assert.Equal("2", FieldValue(result, "NumberOfImages"));
        }
    }

    [Fact]
    public void MpfEntryTableOutsideTheSegmentIsReported()
    {
        var payload = MultiPictureIndex(1, 100, 10);
        // Point the MPEntry value at an offset beyond the 65,535-byte segment limit. The entry is
        // fixed up by building the index with a second-offset byte pattern: BI is at a known offset.
        var mpEntry = MpEntryValueOffset(payload);
        Assert.True(mpEntry >= 0);
        BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(mpEntry, 4), 60_000);
        var file = SingleStream("body", BuildApp(0xE2, payload));

        var (document, source) = Parse(file, "mpf-broken.jpg");
        using (source)
        {
            var engine = new ParserEngine(ParserRegistry.CreateDefault());
            var result = engine.ParseNode(source, document, FindChild(document.Root, "APP2"));
            Assert.Contains(
                result.Diagnostics,
                static diagnostic => diagnostic.Code == DiagnosticCodes.TruncatedPayload);
        }
    }

    // ---- sample builders --------------------------------------------------------------------

    private static (ParseDocument Document, MemorySource Source) Parse(byte[] file, string name)
    {
        var source = new MemorySource(file);
        var engine = new ParserEngine(ParserRegistry.CreateDefault());
        return (engine.Parse(source, name), source);
    }

    private static FormatNode FindChild(FormatNode root, string name)
    {
        foreach (var child in root.Children)
        {
            if (child.Name == name)
            {
                return child;
            }
        }

        throw new InvalidOperationException($"No child named '{name}'.");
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

    private static int IndexOf(byte[] haystack, byte[] needle)
    {
        for (var index = 0; index + needle.Length <= haystack.Length; index++)
        {
            if (haystack.AsSpan(index, needle.Length).SequenceEqual(needle))
            {
                return index;
            }
        }

        return -1;
    }

    /// <summary>
    /// Offset of the MPEntry directory entry's value field: after <c>MPF\0</c>, the eight-byte MP
    /// header, the entry count and two 12-byte entries.
    /// </summary>
    private static int MpEntryValueOffset(byte[] payload)
    {
        _ = payload;
        return 4 + 8 + 2 + (2 * 12) + 8;
    }

    /// <summary>SOI + one COM segment + any extra markers + EOI: a stream that parses without diagnostics.</summary>
    private static byte[] SingleStream(string comment, params byte[][] extraMarkers)
    {
        var file = new List<byte>();
        file.AddRange([0xFF, 0xD8]);
        file.AddRange(BuildApp(0xFE, Encoding.ASCII.GetBytes(comment)));
        foreach (var marker in extraMarkers)
        {
            file.AddRange(marker);
        }

        file.AddRange([0xFF, 0xD9]);
        return file.ToArray();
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

    private static byte[] BuildApp(byte code, byte[] payload)
    {
        var segment = new List<byte>(payload.Length + 4);
        segment.Add(0xFF);
        segment.Add(code);
        var length = new byte[2];
        BinaryPrimitives.WriteUInt16BigEndian(length, checked((ushort)(payload.Length + 2)));
        segment.AddRange(length);
        segment.AddRange(payload);
        return segment.ToArray();
    }

    /// <summary>JUMBF type UUID shared by C2PA and JUMBF types.</summary>
    private static byte[] C2paStoreUuid() =>
    [
        (byte)'c', (byte)'2', (byte)'p', (byte)'a',
        0x00, 0x11, 0x00, 0x10, 0x80, 0x00, 0x00, 0xAA, 0x00, 0x38, 0x9B, 0x71,
    ];

    /// <summary>A superbox holding one description box: the minimum a C2PA store starts with.</summary>
    private static byte[] Jumbf()
    {
        var descriptionPayload = new List<byte>();
        descriptionPayload.AddRange(C2paStoreUuid());
        descriptionPayload.Add(0x03); // Requestable | Label
        descriptionPayload.AddRange(Encoding.ASCII.GetBytes("c2pa\0"));
        var description = Box("jumd", descriptionPayload.ToArray());
        return Box("jumb", description.ToArray()).ToArray();
    }

    private static byte[] JpegXt(byte[] box, ushort instance = 1, uint sequence = 1)
    {
        var payload = new List<byte>();
        payload.AddRange(Encoding.ASCII.GetBytes("JP"));
        payload.AddRange(BigEndian16(instance));
        payload.AddRange(BigEndian32(sequence));
        payload.AddRange(box);
        return payload.ToArray();
    }

    private static byte[] ContinueJpegXt(byte[] box, ushort instance = 1, uint sequence = 2)
    {
        var payload = new List<byte>();
        payload.AddRange(Encoding.ASCII.GetBytes("JP"));
        payload.AddRange(BigEndian16(instance));
        payload.AddRange(BigEndian32(sequence));
        payload.AddRange(box.AsSpan(0, 16).ToArray());
        payload.AddRange([0xDE, 0xAD, 0xBE, 0xEF]);
        return payload.ToArray();
    }

    private static List<byte> Box(string type, params byte[][] payloads)
    {
        var payload = new List<byte>();
        foreach (var part in payloads)
        {
            payload.AddRange(part);
        }

        var box = new List<byte>(payload.Count + 8);
        var size = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(size, checked((uint)(payload.Count + 8)));
        box.AddRange(size);
        box.AddRange(Encoding.Latin1.GetBytes(type));
        box.AddRange(payload);
        return box;
    }

    private static byte[] BigEndian16(ushort value)
    {
        var bytes = new byte[2];
        BinaryPrimitives.WriteUInt16BigEndian(bytes, value);
        return bytes;
    }

    private static byte[] BigEndian32(uint value)
    {
        var bytes = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, value);
        return bytes;
    }

    /// <summary>
    /// Little-endian MPF body after the identifier: MP header, then an MP Index IFD with
    /// MPFVersion, NumberOfImages and a two-entry MP Entry table.
    /// </summary>
    private static byte[] MultiPictureIndex(uint primarySize, uint secondOffset, uint secondSize)
    {
        // MP header: byte order, magic, offset to the first IFD relative to the byte-order field.
        var payload = new List<byte>();
        payload.AddRange("II*\0"u8.ToArray());
        payload.AddRange(Le32(8));

        const int entries = 3;
        var ifdSize = 2 + (entries * 12) + 4;
        var tableOffset = 8 + ifdSize;

        payload.AddRange(Le16((ushort)entries));
        payload.AddRange(Entry(0xB000, 7, 4, Encoding.ASCII.GetBytes("0100")));
        payload.AddRange(Entry(0xB001, 4, 1, Le32(2)));
        payload.AddRange(Entry(0xB002, 7, 32, Le32((uint)tableOffset)));
        payload.AddRange(Le32(0)); // Next IFD Offset

        payload.AddRange(Le32(0x00030000)); // Baseline MP Primary Image
        payload.AddRange(Le32(primarySize));
        payload.AddRange(Le32(0)); // The first individual image is the file itself.
        payload.AddRange(Le16(0));
        payload.AddRange(Le16(0));
        payload.AddRange(Le32(0)); // Undefined type
        payload.AddRange(Le32(secondSize));
        payload.AddRange(Le32(secondOffset));
        payload.AddRange(Le16(0));
        payload.AddRange(Le16(0));

        // The identifier is what the dispatcher reads first.
        var body = new List<byte>(payload.Count + 4);
        body.AddRange(Encoding.ASCII.GetBytes("MPF\0"));
        body.AddRange(payload);
        return body.ToArray();
    }

    /// <summary>One 12-byte IFD entry; values of four bytes or fewer are stored inline.</summary>
    private static byte[] Entry(ushort tag, ushort type, uint count, byte[] value)
    {
        var entry = new List<byte>(12);
        entry.AddRange(Le16(tag));
        entry.AddRange(Le16(type));
        entry.AddRange(Le32(count));
        var inline = new byte[4];
        value.AsSpan(0, Math.Min(4, value.Length)).CopyTo(inline);
        entry.AddRange(inline);
        return entry.ToArray();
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
}
