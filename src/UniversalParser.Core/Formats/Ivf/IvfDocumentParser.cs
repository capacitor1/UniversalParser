using System.Collections.Immutable;
using System.Globalization;
using UniversalParser.Core.Binary;
using UniversalParser.Core.Model;
using UniversalParser.Core.Parsing;

namespace UniversalParser.Core.Formats.Ivf;

/// <summary>
/// Builds the IVF tree from the DKIF file header and 12-byte frame headers only. Frame payloads
/// are never decoded; extra header bytes, truncated frames, zero fill and trailing bytes remain
/// explicit nodes.
/// </summary>
internal sealed class IvfDocumentParser
{
    private readonly ParseContext _context;
    private readonly IRandomAccessSource _source;
    private readonly DiagnosticBag _diagnostics;

    public IvfDocumentParser(ParseContext context)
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
                "The IVF file header is empty.",
                fileRange);
            return CreateRoot(fileRange, children.ToImmutable());
        }

        var headerNodeLength = (int)Math.Min(IvfRead.HeaderLength, _source.Length);
        Span<byte> headerBytes = stackalloc byte[IvfRead.HeaderLength];
        var read = IvfRead.ReadAtMost(_source, 0, headerBytes[..headerNodeLength]);
        children.Add(new FormatNode(
            "FileHeader",
            NodeKind.Leaf,
            new SourceRange(0, headerNodeLength),
            formatId: IvfParser.IdValue,
            stableId: "ivf:header"));
        if (read < IvfRead.HeaderLength)
        {
            _diagnostics.Warning(
                DiagnosticCodes.TruncatedHeader,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"The IVF file header needs {IvfRead.HeaderLength} bytes but only {_source.Length} are available."),
                fileRange);
            return CreateRoot(fileRange, children.ToImmutable());
        }

        if (!headerBytes[..4].SequenceEqual("DKIF"u8))
        {
            _diagnostics.Warning(
                DiagnosticCodes.InvalidSignature,
                "The file does not start with the 'DKIF' IVF signature.",
                new SourceRange(0, 4));
        }

        _ = IvfRead.TryReadHeader(_source, 0, _source.Length, out var header);
        if (header.Version != 0)
        {
            _diagnostics.Warning(
                DiagnosticCodes.UnsupportedVersion,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"IVF version {header.Version} is not supported; the header is read with the version 0 layout."),
                new SourceRange(4, 2));
        }

        long dataStart;
        if (header.HeaderLength < IvfRead.HeaderLength)
        {
            _diagnostics.Warning(
                DiagnosticCodes.InvalidLength,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"IVF header length {header.HeaderLength} is smaller than the 32-byte fixed header."),
                new SourceRange(6, 2));
            dataStart = IvfRead.HeaderLength;
        }
        else if (header.HeaderLength > _source.Length)
        {
            _diagnostics.Warning(
                DiagnosticCodes.TruncatedPayload,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"IVF header length {header.HeaderLength} exceeds the file size {_source.Length}."),
                new SourceRange(6, 2));
            if (_source.Length > IvfRead.HeaderLength)
            {
                AddGap(children, IvfRead.HeaderLength, _source.Length);
            }

            dataStart = _source.Length;
        }
        else
        {
            dataStart = header.HeaderLength;
            if (dataStart > IvfRead.HeaderLength)
            {
                AddGap(children, IvfRead.HeaderLength, dataStart);
            }
        }

        var frameIndex = 0L;
        var position = dataStart;
        while (position < _source.Length)
        {
            _context.ThrowIfCancellationRequested();
            _context.ReportProgress("IVF", position, _source.Length);
            if (_source.Length - position < IvfRead.FrameHeaderLength)
            {
                AddUnparsed(
                    children,
                    position,
                    _source.Length,
                    "<trailing data>",
                    DiagnosticCodes.TruncatedHeader,
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"{_source.Length - position} trailing byte(s) cannot form an IVF frame header."));
                position = _source.Length;
                break;
            }

            if (IsZeroHeader(position) && LooksLikeZeroFill(position))
            {
                AddUnparsed(
                    children,
                    position,
                    _source.Length,
                    "<zero fill>",
                    DiagnosticCodes.InvalidLength,
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"{_source.Length - position:N0} byte(s) of zero fill cannot form an IVF frame; parsing stopped."));
                position = _source.Length;
                break;
            }

            if (!IvfRead.TryReadFrameHeader(_source, position, _source.Length, out var frameSize, out _))
            {
                AddUnparsed(
                    children,
                    position,
                    _source.Length,
                    "<unparsed data>",
                    DiagnosticCodes.TruncatedHeader,
                    "The IVF frame header could not be read.");
                position = _source.Length;
                break;
            }

            var payloadStart = position + IvfRead.FrameHeaderLength;
            var available = _source.Length - payloadStart;
            if (frameSize > available)
            {
                _diagnostics.Warning(
                    DiagnosticCodes.TruncatedPayload,
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"Frame {frameIndex} declares {frameSize} byte(s) but only {available} are available."),
                    new SourceRange(position, _source.Length - position));
                children.Add(new FormatNode(
                    string.Create(CultureInfo.InvariantCulture, $"Frame[{frameIndex}]"),
                    NodeKind.Leaf,
                    new SourceRange(position, _source.Length - position),
                    formatId: IvfParser.IdValue,
                    stableId: string.Create(CultureInfo.InvariantCulture, $"ivf:frame:{position}")));
                frameIndex++;
                position = _source.Length;
                break;
            }

            var frameEnd = payloadStart + frameSize;
            children.Add(new FormatNode(
                string.Create(CultureInfo.InvariantCulture, $"Frame[{frameIndex}]"),
                NodeKind.Leaf,
                new SourceRange(position, frameEnd - position),
                formatId: IvfParser.IdValue,
                stableId: string.Create(CultureInfo.InvariantCulture, $"ivf:frame:{position}")));
            frameIndex++;
            position = frameEnd;
        }

        if (header.FrameCount != uint.MaxValue
            && header.FrameCount != 0
            && (ulong)header.FrameCount != (ulong)frameIndex)
        {
            _diagnostics.Warning(
                DiagnosticCodes.SchemaMismatch,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"The IVF file header declares {header.FrameCount} frame(s) but {frameIndex} were read."),
                new SourceRange(24, 4));
        }

        return CreateRoot(fileRange, children.ToImmutable());
    }

    private bool IsZeroHeader(long position)
    {
        Span<byte> header = stackalloc byte[IvfRead.FrameHeaderLength];
        return IvfRead.ReadAtMost(_source, position, header) == header.Length
            && header.IndexOfAnyExcept((byte)0) < 0;
    }

    private bool LooksLikeZeroFill(long position)
    {
        var count = (int)Math.Min(512, _source.Length - position);
        if (count <= 0)
        {
            return false;
        }

        Span<byte> probe = stackalloc byte[512];
        var read = IvfRead.ReadAtMost(_source, position, probe[..count]);
        return read > 0 && probe[..read].IndexOfAnyExcept((byte)0) < 0;
    }

    private void AddGap(ImmutableArray<FormatNode>.Builder children, long start, long end)
    {
        if (start >= end)
        {
            return;
        }

        var range = SourceRange.FromBounds(start, end);
        var isPadding = IsAllZero(start, end);
        children.Add(new FormatNode(
            isPadding ? "<padding>" : "<unparsed data>",
            isPadding ? NodeKind.Padding : NodeKind.Unparsed,
            range,
            range));
    }

    private bool IsAllZero(long start, long end)
    {
        Span<byte> buffer = stackalloc byte[256];
        var position = start;
        while (position < end)
        {
            _context.ThrowIfCancellationRequested();
            var count = (int)Math.Min(buffer.Length, end - position);
            var read = IvfRead.ReadAtMost(_source, position, buffer[..count]);
            if (read <= 0)
            {
                return false;
            }

            for (var index = 0; index < read; index++)
            {
                if (buffer[index] != 0)
                {
                    return false;
                }
            }

            position += read;
        }

        return true;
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
            "Indeo Video Format (IVF)",
            NodeKind.Container,
            range,
            range,
            children,
            IvfParser.IdValue,
            "ivf-root");
}
