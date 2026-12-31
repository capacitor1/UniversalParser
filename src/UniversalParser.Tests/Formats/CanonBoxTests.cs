using System.Buffers.Binary;
using System.Text;
using UniversalParser.Core.Binary;
using UniversalParser.Core.Model;
using UniversalParser.Core.Parsing;
using UniversalParser.Core.Validation;

namespace UniversalParser.Tests.Formats;

/// <summary>
/// Canon camera private udta boxes (CNCV, CNDM, CNTH/CNDA) in QuickTime MOV files. The CNTH
/// thumbnail is a full JPEG stream with Exif, parsed through the shared JPEG/Exif code.
/// </summary>
public sealed class CanonBoxTests
{
    [Fact]
    public void CanonUdtaBoxesParseVersionMarkerAndThumbnailExif()
    {
        var jpeg = JpegWithExifModel("TestCam");
        var file = Box(
            "moov",
            Box(
                "udta",
                Box("CNCV", Encoding.ASCII.GetBytes("CanonAVC0010/02.00.00/00.00.00")),
                Box("CNDM", [0xFF, 0xD8, 0xFF, 0xD9]),
                Box("CNTH", Box("CNDA", jpeg), new byte[16], [1, 2, 3, 4, 5, 6, 7, 8])));

        var source = new MemorySource(file);
        using (source)
        {
            var engine = new ParserEngine(ParserRegistry.CreateDefault());
            var document = engine.Parse(source, "canon.mov");
            Assert.Equal("isobmff", document.Parser.Id);
            Assert.Empty(NodeTreeValidator.Validate(document.Root, source.Length, requirePayloadCoverage: true));

            var moov = FindChild(document.Root, "moov");
            var udta = FindChild(moov, "udta");
            Assert.Equal(["CNCV", "CNDM", "CNTH"], udta.Children.Select(static node => node.Name));

            var cncv = engine.ParseNode(source, document, FindChild(udta, "CNCV"));
            Assert.Empty(cncv.Diagnostics);
            Assert.Equal("(Canon)CompressorVersion 'CNCV'", cncv.Title);
            Assert.Equal("CanonAVC0010/02.00.00/00.00.00", FieldValue(cncv, "CompressorVersion"));

            var cndm = engine.ParseNode(source, document, FindChild(udta, "CNDM"));
            Assert.Empty(cndm.Diagnostics);
            Assert.Equal("FF D8 FF D9", FieldValue(cndm, "Data"));
            Assert.Equal("4", FieldValue(cndm, "<PayloadLength>"));

            var cnth = FindChild(udta, "CNTH");
            Assert.Equal(NodeKind.Container, cnth.Kind);
            Assert.Equal(["CNDA", "<padding>", "<unparsed data>"], cnth.Children.Select(static node => node.Name));
            Assert.Equal(16, cnth.Children[1].Range.Length);
            Assert.Equal(8, cnth.Children[2].Range.Length);
            Assert.Equal("(Canon)Thumbnail 'CNTH'", engine.ParseNode(source, document, cnth).Title);

            var cnda = FindChild(cnth, "CNDA");
            Assert.Equal(NodeKind.Container, cnda.Kind);
            Assert.Equal(["SOI", "APP1", "EOI"], cnda.Children.Select(static node => node.Name));
            var cndaResult = engine.ParseNode(source, document, cnda);
            Assert.Equal("(Canon)ThumbnailImage 'CNDA'", cndaResult.Title);
            Assert.Equal(jpeg.Length.ToString(System.Globalization.CultureInfo.InvariantCulture), FieldValue(cndaResult, "<JpegStreamLength>"));

            var app1 = engine.ParseNode(source, document, FindChild(cnda, "APP1"));
            Assert.Equal("Exif\\0", FieldValue(app1, "Identifier"));
            Assert.Equal("\"TestCam\"", FieldValue(app1, "IFD0.Model"));

            // The JPEG marker children belong to the ISOBMFF document tree and must still parse.
            Assert.DoesNotContain(document.Diagnostics, static diagnostic => diagnostic.Severity != DiagnosticSeverity.Note);
        }
    }

    private static byte[] JpegWithExifModel(string model)
    {
        var text = Encoding.ASCII.GetBytes(model + "\0");
        var tiff = new List<byte>();
        tiff.AddRange("II"u8.ToArray());
        tiff.Add(0x2A);
        tiff.Add(0x00);
        tiff.AddRange(Le32(8));
        tiff.AddRange(Le16(1));
        tiff.AddRange(Le16(0x0110));
        tiff.AddRange(Le16(2));
        tiff.AddRange(Le32((uint)text.Length));
        tiff.AddRange(Le32(26));
        tiff.AddRange(Le32(0));
        tiff.AddRange(text);

        var payload = new List<byte>();
        payload.AddRange("Exif\0\0"u8.ToArray());
        payload.AddRange(tiff);
        var app = new List<byte> { 0xFF, 0xE1 };
        var length = new byte[2];
        BinaryPrimitives.WriteUInt16BigEndian(length, checked((ushort)(payload.Count + 2)));
        app.AddRange(length);
        app.AddRange(payload);

        var jpeg = new List<byte> { 0xFF, 0xD8 };
        jpeg.AddRange(app);
        jpeg.AddRange([0xFF, 0xD9]);
        return jpeg.ToArray();
    }

    private static byte[] Box(string type, params byte[][] payloads)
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
        return box.ToArray();
    }

    private static FormatNode FindChild(FormatNode parent, string name)
    {
        foreach (var child in parent.Children)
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
