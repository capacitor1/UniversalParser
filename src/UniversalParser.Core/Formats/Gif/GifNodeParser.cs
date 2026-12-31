using System.Collections.Immutable;
using System.Globalization;
using UniversalParser.Core.Binary;
using UniversalParser.Core.Formatting;
using UniversalParser.Core.Model;
using UniversalParser.Core.Parsing;

namespace UniversalParser.Core.Formats.Gif;

/// <summary>
/// Re-reads GIF headers, color tables, image descriptors, image data framing and extensions on
/// demand. LZW compressed image data and extension payloads are never decoded.
/// </summary>
internal static class GifNodeParser
{
    public static NodeParseResult Parse(ParseContext context, FormatNode node)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(node);

        if (node.StableId == "gif-root")
        {
            return ParseRoot(context, node);
        }

        if (node.Name.StartsWith('<'))
        {
            return ParseSynthetic(node);
        }

        if (node.StableId == "gif:header")
        {
            return ParseHeader(context, node);
        }

        if (node.StableId == "gif:screen-descriptor")
        {
            return ParseScreenDescriptor(context, node);
        }

        if (node.StableId == "gif:global-color-table")
        {
            return ParseColorTable(context, node, "GlobalColorTable");
        }

        if (node.StableId == "gif:trailer")
        {
            return ParseTrailer(context, node);
        }

        if (node.StableId?.StartsWith("gif:image-descriptor:", StringComparison.Ordinal) == true)
        {
            return ParseImageDescriptor(context, node);
        }

        if (node.StableId?.StartsWith("gif:local-color-table:", StringComparison.Ordinal) == true)
        {
            return ParseColorTable(context, node, "LocalColorTable");
        }

        if (node.StableId?.StartsWith("gif:image-data:", StringComparison.Ordinal) == true)
        {
            return ParseImageData(context, node);
        }

        if (node.StableId?.StartsWith("gif:extension:", StringComparison.Ordinal) == true)
        {
            return ParseExtension(context, node);
        }

        return ParseSynthetic(node);
    }

    private static NodeParseResult ParseRoot(ParseContext context, FormatNode node)
    {
        var fields = context.CreateFieldList();
        fields.Derived("<FileSize>", node.Range.Length, node.Range);
        fields.Derived(
            "<ImageCount>",
            node.Children.Count(static child => child.StableId?.StartsWith("gif:image-descriptor:", StringComparison.Ordinal) == true),
            node.Range);
        fields.Derived(
            "<ExtensionCount>",
            node.Children.Count(static child => child.StableId?.StartsWith("gif:extension:", StringComparison.Ordinal) == true),
            node.Range);
        if (node.Range.Length >= GifRead.HeaderLength + GifRead.ScreenDescriptorLength
            && GifRead.TryReadUInt16(context.Source, GifRead.HeaderLength, node.Range.End, out var width)
            && GifRead.TryReadUInt16(context.Source, GifRead.HeaderLength + 2, node.Range.End, out var height))
        {
            fields.Derived("<ImageWidth>", width, node.Range);
            fields.Derived("<ImageHeight>", height, node.Range);
        }
        else
        {
            fields.Note("The Logical Screen Descriptor is missing or truncated; image dimensions are unavailable.", node.Range);
        }

        fields.Note("Synthetic document root; select a block to inspect its fields.", node.Range);
        return Result(node, "Graphics Interchange Format (GIF)", fields);
    }

    private static NodeParseResult ParseHeader(ParseContext context, FormatNode node)
    {
        var fields = context.CreateFieldList();
        var count = (int)Math.Min(node.Range.Length, GifRead.HeaderLength);
        Span<byte> header = stackalloc byte[GifRead.HeaderLength];
        var read = count > 0 ? GifRead.ReadAtMost(context.Source, node.Range.Offset, header[..count]) : 0;
        var title = read > 0 ? $"Header '{RawIdentifier.FormatBytes(header[..read])}'" : "Header";
        if (read < GifRead.HeaderLength)
        {
            fields.Warning(
                DiagnosticCodes.TruncatedHeader,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"The GIF header needs {GifRead.HeaderLength} bytes but only {read} are available."),
                node.Range);
            return Result(node, title, fields);
        }

        var valid = GifParser.IsSignature(header);
        fields.Derived("<Valid>", valid ? "yes" : "no", node.Range);
        if (!valid)
        {
            fields.Warning(
                DiagnosticCodes.InvalidSignature,
                "The GIF signature is not 'GIF87a' or 'GIF89a'.",
                node.Range);
        }

        return Result(node, title, fields);
    }

    private static NodeParseResult ParseScreenDescriptor(ParseContext context, FormatNode node)
    {
        var fields = context.CreateFieldList();
        var start = node.Range.Offset;
        var limit = node.Range.End;
        if (node.Range.Length < GifRead.ScreenDescriptorLength)
        {
            fields.Warning(
                DiagnosticCodes.TruncatedHeader,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"The Logical Screen Descriptor needs {GifRead.ScreenDescriptorLength} bytes but only {node.Range.Length} are available."),
                node.Range);
            return Result(node, "LogicalScreenDescriptor", fields);
        }

        if (!GifRead.TryReadUInt16(context.Source, start, limit, out var width)
            || !GifRead.TryReadUInt16(context.Source, start + 2, limit, out var height)
            || !GifRead.TryReadByte(context.Source, start + 4, limit, out var packed)
            || !GifRead.TryReadByte(context.Source, start + 5, limit, out var backgroundColorIndex)
            || !GifRead.TryReadByte(context.Source, start + 6, limit, out var pixelAspectRatio))
        {
            fields.Warning(DiagnosticCodes.TruncatedHeader, "The Logical Screen Descriptor fields are truncated.", node.Range);
            return Result(node, "LogicalScreenDescriptor", fields);
        }

        fields.Raw("Logical Screen Width", width, new SourceRange(start, 2));
        fields.Raw("Logical Screen Height", height, new SourceRange(start + 2, 2));
        fields.Raw("Packed Fields", GifFormatting.FormatScreenPacked(packed), new SourceRange(start + 4, 1));
        fields.Raw("Background Color Index", backgroundColorIndex, new SourceRange(start + 5, 1));
        fields.Raw("Pixel Aspect Ratio", pixelAspectRatio, new SourceRange(start + 6, 1));
        if (width == 0)
        {
            fields.Warning(DiagnosticCodes.InvalidLength, "Logical Screen Width is 0.", new SourceRange(start, 2));
        }

        if (height == 0)
        {
            fields.Warning(DiagnosticCodes.InvalidLength, "Logical Screen Height is 0.", new SourceRange(start + 2, 2));
        }

        return Result(node, "LogicalScreenDescriptor", fields);
    }

    private static NodeParseResult ParseColorTable(ParseContext context, FormatNode node, string title)
    {
        var fields = context.CreateFieldList();
        var byteLength = node.Range.Length;
        if (byteLength % 3 != 0)
        {
            fields.Warning(
                DiagnosticCodes.InvalidLength,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"The {title} length {byteLength} is not divisible by 3."),
                node.Range);
        }

        var entries = byteLength / 3;
        var shown = Math.Min(entries, context.Limits.MaxDataLines / 4);
        for (var index = 0L; index < shown; index++)
        {
            context.ThrowIfCancellationRequested();
            var entryStart = node.Range.Offset + (index * 3);
            if (!GifRead.TryReadByte(context.Source, entryStart, node.Range.End, out var red)
                || !GifRead.TryReadByte(context.Source, entryStart + 1, node.Range.End, out var green)
                || !GifRead.TryReadByte(context.Source, entryStart + 2, node.Range.End, out var blue))
            {
                fields.Warning(
                    DiagnosticCodes.TruncatedPayload,
                    string.Create(CultureInfo.InvariantCulture, $"Color table entry {index} is truncated."),
                    new SourceRange(entryStart, node.Range.End - entryStart));
                break;
            }

            fields.Raw(string.Create(CultureInfo.InvariantCulture, $"Entry[{index}].Red"), red, new SourceRange(entryStart, 1));
            fields.Raw(string.Create(CultureInfo.InvariantCulture, $"Entry[{index}].Green"), green, new SourceRange(entryStart + 1, 1));
            fields.Raw(string.Create(CultureInfo.InvariantCulture, $"Entry[{index}].Blue"), blue, new SourceRange(entryStart + 2, 1));
            fields.Derived(
                string.Create(CultureInfo.InvariantCulture, $"<Entry[{index}].Color>"),
                string.Create(CultureInfo.InvariantCulture, $"#{red:X2}{green:X2}{blue:X2}"),
                new SourceRange(entryStart, 3));
        }

        fields.Derived("<EntryCount>", entries, node.Range);
        if (entries > shown)
        {
            fields.Warning(
                DiagnosticCodes.LimitRecords,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"The {title} has {entries} entries; only the first {shown} are shown."),
                node.Range);
        }

        return Result(node, title, fields);
    }

    private static NodeParseResult ParseImageDescriptor(ParseContext context, FormatNode node)
    {
        var fields = context.CreateFieldList();
        var start = node.Range.Offset;
        var limit = node.Range.End;
        if (node.Range.Length < GifRead.ImageDescriptorLength)
        {
            fields.Warning(
                DiagnosticCodes.TruncatedHeader,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"The Image Descriptor needs {GifRead.ImageDescriptorLength} bytes but only {node.Range.Length} are available."),
                node.Range);
            return Result(node, "ImageDescriptor", fields);
        }

        if (!GifRead.TryReadUInt16(context.Source, start + 1, limit, out var left)
            || !GifRead.TryReadUInt16(context.Source, start + 3, limit, out var top)
            || !GifRead.TryReadUInt16(context.Source, start + 5, limit, out var width)
            || !GifRead.TryReadUInt16(context.Source, start + 7, limit, out var height)
            || !GifRead.TryReadByte(context.Source, start + 9, limit, out var packed))
        {
            fields.Warning(DiagnosticCodes.TruncatedHeader, "The Image Descriptor fields are truncated.", node.Range);
            return Result(node, "ImageDescriptor", fields);
        }

        fields.Raw("Image Left Position", left, new SourceRange(start + 1, 2));
        fields.Raw("Image Top Position", top, new SourceRange(start + 3, 2));
        fields.Raw("Image Width", width, new SourceRange(start + 5, 2));
        fields.Raw("Image Height", height, new SourceRange(start + 7, 2));
        fields.Raw("Packed Fields", GifFormatting.FormatImagePacked(packed), new SourceRange(start + 9, 1));
        if (width == 0)
        {
            fields.Warning(DiagnosticCodes.InvalidLength, "Image Width is 0.", new SourceRange(start + 5, 2));
        }

        if (height == 0)
        {
            fields.Warning(DiagnosticCodes.InvalidLength, "Image Height is 0.", new SourceRange(start + 7, 2));
        }

        return Result(node, "ImageDescriptor", fields);
    }

    private static NodeParseResult ParseImageData(ParseContext context, FormatNode node)
    {
        var fields = context.CreateFieldList();
        var start = node.Range.Offset;
        if (node.Range.Length < 1 || !GifRead.TryReadByte(context.Source, start, node.Range.End, out var minimumCodeSize))
        {
            fields.Warning(DiagnosticCodes.TruncatedPayload, "Image data is missing its LZW minimum code size.", node.Range);
            return Result(node, "ImageData", fields);
        }

        fields.Raw("LZW Minimum Code Size", minimumCodeSize, new SourceRange(start, 1));
        if (minimumCodeSize is < 2 or > 8)
        {
            fields.Warning(
                DiagnosticCodes.SchemaMismatch,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"LZW Minimum Code Size {minimumCodeSize} is outside the GIF range 2..8."),
                new SourceRange(start, 1));
        }

        var scan = GifRead.ScanSubBlocks(context.Source, start + 1, node.Range.End);
        fields.Derived("<SubBlockCount>", scan.BlockCount, node.Range);
        fields.Derived("<CompressedDataLength>", scan.DataLength, node.Range);
        if (scan.Truncated)
        {
            fields.Warning(
                DiagnosticCodes.TruncatedPayload,
                "An image data sub-block declares more bytes than are available.",
                new SourceRange(start, node.Range.Length));
        }
        else if (!scan.Terminated)
        {
            fields.Warning(
                DiagnosticCodes.TruncatedPayload,
                "Image data sub-blocks are not terminated by a zero-length block.",
                new SourceRange(start, node.Range.Length));
        }

        return Result(node, "ImageData", fields);
    }

    private static NodeParseResult ParseExtension(ParseContext context, FormatNode node)
    {
        var fields = context.CreateFieldList();
        var start = node.Range.Offset;
        if (node.Range.Length < 2 || !GifRead.TryReadByte(context.Source, start + 1, node.Range.End, out var label))
        {
            fields.Warning(DiagnosticCodes.TruncatedHeader, "The extension header is truncated.", node.Range);
            return Result(node, "Extension", fields);
        }

        var title = GifFormatting.ExtensionTitle(label);
        var scan = GifRead.ScanSubBlocks(context.Source, start + 2, node.Range.End);
        if (scan.Truncated)
        {
            fields.Warning(
                DiagnosticCodes.TruncatedPayload,
                "An extension sub-block declares more bytes than are available.",
                new SourceRange(start, node.Range.Length));
        }
        else if (!scan.Terminated)
        {
            fields.Warning(
                DiagnosticCodes.TruncatedPayload,
                "Extension sub-blocks are not terminated by a zero-length block.",
                new SourceRange(start, node.Range.Length));
        }

        if (!GifFormatting.IsKnownExtension(label))
        {
            fields.Derived("<PayloadLength>", node.Range.Length, node.Range);
            fields.Derived("<SubBlockCount>", scan.BlockCount, node.Range);
            fields.Derived("<DataLength>", scan.DataLength, node.Range);
            fields.Note("Unknown extension; the entire block is unparsed.", node.Range);
            return Result(node, title, fields);
        }

        if (label == 0xF9)
        {
            ParseGraphicControl(context, fields, scan, node);
        }
        else if (label == 0xFF)
        {
            ParseApplication(context, fields, scan, node);
        }
        else if (label == 0xFE)
        {
            ParseComment(context, fields, scan, node);
        }

        fields.Derived("<SubBlockCount>", scan.BlockCount, node.Range);
        fields.Derived("<DataLength>", scan.DataLength, node.Range);
        return Result(node, title, fields);
    }

    private static void ParseGraphicControl(
        ParseContext context,
        FieldList fields,
        GifSubBlockScan scan,
        FormatNode node)
    {
        if (scan.BlockCount == 0 || scan.FirstBlockLength < 4 || scan.FirstBlockDataOffset + 4 > node.Range.End)
        {
            fields.Warning(DiagnosticCodes.TruncatedPayload, "The Graphic Control Extension block is truncated.", node.Range);
            return;
        }

        if (scan.FirstBlockLength != 4)
        {
            fields.Warning(
                DiagnosticCodes.SchemaMismatch,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"The Graphic Control Extension block size is {scan.FirstBlockLength}; the specification requires 4."),
                new SourceRange(scan.FirstBlockOffset, 1));
        }

        var data = scan.FirstBlockDataOffset;
        if (!GifRead.TryReadByte(context.Source, data, node.Range.End, out var packed)
            || !GifRead.TryReadUInt16(context.Source, data + 1, node.Range.End, out var delayTime)
            || !GifRead.TryReadByte(context.Source, data + 3, node.Range.End, out var transparentIndex))
        {
            fields.Warning(DiagnosticCodes.TruncatedPayload, "The Graphic Control Extension fields are truncated.", node.Range);
            return;
        }

        fields.Raw("Packed Fields", GifFormatting.FormatGraphicControlPacked(packed), new SourceRange(data, 1));
        fields.Raw("Delay Time", delayTime, new SourceRange(data + 1, 2));
        fields.Raw("Transparent Color Index", transparentIndex, new SourceRange(data + 3, 1));
    }

    private static void ParseApplication(
        ParseContext context,
        FieldList fields,
        GifSubBlockScan scan,
        FormatNode node)
    {
        if (scan.BlockCount == 0 || scan.FirstBlockLength < 11 || scan.FirstBlockDataOffset + 11 > node.Range.End)
        {
            fields.Warning(DiagnosticCodes.TruncatedPayload, "The Application Extension header is truncated.", node.Range);
            return;
        }

        if (scan.FirstBlockLength != 11)
        {
            fields.Warning(
                DiagnosticCodes.SchemaMismatch,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"The Application Extension header block size is {scan.FirstBlockLength}; the specification requires 11."),
                new SourceRange(scan.FirstBlockOffset, 1));
        }

        var data = scan.FirstBlockDataOffset;
        Span<byte> header = stackalloc byte[11];
        if (GifRead.ReadAtMost(context.Source, data, header) < header.Length)
        {
            fields.Warning(DiagnosticCodes.TruncatedPayload, "The Application Extension header fields are truncated.", node.Range);
            return;
        }

        fields.Raw(
            "Identifier",
            TextDecoding.Display(header[..8], TextEncodings.Latin1),
            new SourceRange(data, 8));
        fields.Raw(
            "Authentication Code",
            TextDecoding.Display(header[8..], TextEncodings.Latin1),
            new SourceRange(data + 8, 3));
        if (!header[..8].SequenceEqual("NETSCAPE"u8) || !header[8..].SequenceEqual("2.0"u8))
        {
            return;
        }

        var next = data + scan.FirstBlockLength;
        if (next > node.Range.End)
        {
            return;
        }

        var dataScan = GifRead.ScanSubBlocks(context.Source, next, node.Range.End);
        if (dataScan.BlockCount == 0
            || dataScan.FirstBlockLength < 3
            || dataScan.FirstBlockDataOffset + 3 > node.Range.End)
        {
            return;
        }

        var loopData = dataScan.FirstBlockDataOffset;
        if (GifRead.TryReadByte(context.Source, loopData, node.Range.End, out var subBlockId)
            && subBlockId == 1
            && GifRead.TryReadUInt16(context.Source, loopData + 1, node.Range.End, out var loopCount))
        {
            fields.Raw("Loop Count", loopCount, new SourceRange(loopData + 1, 2));
        }
    }

    private static void ParseComment(
        ParseContext context,
        FieldList fields,
        GifSubBlockScan scan,
        FormatNode node)
    {
        var maxBytes = (int)Math.Min(scan.DataLength, context.Limits.MaxStringBytes);
        var bytes = GifRead.ReadSubBlockDataPrefix(
            context.Source,
            node.Range.Offset + 2,
            node.Range.End,
            maxBytes);
        fields.Raw("Comment", TextDecoding.DisplayPredicted(bytes), node.Range);
        fields.Derived("<TextByteLength>", scan.DataLength, node.Range);
        if (scan.DataLength > bytes.Length)
        {
            fields.Warning(
                DiagnosticCodes.LimitString,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"Comment has {scan.DataLength} byte(s); only the first {bytes.Length} byte(s) are shown."),
                node.Range);
        }
    }

    private static NodeParseResult ParseTrailer(ParseContext context, FormatNode node)
    {
        var fields = context.CreateFieldList();
        if (!GifRead.TryReadByte(context.Source, node.Range.Offset, node.Range.End, out var value) || value != 0x3B)
        {
            fields.Warning(DiagnosticCodes.InvalidSignature, "The GIF trailer byte is not 0x3B.", node.Range);
            fields.Derived("<Valid>", "no", node.Range);
        }
        else
        {
            fields.Derived("<Valid>", "yes", node.Range);
        }

        return Result(node, "Trailer '0x3B'", fields);
    }

    private static NodeParseResult ParseSynthetic(FormatNode node)
    {
        var fields = new FieldList(int.MaxValue);
        fields.Derived("<Length>", node.Range.Length, node.Range);
        fields.Note("This synthetic range is not a parsed GIF block.", node.Range);
        return Result(node, node.Name, fields);
    }

    private static NodeParseResult Result(FormatNode node, string title, FieldList fields) =>
        new(
            title,
            node.Range,
            node.Range,
            fields.ToImmutable(),
            ImmutableArray.CreateRange(fields.Diagnostics));
}
