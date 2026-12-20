using System.Buffers.Binary;
using System.Text;
using UniversalParser.Core.Binary;
using UniversalParser.Core.Formats.Png;
using UniversalParser.Core.Model;
using UniversalParser.Core.Parsing;
using UniversalParser.Core.Validation;

namespace UniversalParser.Tests.Formats;

/// <summary>
/// Regression coverage for the PNG <c>caBX</c> C2PA manifest store: JUMBF box framing, description
/// box toggles, and the bounded CBOR summary. The samples are constructed in memory so the test
/// never depends on <c>fixtures/</c>.
/// </summary>
public sealed class PngCaBxTests
{
    /// <summary>C2PA manifest store UUID prefix used by every C2PA JUMBF type.</summary>
    private static readonly byte[] C2PaUuid =
        [0x63, 0x32, 0x70, 0x61, 0x00, 0x11, 0x00, 0x10, 0x80, 0x00, 0x00, 0xAA, 0x00, 0x38, 0x9B, 0x71];

    [Fact]
    public void CaBxChunkBecomesAContainerWithJumbfChildren()
    {
        var jumbf = BuildManifestStore();
        using var source = new MemorySource(BuildPng(jumbf));
        var engine = new ParserEngine(ParserRegistry.CreateDefault());
        var document = engine.Parse(source, "cabx.png");

        Assert.Equal("png", document.Parser.Id);
        Assert.Empty(NodeTreeValidator.Validate(document.Root, source.Length));

        var cabx = Assert.Single(document.Root.Children, static child => child.Name == "caBX");
        Assert.Equal(NodeKind.Container, cabx.Kind);
        var superbox = Assert.Single(cabx.Children);
        Assert.Equal("jumb", superbox.Name);

        var chunk = engine.ParseNode(source, document, cabx);
        Assert.Contains(chunk.Fields, static field => field.Key == "<JumbfBoxCount>" && field.Value == "1");
        Assert.Contains(chunk.Fields, static field => field.Key == "<DescriptionBoxCount>" && field.Value == "1");

        var description = Assert.Single(superbox.Children, static child => child.Name == "jumd");
        var fields = engine.ParseNode(source, document, description).Fields;
        Assert.Contains(fields, static field => field.Key == "Type" && field.Value.StartsWith("63327061-", StringComparison.Ordinal));
        Assert.Contains(fields, static field => field.Key == "<TypeName>" && field.Value == "C2PA Manifest Store");
        Assert.Contains(fields, static field => field.Key == "Toggles" && field.Value == "3 (Requestable | Label)");
        Assert.Contains(fields, static field => field.Key == "Label" && field.Value == "c2pa\\0");
        Assert.DoesNotContain(fields, static field => field.Kind == FieldKind.Note);
    }

    [Fact]
    public void CborContentIsSummarizedWithoutClaimingC2paSemantics()
    {
        var jumbf = BuildManifestStore();
        using var source = new MemorySource(BuildPng(jumbf));
        var engine = new ParserEngine(ParserRegistry.CreateDefault());
        var document = engine.Parse(source, "cabx.png");
        var superbox = Assert.Single(Assert.Single(document.Root.Children, static child => child.Name == "caBX").Children);
        var cbor = Assert.Single(superbox.Children, static child => child.Name == "cbor");

        var fields = engine.ParseNode(source, document, cbor).Fields;

        Assert.Contains(fields, static field => field.Key == "LBox");
        Assert.Contains(fields, static field => field.Key == "<PayloadLength>");
        Assert.Contains(fields, static field => field.Key == "<CBOR:tools[0].name>" && field.Value == "ChatGPT");
        Assert.Contains(fields, static field => field.Key == "<CBOR:tools[0].version>" && field.Value == "gpt-image");
        Assert.Contains(fields, static field => field.Key == "<CBOR:allActionsIncluded>" && field.Value == "20 (false)");
        Assert.DoesNotContain(fields, static field => field.Key.Contains("Claim", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void ImageDataAndFrameDataCarryNoUndecodedNote()
    {
        var png = BuildPng(BuildManifestStore());
        using var source = new MemorySource(png);
        var engine = new ParserEngine(ParserRegistry.CreateDefault());
        var document = engine.Parse(source, "cabx.png");

        var idat = Assert.Single(document.Root.Children, static child => child.Name.Contains("IDAT", StringComparison.Ordinal));
        var fields = engine.ParseNode(source, document, idat).Fields;

        Assert.Contains(fields, static field => field.Key == "<PayloadLength>");
        Assert.DoesNotContain(fields, static field => field.Kind == FieldKind.Note);
    }

    [Fact]
    public void UnknownCabxBoxKeepsAnExplicitUnparsedLength()
    {
        // A box whose type is not part of JUMBF/C2PA: the payload really is unidentified data.
        var payload = new byte[12];
        payload[0] = 0xAA;
        var unknown = BuildBox("zzzz", payload, 24);
        var jumbf = BuildBox("jumb", Concat(unknown, BuildDescriptionBox(C2PaUuid, "c2pa")), 8);

        using var source = new MemorySource(BuildPng(jumbf));
        var engine = new ParserEngine(ParserRegistry.CreateDefault());
        var document = engine.Parse(source, "cabx.png");
        var superbox = Assert.Single(Assert.Single(document.Root.Children, static child => child.Name == "caBX").Children);
        var box = Assert.Single(superbox.Children, static child => child.Name == "zzzz");
        Assert.Equal(NodeKind.Unparsed, box.Kind);

        var fields = engine.ParseNode(source, document, box).Fields;
        Assert.Contains(fields, static field => field.Key == "<UnparsedLength>");
        Assert.Contains(fields, static field => field.Kind == FieldKind.Note);
    }

    private static byte[] BuildManifestStore()
    {
        var cbor = BuildCborAssertion();
        var content = BuildBox("cbor", cbor, 8);
        var description = BuildDescriptionBox(C2PaUuid, "c2pa");
        return BuildBox("jumb", Concat(description, content), 8);
    }

    /// <summary>
    /// Encodes <c>{"tools":[{"name":"ChatGPT","version":"gpt-image"}],"allActionsIncluded":false}</c>.
    /// </summary>
    private static byte[] BuildCborAssertion()
    {
        using var stream = new MemoryStream();
        stream.WriteByte(0xA2);
        WriteCborText(stream, "tools");
        stream.WriteByte(0x81);
        stream.WriteByte(0xA2);
        WriteCborText(stream, "name");
        WriteCborText(stream, "ChatGPT");
        WriteCborText(stream, "version");
        WriteCborText(stream, "gpt-image");
        WriteCborText(stream, "allActionsIncluded");
        stream.WriteByte(0xF4);
        return stream.ToArray();
    }

    private static void WriteCborText(Stream stream, string value)
    {
        var bytes = Encoding.UTF8.GetBytes(value);
        Assert.InRange(bytes.Length, 1, 23);
        stream.WriteByte((byte)(0x60 | bytes.Length));
        stream.Write(bytes);
    }

    private static byte[] BuildDescriptionBox(byte[] uuid, string label)
    {
        var labelBytes = Encoding.UTF8.GetBytes(label);
        var payload = new byte[16 + 1 + labelBytes.Length + 1];
        uuid.CopyTo(payload, 0);
        payload[16] = 0x03;
        labelBytes.CopyTo(payload, 17);
        return BuildBox("jumd", payload, 8);
    }

    private static byte[] BuildBox(string type, byte[] payload, int headerLength)
    {
        var typeBytes = Encoding.ASCII.GetBytes(type);
        var total = headerLength + payload.Length;
        var box = new byte[total];
        if (headerLength == 8)
        {
            BinaryPrimitives.WriteUInt32BigEndian(box, (uint)total);
            typeBytes.CopyTo(box, 4);
        }
        else
        {
            BinaryPrimitives.WriteUInt32BigEndian(box, 1);
            typeBytes.CopyTo(box, 4);
            BinaryPrimitives.WriteUInt64BigEndian(box.AsSpan(8), (ulong)total);
        }

        payload.CopyTo(box, headerLength);
        return box;
    }

    private static byte[] BuildPng(byte[] jumbf)
    {
        using var file = new MemoryStream();
        file.Write(PngConstants.Signature);

        var header = new byte[13];
        BinaryPrimitives.WriteUInt32BigEndian(header, 1);
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(4), 1);
        header[8] = 8;
        WriteChunk(file, "IHDR", header);

        WriteChunk(file, "caBX", jumbf);

        // A single deflated empty scanline is enough: IDAT bytes are never inspected.
        WriteChunk(file, "IDAT", [0x78, 0x9C, 0x62, 0x00, 0x00, 0x00, 0x02, 0x00, 0x01]);
        WriteChunk(file, "IEND", []);
        return file.ToArray();
    }

    private static void WriteChunk(Stream stream, string type, byte[] data)
    {
        Span<byte> length = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(length, (uint)data.Length);
        stream.Write(length);

        var typeBytes = Encoding.ASCII.GetBytes(type);
        stream.Write(typeBytes);
        stream.Write(data);

        var crcInput = new byte[typeBytes.Length + data.Length];
        typeBytes.CopyTo(crcInput, 0);
        data.CopyTo(crcInput, typeBytes.Length);
        using var crcSource = new MemorySource(crcInput);
        var crc = PngCrc32.Compute(crcSource, 0, crcInput.Length, CancellationToken.None);
        Span<byte> crcBytes = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(crcBytes, crc);
        stream.Write(crcBytes);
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

