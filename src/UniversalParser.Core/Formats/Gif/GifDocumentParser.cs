using System.Collections.Immutable;
using System.Globalization;
using UniversalParser.Core.Binary;
using UniversalParser.Core.Model;
using UniversalParser.Core.Parsing;

namespace UniversalParser.Core.Formats.Gif;

/// <summary>
/// Builds the flat GIF block tree from block headers and sub-block framing only. Image LZW data is
/// never decoded; each image data chain remains one leaf covering its minimum-code-size byte, all
/// data sub-blocks and the terminator. Truncated and unknown ranges stay explicit.
/// </summary>
internal sealed class GifDocumentParser
{
    private const byte ExtensionIntroducer = 0x21;
    private const byte ImageSeparator = 0x2C;
    private const byte Trailer = 0x3B;

    private readonly ParseContext _context;
    private readonly IRandomAccessSource _source;
    private readonly DiagnosticBag _diagnostics;

    public GifDocumentParser(ParseContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        _context = context;
        _source = context.Source;
        _diagnostics = context.Diagnostics;
    }

    public FormatNode Parse()
    {
        var fileRange = new SourceRange(0, _source.Length);
        var children = ImmutableArray.CreateBuilder<FormatNode>();
        if (_source.Length == 0)
        {
            _diagnostics.Warning(
                DiagnosticCodes.TruncatedHeader,
                "The GIF header is empty.",
                fileRange);
            return CreateRoot(fileRange, children.ToImmutable());
        }

        var headerLength = (int)Math.Min(GifRead.HeaderLength, _source.Length);
        Span<byte> headerBytes = stackalloc byte[GifRead.HeaderLength];
        var headerRead = GifRead.ReadAtMost(_source, 0, headerBytes[..headerLength]);
        children.Add(new FormatNode(
            "Header",
            NodeKind.Leaf,
            new SourceRange(0, headerLength),
            formatId: GifParser.IdValue,
            stableId: "gif:header"));
        if (headerRead < GifRead.HeaderLength)
        {
            _diagnostics.Warning(
                DiagnosticCodes.TruncatedHeader,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"The GIF header needs {GifRead.HeaderLength} bytes but only {_source.Length} are available."),
                fileRange);
            return CreateRoot(fileRange, children.ToImmutable());
        }

        if (!GifParser.IsSignature(headerBytes))
        {
            _diagnostics.Warning(
                DiagnosticCodes.InvalidSignature,
                "The file does not start with the 'GIF87a' or 'GIF89a' signature.",
                new SourceRange(0, GifRead.HeaderLength));
        }

        if (_source.Length < GifRead.HeaderLength + GifRead.ScreenDescriptorLength)
        {
            var available = _source.Length - GifRead.HeaderLength;
            if (available > 0)
            {
                children.Add(new FormatNode(
                    "LogicalScreenDescriptor",
                    NodeKind.Leaf,
                    new SourceRange(GifRead.HeaderLength, available),
                    formatId: GifParser.IdValue,
                    stableId: "gif:screen-descriptor"));
            }

            _diagnostics.Warning(
                DiagnosticCodes.TruncatedHeader,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"The Logical Screen Descriptor needs {GifRead.ScreenDescriptorLength} bytes but only {available} are available."),
                new SourceRange(GifRead.HeaderLength, available));
            return CreateRoot(fileRange, children.ToImmutable());
        }

        children.Add(new FormatNode(
            "LogicalScreenDescriptor",
            NodeKind.Leaf,
            new SourceRange(GifRead.HeaderLength, GifRead.ScreenDescriptorLength),
            formatId: GifParser.IdValue,
            stableId: "gif:screen-descriptor"));
        var position = (long)(GifRead.HeaderLength + GifRead.ScreenDescriptorLength);
        if (!GifRead.TryReadByte(_source, GifRead.HeaderLength + 4, _source.Length, out var screenPacked))
        {
            _diagnostics.Warning(
                DiagnosticCodes.TruncatedHeader,
                "The Logical Screen Descriptor packed fields could not be read.",
                new SourceRange(GifRead.HeaderLength, GifRead.ScreenDescriptorLength));
            return CreateRoot(fileRange, children.ToImmutable());
        }

        if ((screenPacked & 0x80) != 0)
        {
            var gctSize = 3L * (1L << ((screenPacked & 0x07) + 1));
            if (position + gctSize > _source.Length)
            {
                var available = _source.Length - position;
                _diagnostics.Warning(
                    DiagnosticCodes.TruncatedPayload,
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"Global Color Table declares {gctSize} byte(s) but only {available} are available."),
                    new SourceRange(position, available));
                if (available > 0)
                {
                    AddNode(children, "GlobalColorTable", NodeKind.Leaf, position, _source.Length, "gif:global-color-table");
                }

                position = _source.Length;
            }
            else
            {
                AddNode(
                    children,
                    "GlobalColorTable",
                    NodeKind.Leaf,
                    position,
                    position + gctSize,
                    "gif:global-color-table");
                position += gctSize;
            }
        }

        var seenTrailer = false;
        while (position < _source.Length)
        {
            _context.ThrowIfCancellationRequested();
            _context.ReportProgress("GIF", position, _source.Length);
            if (!GifRead.TryReadByte(_source, position, _source.Length, out var introducer))
            {
                AddUnparsed(
                    children,
                    position,
                    _source.Length,
                    "<unparsed data>",
                    DiagnosticCodes.TruncatedHeader,
                    "The GIF block introducer could not be read.");
                position = _source.Length;
                break;
            }

            if (introducer == Trailer)
            {
                AddNode(children, "Trailer", NodeKind.Leaf, position, position + 1, "gif:trailer");
                position++;
                seenTrailer = true;
                break;
            }

            if (introducer == 0 && LooksLikeZeroFill(position))
            {
                AddUnparsed(
                    children,
                    position,
                    _source.Length,
                    "<zero fill>",
                    DiagnosticCodes.InvalidLength,
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"{_source.Length - position:N0} byte(s) of zero fill cannot form a GIF block; parsing stopped."));
                position = _source.Length;
                break;
            }

            if (introducer == ImageSeparator)
            {
                position = ParseImageBlock(children, position);
                continue;
            }

            if (introducer == ExtensionIntroducer)
            {
                position = ParseExtension(children, position);
                continue;
            }

            AddUnparsed(
                children,
                position,
                _source.Length,
                "<unparsed data>",
                DiagnosticCodes.InvalidSignature,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"Unknown GIF block introducer 0x{introducer:X2}; parsing stopped."));
            position = _source.Length;
            break;
        }

        if (seenTrailer && position < _source.Length)
        {
            AddUnparsed(
                children,
                position,
                _source.Length,
                "<trailing data>",
                DiagnosticCodes.TrailingData,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"{_source.Length - position} byte(s) follow the GIF trailer."));
        }
        else if (!seenTrailer && position >= _source.Length)
        {
            _diagnostics.Warning(
                DiagnosticCodes.TruncatedChild,
                "The GIF stream ended without a trailer.",
                new SourceRange(_source.Length, 0));
        }

        return CreateRoot(fileRange, children.ToImmutable());
    }

    private long ParseImageBlock(ImmutableArray<FormatNode>.Builder children, long start)
    {
        if (_source.Length - start < GifRead.ImageDescriptorLength)
        {
            _diagnostics.Warning(
                DiagnosticCodes.TruncatedHeader,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"The Image Descriptor needs {GifRead.ImageDescriptorLength} bytes but only {_source.Length - start} are available."),
                new SourceRange(start, _source.Length - start));
            AddNode(children, "ImageDescriptor", NodeKind.Leaf, start, _source.Length, $"gif:image-descriptor:{start}");
            return _source.Length;
        }

        var descriptorEnd = start + GifRead.ImageDescriptorLength;
        AddNode(children, "ImageDescriptor", NodeKind.Leaf, start, descriptorEnd, $"gif:image-descriptor:{start}");
        var position = descriptorEnd;
        if (!GifRead.TryReadByte(_source, start + 9, _source.Length, out var packed))
        {
            _diagnostics.Warning(
                DiagnosticCodes.TruncatedHeader,
                "The Image Descriptor packed fields could not be read.",
                new SourceRange(start, GifRead.ImageDescriptorLength));
            return position;
        }

        if ((packed & 0x80) != 0)
        {
            var lctSize = 3L * (1L << ((packed & 0x07) + 1));
            if (position + lctSize > _source.Length)
            {
                var available = _source.Length - position;
                _diagnostics.Warning(
                    DiagnosticCodes.TruncatedPayload,
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"Local Color Table declares {lctSize} byte(s) but only {available} are available."),
                    new SourceRange(position, available));
                if (available > 0)
                {
                    AddNode(children, "LocalColorTable", NodeKind.Leaf, position, _source.Length, $"gif:local-color-table:{position}");
                }

                return _source.Length;
            }

            AddNode(children, "LocalColorTable", NodeKind.Leaf, position, position + lctSize, $"gif:local-color-table:{position}");
            position += lctSize;
        }

        if (position >= _source.Length)
        {
            _diagnostics.Warning(
                DiagnosticCodes.TruncatedPayload,
                "Image data is missing its LZW minimum code size.",
                new SourceRange(_source.Length, 0));
            return _source.Length;
        }

        var dataStart = position;
        var scan = GifRead.ScanSubBlocks(_source, dataStart + 1, _source.Length);
        if (scan.Truncated)
        {
            _diagnostics.Warning(
                DiagnosticCodes.TruncatedPayload,
                "An image data sub-block declares more bytes than are available.",
                new SourceRange(dataStart, scan.End - dataStart));
        }
        else if (!scan.Terminated)
        {
            _diagnostics.Warning(
                DiagnosticCodes.TruncatedPayload,
                "Image data sub-blocks are not terminated by a zero-length block.",
                new SourceRange(dataStart, scan.End - dataStart));
        }

        AddNode(children, "ImageData", NodeKind.Leaf, dataStart, scan.End, $"gif:image-data:{dataStart}");
        return scan.End;
    }

    private long ParseExtension(ImmutableArray<FormatNode>.Builder children, long start)
    {
        if (_source.Length - start < 2)
        {
            _diagnostics.Warning(
                DiagnosticCodes.TruncatedHeader,
                "A GIF extension needs an introducer and label byte.",
                new SourceRange(start, _source.Length - start));
            children.Add(new FormatNode(
                "<trailing data>",
                NodeKind.Unparsed,
                new SourceRange(start, _source.Length - start),
                new SourceRange(start, _source.Length - start)));
            return _source.Length;
        }

        _ = GifRead.TryReadByte(_source, start + 1, _source.Length, out var label);
        var scan = GifRead.ScanSubBlocks(_source, start + 2, _source.Length);
        if (scan.Truncated)
        {
            _diagnostics.Warning(
                DiagnosticCodes.TruncatedPayload,
                "An extension sub-block declares more bytes than are available.",
                new SourceRange(start, scan.End - start));
        }
        else if (!scan.Terminated)
        {
            _diagnostics.Warning(
                DiagnosticCodes.TruncatedPayload,
                "Extension sub-blocks are not terminated by a zero-length block.",
                new SourceRange(start, scan.End - start));
        }

        AddNode(
            children,
            GifFormatting.ExtensionName(label),
            GifFormatting.IsKnownExtension(label) ? NodeKind.Leaf : NodeKind.Unparsed,
            start,
            scan.End,
            $"gif:extension:{start}");
        return scan.End;
    }

    private bool LooksLikeZeroFill(long position)
    {
        var count = (int)Math.Min(512, _source.Length - position);
        if (count <= 0)
        {
            return false;
        }

        Span<byte> probe = stackalloc byte[512];
        var read = GifRead.ReadAtMost(_source, position, probe[..count]);
        return read > 0 && probe[..read].IndexOfAnyExcept((byte)0) < 0;
    }

    private static void AddNode(
        ImmutableArray<FormatNode>.Builder children,
        string name,
        NodeKind kind,
        long start,
        long end,
        string stableId)
    {
        if (start >= end)
        {
            return;
        }

        children.Add(new FormatNode(
            name,
            kind,
            SourceRange.FromBounds(start, end),
            formatId: GifParser.IdValue,
            stableId: stableId));
    }

    private void AddUnparsed(
        ImmutableArray<FormatNode>.Builder children,
        long start,
        long end,
        string name,
        string code,
        string message)
    {
        if (start < end)
        {
            children.Add(new FormatNode(
                name,
                NodeKind.Unparsed,
                SourceRange.FromBounds(start, end),
                SourceRange.FromBounds(start, end)));
        }

        _diagnostics.Warning(code, message, SourceRange.FromBounds(start, end));
    }

    private static FormatNode CreateRoot(SourceRange range, ImmutableArray<FormatNode> children) =>
        new(
            "Graphics Interchange Format (GIF)",
            NodeKind.Container,
            range,
            range,
            children,
            GifParser.IdValue,
            "gif-root");
}
