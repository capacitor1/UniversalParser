using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using UniversalParser.Core.Binary;
using UniversalParser.Core.Model;
using UniversalParser.Core.Parsing;
using UniversalParser.Core.Validation;

namespace UniversalParser.Tests.Formats;

/// <summary>
/// GIF87a/GIF89a coverage: flat block nodes, color tables, multi-sub-block image data framing,
/// extensions and explicit truncated/unknown/trailing ranges. Samples are built in memory.
/// </summary>
public sealed class GifParserTests
{
    [Fact]
    public void GifFlatBlocksAndImageSubBlocksParse()
    {
        var globalColorTable = new byte[] { 0xFF, 0x00, 0x00, 0x00, 0xFF, 0x00 };
        var localColorTable = new byte[] { 0x00, 0x00, 0xFF, 0xFF, 0xFF, 0xFF };
        var file = BuildGif(
            "GIF89a",
            width: 10,
            height: 20,
            globalColorTable,
            GraphicControlExtension(packed: 0x05, delayTime: 10, transparentIndex: 1),
            ApplicationExtension("NETSCAPE"u8.ToArray(), "2.0"u8.ToArray(), [1, 3, 0]),
            ImageDescriptor(1, 2, 3, 4, localColorTable),
            ImageData(2, [1, 2, 3], [4, 5]),
            Extension(0xFE, "caf"u8.ToArray(), [0xC3, 0xA9]),
            [0x3B]);
        using var source = new MemorySource(file);
        var engine = new ParserEngine(ParserRegistry.CreateDefault());
        var document = engine.Parse(source, "sample.gif");

        Assert.Equal("gif", document.Parser.Id);
        Assert.Equal("Graphics Interchange Format (GIF)", document.Root.Name);
        Assert.Empty(document.Diagnostics);
        Assert.Empty(NodeTreeValidator.Validate(document.Root, source.Length, requirePayloadCoverage: true));
        Assert.Equal(
            [
                "Header",
                "LogicalScreenDescriptor",
                "GlobalColorTable",
                "GraphicControlExtension",
                "ApplicationExtension",
                "ImageDescriptor",
                "LocalColorTable",
                "ImageData",
                "CommentExtension",
                "Trailer",
            ],
            document.Root.Children.Select(static node => node.Name));

        var headerResult = engine.ParseNode(source, document, document.Root.Children[0]);
        Assert.Equal("Header 'GIF89a'", headerResult.Title);
        Assert.Equal("yes", FieldValue(headerResult, "<Valid>"));
        Assert.Empty(headerResult.Diagnostics);

        var screenResult = engine.ParseNode(source, document, document.Root.Children[1]);
        Assert.Equal("LogicalScreenDescriptor", screenResult.Title);
        Assert.Equal("10", FieldValue(screenResult, "Logical Screen Width"));
        Assert.Equal("20", FieldValue(screenResult, "Logical Screen Height"));
        Assert.Contains("GCT=yes", FieldValue(screenResult, "Packed Fields"), StringComparison.Ordinal);
        Assert.Equal("0", FieldValue(screenResult, "Background Color Index"));
        Assert.Equal("0", FieldValue(screenResult, "Pixel Aspect Ratio"));

        var gctResult = engine.ParseNode(source, document, document.Root.Children[2]);
        Assert.Equal("GlobalColorTable", gctResult.Title);
        Assert.Equal("2", FieldValue(gctResult, "<EntryCount>"));
        Assert.Equal("255", FieldValue(gctResult, "Entry[0].Red"));
        Assert.Equal("0", FieldValue(gctResult, "Entry[0].Green"));
        Assert.Equal("0", FieldValue(gctResult, "Entry[0].Blue"));
        Assert.Equal("#FF0000", FieldValue(gctResult, "<Entry[0].Color>"));
        Assert.Equal("#00FF00", FieldValue(gctResult, "<Entry[1].Color>"));

        var gceResult = engine.ParseNode(source, document, document.Root.Children[3]);
        Assert.Equal("GraphicControlExtension '0xF9'", gceResult.Title);
        Assert.Contains("disposal=1", FieldValue(gceResult, "Packed Fields"), StringComparison.Ordinal);
        Assert.Contains("transparent=yes", FieldValue(gceResult, "Packed Fields"), StringComparison.Ordinal);
        Assert.Equal("10", FieldValue(gceResult, "Delay Time"));
        Assert.Equal("1", FieldValue(gceResult, "Transparent Color Index"));

        var appResult = engine.ParseNode(source, document, document.Root.Children[4]);
        Assert.Equal("ApplicationExtension '0xFF'", appResult.Title);
        Assert.Equal("NETSCAPE", FieldValue(appResult, "Identifier"));
        Assert.Equal("2.0", FieldValue(appResult, "Authentication Code"));
        Assert.Equal("3", FieldValue(appResult, "Loop Count"));

        var descriptorResult = engine.ParseNode(source, document, document.Root.Children[5]);
        Assert.Equal("ImageDescriptor", descriptorResult.Title);
        Assert.Equal("1", FieldValue(descriptorResult, "Image Left Position"));
        Assert.Equal("2", FieldValue(descriptorResult, "Image Top Position"));
        Assert.Equal("3", FieldValue(descriptorResult, "Image Width"));
        Assert.Equal("4", FieldValue(descriptorResult, "Image Height"));
        Assert.Contains("LCT=yes", FieldValue(descriptorResult, "Packed Fields"), StringComparison.Ordinal);

        var lctResult = engine.ParseNode(source, document, document.Root.Children[6]);
        Assert.Equal("LocalColorTable", lctResult.Title);
        Assert.Equal("2", FieldValue(lctResult, "<EntryCount>"));
        Assert.Equal("#0000FF", FieldValue(lctResult, "<Entry[0].Color>"));

        var imageDataResult = engine.ParseNode(source, document, document.Root.Children[7]);
        Assert.Equal("ImageData", imageDataResult.Title);
        Assert.Equal("2", FieldValue(imageDataResult, "LZW Minimum Code Size"));
        Assert.Equal("2", FieldValue(imageDataResult, "<SubBlockCount>"));
        Assert.Equal("5", FieldValue(imageDataResult, "<CompressedDataLength>"));
        Assert.Empty(imageDataResult.Diagnostics);

        var commentResult = engine.ParseNode(source, document, document.Root.Children[8]);
        Assert.Equal("CommentExtension '0xFE'", commentResult.Title);
        Assert.Equal("café", FieldValue(commentResult, "Comment"));
        Assert.Equal("5", FieldValue(commentResult, "<TextByteLength>"));
        Assert.Equal("2", FieldValue(commentResult, "<SubBlockCount>"));
        Assert.Equal("5", FieldValue(commentResult, "<DataLength>"));
        Assert.Empty(commentResult.Diagnostics);

        var trailerResult = engine.ParseNode(source, document, document.Root.Children[9]);
        Assert.Equal("Trailer '0x3B'", trailerResult.Title);
        Assert.Equal("yes", FieldValue(trailerResult, "<Valid>"));

        var rootResult = engine.ParseNode(source, document, document.Root);
        Assert.Equal("1", FieldValue(rootResult, "<ImageCount>"));
        Assert.Equal("3", FieldValue(rootResult, "<ExtensionCount>"));
        Assert.Equal("10", FieldValue(rootResult, "<ImageWidth>"));
        Assert.Equal("20", FieldValue(rootResult, "<ImageHeight>"));

        using var limitedSource = new MemorySource(file);
        var limitedDocument = engine.Parse(
            limitedSource,
            "limited.gif",
            limits: new ParseLimits { MaxStringBytes = 3 });
        var limitedCommentNode = Assert.Single(limitedDocument.Root.Children, static node => node.Name == "CommentExtension");
        var limitedComment = engine.ParseNode(limitedSource, limitedDocument, limitedCommentNode);
        Assert.Equal("caf", FieldValue(limitedComment, "Comment"));
        Assert.Equal("5", FieldValue(limitedComment, "<TextByteLength>"));
        Assert.Contains(limitedComment.Diagnostics, static diagnostic => diagnostic.Code == DiagnosticCodes.LimitString);
    }

    [Fact]
    public void Gif87aWithoutColorTablesWorks()
    {
        var file = BuildGif(
            "GIF87a",
            width: 1,
            height: 1,
            globalColorTable: null,
            ImageDescriptor(0, 0, 1, 1, null),
            ImageData(2, [0]),
            [0x3B]);
        using var source = new MemorySource(file);
        var engine = new ParserEngine(ParserRegistry.CreateDefault());
        var document = engine.Parse(source, "gif87a.gif");

        Assert.Equal("gif", document.Parser.Id);
        Assert.Empty(document.Diagnostics);
        Assert.Empty(NodeTreeValidator.Validate(document.Root, source.Length, requirePayloadCoverage: true));
        Assert.Equal(
            ["Header", "LogicalScreenDescriptor", "ImageDescriptor", "ImageData", "Trailer"],
            document.Root.Children.Select(static node => node.Name));
        var headerResult = engine.ParseNode(source, document, document.Root.Children[0]);
        Assert.Equal("Header 'GIF87a'", headerResult.Title);
        var imageDataResult = engine.ParseNode(source, document, document.Root.Children[3]);
        Assert.Equal("1", FieldValue(imageDataResult, "<SubBlockCount>"));
        Assert.Equal("1", FieldValue(imageDataResult, "<CompressedDataLength>"));
    }

    [Fact]
    public void GifProbeAcceptsVersionsAndRejectsOthers()
    {
        var registry = ParserRegistry.CreateDefault();
        using (var source = new MemorySource(BuildGif("GIF89a", 1, 1, null, [0x3B])))
        {
            var detection = registry.Detect(source, ParseLimits.Default);
            Assert.Equal("gif", detection.Parser.Id);
            Assert.Equal(ProbeConfidence.Strong, detection.Probe.Confidence);
        }

        using (var source = new MemorySource(BuildGif("GIF87a", 1, 1, null, [0x3B])))
        {
            var detection = registry.Detect(source, ParseLimits.Default);
            Assert.Equal("gif", detection.Parser.Id);
            Assert.Equal(ProbeConfidence.Strong, detection.Probe.Confidence);
        }

        using (var source = new MemorySource(Encoding.ASCII.GetBytes("GIF8")))
        {
            var detection = registry.Detect(source, ParseLimits.Default);
            Assert.Equal("gif", detection.Parser.Id);
            Assert.Equal(ProbeConfidence.Weak, detection.Probe.Confidence);
        }

        using (var source = new MemorySource(Encoding.ASCII.GetBytes("GIF88a")))
        {
            var detection = registry.Detect(source, ParseLimits.Default);
            Assert.NotEqual("gif", detection.Parser.Id);
        }

        using (var source = new MemorySource(Encoding.ASCII.GetBytes("RIFF\x04\x00\x00\x00WAVE")))
        {
            var detection = registry.Detect(source, ParseLimits.Default);
            Assert.NotEqual("gif", detection.Parser.Id);
        }
    }

    [Fact]
    public void GifTruncatedStructuresStayExplicit()
    {
        var engine = new ParserEngine(ParserRegistry.CreateDefault());
        using (var source = new MemorySource(Encoding.ASCII.GetBytes("GIF8")))
        {
            var document = engine.Parse(source, "short-header.gif");
            Assert.Contains(document.Diagnostics, static diagnostic => diagnostic.Code == DiagnosticCodes.TruncatedHeader);
            Assert.Empty(NodeTreeValidator.Validate(document.Root, source.Length, requirePayloadCoverage: true));
            var header = Assert.Single(document.Root.Children);
            Assert.Equal("Header", header.Name);
            Assert.Equal(4, header.Range.Length);
        }

        using (var source = new MemorySource(Encoding.ASCII.GetBytes("GIF89a")))
        {
            var document = engine.Parse(source, "header-only.gif");
            Assert.Contains(document.Diagnostics, static diagnostic => diagnostic.Code == DiagnosticCodes.TruncatedHeader);
            Assert.Empty(NodeTreeValidator.Validate(document.Root, source.Length, requirePayloadCoverage: true));
            Assert.Equal("Header", Assert.Single(document.Root.Children).Name);
        }

        var truncatedTable = new List<byte>();
        truncatedTable.AddRange(Encoding.ASCII.GetBytes("GIF89a"));
        truncatedTable.AddRange(Le16(4));
        truncatedTable.AddRange(Le16(4));
        truncatedTable.Add(0x81);
        truncatedTable.Add(0);
        truncatedTable.Add(0);
        truncatedTable.AddRange([0xFF, 0x00, 0x00, 0x00, 0xFF]);
        using (var source = new MemorySource(truncatedTable.ToArray()))
        {
            var document = engine.Parse(source, "truncated-gct.gif");
            Assert.Contains(document.Diagnostics, static diagnostic => diagnostic.Code == DiagnosticCodes.TruncatedPayload);
            Assert.Contains(document.Diagnostics, static diagnostic => diagnostic.Code == DiagnosticCodes.TruncatedChild);
            Assert.Empty(NodeTreeValidator.Validate(document.Root, source.Length, requirePayloadCoverage: true));
            var gct = Assert.Single(document.Root.Children, static node => node.Name == "GlobalColorTable");
            Assert.Equal(5, gct.Range.Length);
            var gctResult = engine.ParseNode(source, document, gct);
            Assert.Contains(gctResult.Diagnostics, static diagnostic => diagnostic.Code == DiagnosticCodes.InvalidLength);
        }

        var truncatedImage = new List<byte>();
        truncatedImage.AddRange(Encoding.ASCII.GetBytes("GIF89a"));
        truncatedImage.AddRange(Le16(1));
        truncatedImage.AddRange(Le16(1));
        truncatedImage.Add(0x70);
        truncatedImage.Add(0);
        truncatedImage.Add(0);
        truncatedImage.AddRange(ImageDescriptor(0, 0, 1, 1, null));
        truncatedImage.AddRange([0x02, 0x05, 0x01, 0x02]);
        using (var source = new MemorySource(truncatedImage.ToArray()))
        {
            var document = engine.Parse(source, "truncated-image.gif");
            Assert.Contains(document.Diagnostics, static diagnostic => diagnostic.Code == DiagnosticCodes.TruncatedPayload);
            Assert.Contains(document.Diagnostics, static diagnostic => diagnostic.Code == DiagnosticCodes.TruncatedChild);
            Assert.Empty(NodeTreeValidator.Validate(document.Root, source.Length, requirePayloadCoverage: true));
            var imageData = Assert.Single(document.Root.Children, static node => node.Name == "ImageData");
            Assert.Equal(4, imageData.Range.Length);
            var imageDataResult = engine.ParseNode(source, document, imageData);
            Assert.Equal("1", FieldValue(imageDataResult, "<SubBlockCount>"));
            Assert.Equal("2", FieldValue(imageDataResult, "<CompressedDataLength>"));
            Assert.Contains(imageDataResult.Diagnostics, static diagnostic => diagnostic.Code == DiagnosticCodes.TruncatedPayload);
        }

        var missingTrailer = BuildGif(
            "GIF89a",
            1,
            1,
            null,
            ImageDescriptor(0, 0, 1, 1, null),
            ImageData(2, [0]));
        using (var source = new MemorySource(missingTrailer))
        {
            var document = engine.Parse(source, "missing-trailer.gif");
            Assert.Contains(document.Diagnostics, static diagnostic => diagnostic.Code == DiagnosticCodes.TruncatedChild);
            Assert.Empty(NodeTreeValidator.Validate(document.Root, source.Length, requirePayloadCoverage: true));
            Assert.DoesNotContain(document.Root.Children, static node => node.Name == "Trailer");
        }
    }

    [Fact]
    public void GifUnknownExtensionUnknownBlockAndTrailingDataStayExplicit()
    {
        var engine = new ParserEngine(ParserRegistry.CreateDefault());
        var unknownExtension = BuildGif(
            "GIF89a",
            1,
            1,
            null,
            Extension(0x77, [1, 2]),
            [0x3B]);
        using (var source = new MemorySource(unknownExtension))
        {
            var document = engine.Parse(source, "unknown-extension.gif");
            Assert.Empty(document.Diagnostics);
            Assert.Empty(NodeTreeValidator.Validate(document.Root, source.Length, requirePayloadCoverage: true));
            var extension = Assert.Single(document.Root.Children, static node => node.Name == "UnknownExtension");
            Assert.Equal(NodeKind.Unparsed, extension.Kind);
            var result = engine.ParseNode(source, document, extension);
            Assert.Equal("UnknownExtension '0x77'", result.Title);
            Assert.Equal("1", FieldValue(result, "<SubBlockCount>"));
            Assert.Equal("2", FieldValue(result, "<DataLength>"));
            Assert.Equal(extension.Range.Length.ToString(CultureInfo.InvariantCulture), FieldValue(result, "<PayloadLength>"));
            Assert.Contains(result.Diagnostics, static diagnostic => diagnostic.Code == DiagnosticCodes.UnparsedPayload);
        }

        var trailing = BuildGif("GIF89a", 1, 1, null, [0x3B]).Concat(new byte[] { 0xAA, 0xBB }).ToArray();
        using (var source = new MemorySource(trailing))
        {
            var document = engine.Parse(source, "trailing.gif");
            Assert.Contains(document.Diagnostics, static diagnostic => diagnostic.Code == DiagnosticCodes.TrailingData);
            Assert.Empty(NodeTreeValidator.Validate(document.Root, source.Length, requirePayloadCoverage: true));
            var trailingNode = Assert.Single(document.Root.Children, static node => node.Name == "<trailing data>");
            Assert.Equal(2, trailingNode.Range.Length);
        }

        var unknownBlock = BuildGif("GIF89a", 1, 1, null).Concat(new byte[] { 0x99, 0x01, 0x02 }).ToArray();
        using (var source = new MemorySource(unknownBlock))
        {
            var document = engine.Parse(source, "unknown-block.gif");
            Assert.Contains(document.Diagnostics, static diagnostic => diagnostic.Code == DiagnosticCodes.InvalidSignature);
            Assert.Contains(document.Diagnostics, static diagnostic => diagnostic.Code == DiagnosticCodes.TruncatedChild);
            Assert.Empty(NodeTreeValidator.Validate(document.Root, source.Length, requirePayloadCoverage: true));
            var unparsed = Assert.Single(document.Root.Children, static node => node.Name == "<unparsed data>");
            Assert.Equal(3, unparsed.Range.Length);
        }

        var zeroFill = BuildGif("GIF89a", 1, 1, null).Concat(new byte[8]).ToArray();
        using (var source = new MemorySource(zeroFill))
        {
            var document = engine.Parse(source, "zero-fill.gif");
            Assert.Contains(document.Diagnostics, static diagnostic => diagnostic.Code == DiagnosticCodes.InvalidLength);
            Assert.Empty(NodeTreeValidator.Validate(document.Root, source.Length, requirePayloadCoverage: true));
            var fill = Assert.Single(document.Root.Children, static node => node.Name == "<zero fill>");
            Assert.Equal(8, fill.Range.Length);
        }
    }

    private static byte[] BuildGif(
        string version,
        ushort width,
        ushort height,
        byte[]? globalColorTable,
        params byte[][] blocks)
    {
        var file = new List<byte>();
        file.AddRange(Encoding.ASCII.GetBytes(version));
        file.AddRange(Le16(width));
        file.AddRange(Le16(height));
        var packed = (byte)(0x70 | (globalColorTable is not null ? 0x80 : 0) | SizeCode(globalColorTable is null ? 0 : globalColorTable.Length / 3));
        file.Add(packed);
        file.Add(0);
        file.Add(0);
        if (globalColorTable is not null)
        {
            file.AddRange(globalColorTable);
        }

        foreach (var block in blocks)
        {
            file.AddRange(block);
        }

        return file.ToArray();
    }

    private static byte[] ImageDescriptor(ushort left, ushort top, ushort width, ushort height, byte[]? localColorTable)
    {
        var descriptor = new List<byte> { 0x2C };
        descriptor.AddRange(Le16(left));
        descriptor.AddRange(Le16(top));
        descriptor.AddRange(Le16(width));
        descriptor.AddRange(Le16(height));
        descriptor.Add((byte)((localColorTable is not null ? 0x80 : 0) | SizeCode(localColorTable is null ? 0 : localColorTable.Length / 3)));
        if (localColorTable is not null)
        {
            descriptor.AddRange(localColorTable);
        }

        return descriptor.ToArray();
    }

    private static byte[] ImageData(byte minimumCodeSize, params byte[][] subBlocks)
    {
        var data = new List<byte> { minimumCodeSize };
        foreach (var subBlock in subBlocks)
        {
            data.Add((byte)subBlock.Length);
            data.AddRange(subBlock);
        }

        data.Add(0);
        return data.ToArray();
    }

    private static byte[] Extension(byte label, params byte[][] subBlocks)
    {
        var data = new List<byte> { 0x21, label };
        foreach (var subBlock in subBlocks)
        {
            data.Add((byte)subBlock.Length);
            data.AddRange(subBlock);
        }

        data.Add(0);
        return data.ToArray();
    }

    private static byte[] GraphicControlExtension(byte packed, ushort delayTime, byte transparentIndex)
    {
        var data = new List<byte> { 0x21, 0xF9, 0x04, packed };
        data.AddRange(Le16(delayTime));
        data.Add(transparentIndex);
        data.Add(0);
        return data.ToArray();
    }

    private static byte[] ApplicationExtension(byte[] identifier, byte[] authenticationCode, byte[] applicationData)
    {
        var data = new List<byte> { 0x21, 0xFF, 0x0B };
        data.AddRange(identifier);
        data.AddRange(authenticationCode);
        data.Add((byte)applicationData.Length);
        data.AddRange(applicationData);
        data.Add(0);
        return data.ToArray();
    }

    private static byte SizeCode(int entries)
    {
        var code = 0;
        while ((1 << (code + 1)) < entries)
        {
            code++;
        }

        return (byte)code;
    }

    private static byte[] Le16(ushort value)
    {
        var bytes = new byte[2];
        BinaryPrimitives.WriteUInt16LittleEndian(bytes, value);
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
