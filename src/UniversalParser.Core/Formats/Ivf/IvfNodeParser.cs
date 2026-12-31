using System.Collections.Immutable;
using System.Globalization;
using UniversalParser.Core.Binary;
using UniversalParser.Core.Model;
using UniversalParser.Core.Parsing;

namespace UniversalParser.Core.Formats.Ivf;

/// <summary>
/// Re-reads IVF file/frame headers on demand. Compressed frame payloads are never decoded.
/// </summary>
internal static class IvfNodeParser
{
    public static NodeParseResult Parse(ParseContext context, FormatNode node)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(node);

        if (node.StableId == "ivf-root")
        {
            return ParseRoot(context, node);
        }

        if (node.Name.StartsWith('<'))
        {
            return ParseSynthetic(node);
        }

        if (node.StableId == "ivf:header")
        {
            return ParseFileHeader(context, node);
        }

        if (node.StableId?.StartsWith("ivf:frame:", StringComparison.Ordinal) == true)
        {
            return ParseFrame(context, node);
        }

        return ParseSynthetic(node);
    }

    private static NodeParseResult ParseRoot(ParseContext context, FormatNode node)
    {
        var fields = context.CreateFieldList();
        fields.Derived("<FileSize>", node.Range.Length, node.Range);
        fields.Derived(
            "<FrameCount>",
            node.Children.Count(static child => child.StableId?.StartsWith("ivf:frame:", StringComparison.Ordinal) == true),
            node.Range);
        if (node.Range.Length >= IvfRead.HeaderLength
            && IvfRead.TryReadHeader(context.Source, 0, node.Range.End, out var header))
        {
            fields.Derived("<Codec>", IvfFormatting.FormatCodecWithName(header.Codec), node.Range);
            fields.Derived("<ImageWidth>", header.Width, node.Range);
            fields.Derived("<ImageHeight>", header.Height, node.Range);
            if (IvfFormatting.FormatFrameRate(header.TimebaseDenominator, header.TimebaseNumerator) is { } frameRate)
            {
                fields.Derived("<FrameRate>", frameRate, node.Range);
            }
        }
        else
        {
            fields.Note("The IVF file header is missing or truncated; stream metadata is unavailable.", node.Range);
        }

        fields.Note("Synthetic document root; select the file header or a frame to inspect its fields.", node.Range);
        return Result(node, "Indeo Video Format (IVF)", fields);
    }

    private static NodeParseResult ParseFileHeader(ParseContext context, FormatNode node)
    {
        var fields = context.CreateFieldList();
        var start = node.Range.Offset;
        var limit = node.Range.End;
        if (node.Range.Length < IvfRead.HeaderLength
            || !IvfRead.TryReadHeader(context.Source, start, limit, out var header))
        {
            fields.Warning(
                DiagnosticCodes.TruncatedHeader,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"The IVF file header needs {IvfRead.HeaderLength} bytes but only {node.Range.Length} are available."),
                node.Range);
            return Result(node, "FileHeader 'DKIF'", fields);
        }

        fields.Raw("version", header.Version, new SourceRange(start + 4, 2));
        fields.Raw("headerLength", header.HeaderLength, new SourceRange(start + 6, 2));
        fields.Raw("codec", IvfFormatting.FormatCodec(header.Codec), new SourceRange(start + 8, 4));
        if (IvfFormatting.CodecName(header.Codec) is { } codecName)
        {
            fields.Derived("<CodecName>", codecName, new SourceRange(start + 8, 4));
        }

        fields.Raw("width", header.Width, new SourceRange(start + 12, 2));
        fields.Raw("height", header.Height, new SourceRange(start + 14, 2));
        fields.Raw("timebaseDenominator", header.TimebaseDenominator, new SourceRange(start + 16, 4));
        fields.Raw("timebaseNumerator", header.TimebaseNumerator, new SourceRange(start + 20, 4));
        fields.Raw("frameCount", header.FrameCount, new SourceRange(start + 24, 4));
        fields.Raw("unused", header.Unused, new SourceRange(start + 28, 4));
        if (header.TimebaseDenominator == 0)
        {
            fields.Warning(DiagnosticCodes.InvalidLength, "timebaseDenominator is 0.", new SourceRange(start + 16, 4));
        }

        if (header.TimebaseNumerator == 0)
        {
            fields.Warning(
                DiagnosticCodes.InvalidLength,
                "timebaseNumerator is 0; frame rate cannot be computed.",
                new SourceRange(start + 20, 4));
        }

        if (IvfFormatting.FormatFrameRate(header.TimebaseDenominator, header.TimebaseNumerator) is { } frameRate)
        {
            fields.Derived("<FrameRate>", frameRate, new SourceRange(start + 16, 8));
        }
        if (header.Version != 0)
        {
            fields.Warning(
                DiagnosticCodes.UnsupportedVersion,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"IVF version {header.Version} is not supported; the header is read with the version 0 layout."),
                new SourceRange(start + 4, 2));
        }

        if (header.HeaderLength < IvfRead.HeaderLength)
        {
            fields.Warning(
                DiagnosticCodes.InvalidLength,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"IVF header length {header.HeaderLength} is smaller than the 32-byte fixed header."),
                new SourceRange(start + 6, 2));
        }
        else if (header.HeaderLength > context.Source.Length)
        {
            fields.Warning(
                DiagnosticCodes.TruncatedPayload,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"IVF header length {header.HeaderLength} exceeds the file size {context.Source.Length}."),
                new SourceRange(start + 6, 2));
        }

        if (header.Width == 0)
        {
            fields.Warning(DiagnosticCodes.InvalidLength, "Width is 0.", new SourceRange(start + 12, 2));
        }

        if (header.Height == 0)
        {
            fields.Warning(DiagnosticCodes.InvalidLength, "Height is 0.", new SourceRange(start + 14, 2));
        }

        return Result(node, "FileHeader 'DKIF'", fields);
    }

    private static NodeParseResult ParseFrame(ParseContext context, FormatNode node)
    {
        var fields = context.CreateFieldList();
        var start = node.Range.Offset;
        if (node.Range.Length < IvfRead.FrameHeaderLength
            || !IvfRead.TryReadFrameHeader(context.Source, start, node.Range.End, out var frameSize, out var timestamp))
        {
            fields.Warning(DiagnosticCodes.TruncatedHeader, "The IVF frame header is truncated.", node.Range);
            return Result(node, "Frame", fields);
        }

        fields.Raw("size", frameSize, new SourceRange(start, 4));
        fields.Raw("timestamp", timestamp, new SourceRange(start + 4, 8));
        var available = node.Range.Length - IvfRead.FrameHeaderLength;
        fields.Derived("<PayloadLength>", available, new SourceRange(start + IvfRead.FrameHeaderLength, available));
        if (frameSize > available)
        {
            fields.Warning(
                DiagnosticCodes.TruncatedPayload,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"Frame declares {frameSize} byte(s) but only {available} are available."),
                node.Range);
        }

        return Result(node, "Frame", fields);
    }

    private static NodeParseResult ParseSynthetic(FormatNode node)
    {
        var fields = new FieldList(int.MaxValue);
        fields.Derived("<Length>", node.Range.Length, node.Range);
        fields.Note("This synthetic range is not a parsed IVF structure.", node.Range);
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
