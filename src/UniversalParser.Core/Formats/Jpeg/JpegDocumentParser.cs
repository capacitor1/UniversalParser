using System.Buffers;
using System.Collections.Immutable;
using System.Globalization;
using UniversalParser.Core.Binary;
using UniversalParser.Core.Model;
using UniversalParser.Core.Parsing;

namespace UniversalParser.Core.Formats.Jpeg;

/// <summary>
/// Builds the JPEG marker tree from marker headers only. Entropy-coded scan data becomes one
/// explicit SCAN range per SOS segment; it is never decoded. Truncated segments and bytes after the
/// final EOI stay visible as explicit nodes.
/// </summary>
/// <remarks>
/// Some cameras store several complete JPEG streams back to back in one file (an MPF individual
/// image list, a JPEG with appended previews). Each stream starts with its own SOI after the previous
/// EOI, so the root becomes a container whose children are one <c>Image[n]</c> stream each instead of
/// reporting the rest of the file as trailing data. A file with a single stream keeps the flat marker
/// list it always had.
/// </remarks>
internal sealed class JpegDocumentParser : IDisposable
{
    private const int ScanBufferSize = 64 * 1024;

    private readonly ParseContext _context;
    private readonly IRandomAccessSource _source;
    private readonly BufferedReadSource? _window;
    private readonly DiagnosticBag _diagnostics;
    private long _limit;
    private bool _reportProgress;

    public JpegDocumentParser(ParseContext context, bool useWindow = true)
    {
        ArgumentNullException.ThrowIfNull(context);
        _context = context;
        _window = useWindow && context.Source.Length >= BufferedReadSource.MinimumLength
            ? new BufferedReadSource(context.Source)
            : null;
        _source = _window ?? context.Source;
        _limit = context.Source.Length;
        _diagnostics = context.Diagnostics;
    }

    public void Dispose() => _window?.Dispose();

    public FormatNode Parse() => ParseRange(new SourceRange(0, _source.Length), reportProgress: true);

    /// <summary>
    /// Builds the marker tree of a JPEG stream embedded in another container (for example Canon
    /// CNDA thumbnails). Offsets stay absolute in the underlying source, while all scans are
    /// bounded to the supplied payload range.
    /// </summary>
    internal static ImmutableArray<FormatNode> ParseEmbedded(ParseContext context, SourceRange range)
    {
        using var parser = new JpegDocumentParser(context, useWindow: false);
        return parser.ParseRange(range, reportProgress: false).Children;
    }

    private FormatNode ParseRange(SourceRange range, bool reportProgress)
    {
        _limit = range.End;
        _reportProgress = reportProgress;
        var streams = new List<JpegStream>();
        var position = range.Offset;
        SourceRange? gapBefore = null;
        long? trailingStart = null;

        while (position < _limit)
        {
            _context.ThrowIfCancellationRequested();
            var stream = ParseStream(position, gapBefore);
            streams.Add(stream);
            if (!stream.EndsAtEoi || stream.End <= position)
            {
                // An unreadable or truncated stream consumes the rest of the file; there is nothing
                // left that could start another SOI.
                break;
            }

            if (stream.End >= _limit)
            {
                position = _limit;
                break;
            }

            if (StartsAnotherStream(stream.End))
            {
                gapBefore = null;
                position = stream.End;
                continue;
            }

            var next = FindNextStreamStart(stream.End);
            if (next < 0)
            {
                trailingStart = stream.End;
                position = _limit;
                break;
            }

            // Bytes between EOI and the next SOI are unrelated filler: keep them as an explicit
            // range instead of swallowing the following image as trailing data.
            gapBefore = SourceRange.FromBounds(stream.End, next);
            position = next;
        }

        if (streams.Count == 0)
        {
            return CreateRoot(range, ImmutableArray<FormatNode>.Empty, isGrouped: false);
        }

        if (streams.Count == 1)
        {
            var children = streams[0].Children.ToBuilder();
            if (trailingStart is { } tail && tail < _limit)
            {
                AddUnparsed(
                    children,
                    tail,
                    _limit,
                    "<trailing data>",
                    DiagnosticCodes.TrailingData,
                    $"{_limit - tail} byte(s) follow the EOI marker.");
            }

            return CreateRoot(range, children.ToImmutable(), isGrouped: false);
        }

        var grouped = ImmutableArray.CreateBuilder<FormatNode>();
        for (var index = 0; index < streams.Count; index++)
        {
            var stream = streams[index];
            if (stream.GapBefore is { Length: > 0 } gap)
            {
                AddGap(grouped, gap);
            }

            grouped.Add(new FormatNode(
                string.Create(CultureInfo.InvariantCulture, $"Image[{index}]"),
                NodeKind.Container,
                SourceRange.FromBounds(stream.Start, stream.End),
                children: stream.Children,
                formatId: JpegParser.IdValue,
                stableId: string.Create(CultureInfo.InvariantCulture, $"jpeg:image:{stream.Start}")));
        }

        if (trailingStart is { } trailing && trailing < _limit)
        {
            AddUnparsed(
                grouped,
                trailing,
                _limit,
                "<trailing data>",
                DiagnosticCodes.TrailingData,
                $"{_limit - trailing} byte(s) follow the EOI marker.");
        }

        return CreateRoot(range, grouped.ToImmutable(), isGrouped: true);
    }

    private JpegStream ParseStream(long start, SourceRange? gapBefore)
    {
        var children = ImmutableArray.CreateBuilder<FormatNode>();
        var position = start;
        var seenSoi = false;
        var seenEoi = false;
        var endsAtEoi = false;

        while (position < _limit)
        {
            _context.ThrowIfCancellationRequested();
            if (_reportProgress)
            {
                _context.ReportProgress("JPEG", position, _limit);
            }

            if (!JpegMarker.TryRead(_source, position, _limit, out var marker, out var error))
            {
                AddMarkerError(children, position, marker, error);
                position = _limit;
                break;
            }

            if (marker.Code == JpegConstants.Soi)
            {
                if (seenSoi)
                {
                    _diagnostics.Warning(
                        DiagnosticCodes.InvalidSignature,
                        "A second SOI marker was found.",
                        new SourceRange(marker.Start, marker.End - marker.Start));
                }

                seenSoi = true;
            }
            else if (!seenSoi)
            {
                _diagnostics.Warning(
                    DiagnosticCodes.InvalidSignature,
                    "The JPEG stream does not start with an SOI marker.",
                    new SourceRange(marker.Start, marker.End - marker.Start));
            }

            var application = JpegConstants.IsApplication(marker.Code)
                ? JpegApplicationDispatcher.Match(_context, new SourceRange(marker.PayloadOffset, marker.PayloadLength))
                : default;
            var kind = JpegConstants.IsApplication(marker.Code)
                ? application.Kind switch
                {
                    ApplicationFormatKind.Leaf => NodeKind.Leaf,
                    ApplicationFormatKind.Container => NodeKind.Container,
                    _ => NodeKind.Unparsed,
                }
                : JpegConstants.IsKnown(marker.Code) ? NodeKind.Leaf : NodeKind.Unparsed;
            AddNode(
                children,
                JpegConstants.GetName(marker.Code),
                kind,
                marker.Start,
                marker.End,
                "jpeg:marker",
                marker.Start,
                application.Kind == ApplicationFormatKind.Container ? application.Boxes : null);
            position = marker.End;

            if (marker.Code == JpegConstants.Eoi)
            {
                seenEoi = true;
                endsAtEoi = true;
                break;
            }

            if (marker.Code == JpegConstants.Sos)
            {
                var scanStart = marker.End;
                var scanEnd = FindScanEnd(scanStart);
                if (scanEnd > scanStart)
                {
                    AddNode(children, "SCAN", NodeKind.Leaf, scanStart, scanEnd, "jpeg:scan", scanStart, null);
                }

                position = scanEnd;
            }
        }

        if (!seenSoi)
        {
            _diagnostics.Warning(
                DiagnosticCodes.InvalidSignature,
                "The JPEG stream contains no SOI marker.",
                new SourceRange(start, _limit - start));
        }

        if (!seenEoi)
        {
            _diagnostics.Warning(
                DiagnosticCodes.TruncatedChild,
                "The JPEG stream ended without an EOI marker.",
                new SourceRange(_limit, 0));
        }

        return new JpegStream(start, position, endsAtEoi, gapBefore, children.ToImmutable());
    }

    /// <summary>
    /// True when a new JPEG stream begins at <paramref name="position"/>: a run of 0xFF fill bytes
    /// followed by an SOI. Fill bytes before a marker are legal, so they are allowed here too;
    /// anything else is trailing data, not a new image.
    /// </summary>
    private bool StartsAnotherStream(long position)
    {
        Span<byte> window = stackalloc byte[512];
        var offset = position;
        var sawFill = false;
        while (offset < _limit)
        {
            var count = (int)Math.Min(window.Length, _limit - offset);
            var read = SourceRead.ReadAtMost(_source, offset, window[..count]);
            if (read == 0)
            {
                return false;
            }

            var span = window[..read];
            var index = 0;
            while (index < read && span[index] == JpegConstants.MarkerPrefix)
            {
                sawFill = true;
                index++;
            }

            if (index == read)
            {
                // The whole window is fill bytes; keep looking in the next one.
                offset += read;
                continue;
            }

            return sawFill && span[index] == JpegConstants.Soi;
        }

        return false;
    }

    /// <summary>
    /// Scans forward from <paramref name="start"/> for the next plausible JPEG stream start. Canon
    /// cameras (and some other writers) leave unrelated filler bytes between a thumbnail's EOI and
    /// the next SOI; the candidate must begin with SOI followed by a complete, known JPEG marker so
    /// random FF D8 bytes inside the filler are not mistaken for a stream.
    /// </summary>
    private long FindNextStreamStart(long start)
    {
        if (start >= _limit)
        {
            return -1;
        }

        var buffer = ArrayPool<byte>.Shared.Rent(ScanBufferSize);
        try
        {
            var position = start;
            while (position < _limit)
            {
                _context.ThrowIfCancellationRequested();
                if (_reportProgress)
                {
                    _context.ReportProgress("JPEG stream scan", position, _limit);
                }

                var count = (int)Math.Min(buffer.Length, _limit - position);
                var read = SourceRead.ReadAtMost(_source, position, buffer.AsSpan(0, count));
                if (read <= 1)
                {
                    return -1;
                }

                var span = buffer.AsSpan(0, read);
                for (var index = 0; index + 1 < read; index++)
                {
                    if (span[index] != JpegConstants.MarkerPrefix || span[index + 1] != JpegConstants.Soi)
                    {
                        continue;
                    }

                    var candidate = position + index;
                    if (IsPlausibleStreamStart(candidate))
                    {
                        return candidate;
                    }
                }

                // Overlap one byte so an FF D8 pair split across windows is still found.
                position += read - 1;
            }

            return -1;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private bool IsPlausibleStreamStart(long offset)
    {
        if (offset + 4 > _limit)
        {
            return false;
        }

        Span<byte> prefix = stackalloc byte[2];
        if (SourceRead.ReadAtMost(_source, offset, prefix) < 2
            || prefix[0] != JpegConstants.MarkerPrefix
            || prefix[1] != JpegConstants.Soi)
        {
            return false;
        }

        if (!JpegMarker.TryRead(_source, offset + 2, _limit, out var next, out _) || !next.IsComplete)
        {
            return false;
        }

        return next.Code != JpegConstants.Soi
            && (JpegConstants.IsKnown(next.Code) || JpegConstants.IsApplication(next.Code));
    }

    private void AddGap(ImmutableArray<FormatNode>.Builder children, SourceRange gap)
    {
        children.Add(new FormatNode(
            "<unparsed data>",
            NodeKind.Unparsed,
            gap,
            gap));
        _diagnostics.Warning(
            DiagnosticCodes.TrailingData,
            string.Create(
                CultureInfo.InvariantCulture,
                $"{gap.Length} byte(s) between the EOI marker and the next SOI marker."),
            gap);
    }

    private void AddMarkerError(
        ImmutableArray<FormatNode>.Builder children,
        long position,
        JpegMarker marker,
        JpegMarkerError error)
    {
        var start = error is JpegMarkerError.NotMarker or JpegMarkerError.FillOnly or JpegMarkerError.StuffedByte
            ? position
            : marker.Start;
        var end = _limit;
        var (code, message) = error switch
        {
            JpegMarkerError.NotMarker =>
                (DiagnosticCodes.InvalidSignature, "Expected a 0xFF JPEG marker prefix."),
            JpegMarkerError.FillOnly =>
                (DiagnosticCodes.TruncatedHeader, "The stream ends with 0xFF fill bytes and no marker code."),
            JpegMarkerError.StuffedByte =>
                (DiagnosticCodes.InvalidSignature, "Unexpected stuffed 0xFF00 byte outside entropy-coded data."),
            JpegMarkerError.MissingLength =>
                (DiagnosticCodes.TruncatedHeader, "The marker is missing its two-byte length field."),
            JpegMarkerError.InvalidLength =>
                (DiagnosticCodes.InvalidLength, "The segment length is smaller than the two-byte length field."),
            JpegMarkerError.Truncated =>
                (DiagnosticCodes.TruncatedPayload, "The segment extends beyond the end of the file."),
            _ => (DiagnosticCodes.TruncatedHeader, "The marker could not be read."),
        };
        AddUnparsed(children, start, end, "<unparsed data>", code, message);
    }

    private long FindScanEnd(long start)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(ScanBufferSize);
        try
        {
            var position = start;
            var candidate = -1L;
            while (position < _limit)
            {
                _context.ThrowIfCancellationRequested();
                if (_reportProgress)
                {
                    _context.ReportProgress("JPEG scan", position, _limit);
                }

                var count = (int)Math.Min(buffer.Length, _limit - position);
                var read = SourceRead.ReadAtMost(_source, position, buffer.AsSpan(0, count));
                if (read <= 0)
                {
                    return _limit;
                }

                var span = buffer.AsSpan(0, read);
                var index = 0;
                while (index < read)
                {
                    if (candidate < 0)
                    {
                        var found = span[index..].IndexOf(JpegConstants.MarkerPrefix);
                        if (found < 0)
                        {
                            break;
                        }

                        index += found;
                        candidate = position + index;
                    }

                    while (index < read && span[index] == JpegConstants.MarkerPrefix)
                    {
                        index++;
                    }

                    if (index >= read)
                    {
                        // The fill-byte run continues in the next window; keep its start.
                        break;
                    }

                    var code = span[index];
                    if (code == 0x00 || code is >= 0xD0 and <= 0xD7)
                    {
                        // Stuffed byte or restart marker: entropy data continues after it.
                        index++;
                        candidate = -1;
                        continue;
                    }

                    return candidate;
                }

                position += read;
            }

            return _limit;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private static void AddNode(
        ImmutableArray<FormatNode>.Builder children,
        string name,
        NodeKind kind,
        long start,
        long end,
        string stableIdPrefix,
        long stableOffset,
        ApplicationBoxStream? boxes)
    {
        if (start >= end)
        {
            return;
        }

        children.Add(new FormatNode(
            name,
            kind,
            SourceRange.FromBounds(start, end),
            boxes?.Range,
            boxes?.Children,
            JpegParser.IdValue,
            string.Create(
                CultureInfo.InvariantCulture,
                $"{stableIdPrefix}:{stableOffset}")));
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

    private static FormatNode CreateRoot(
        SourceRange range,
        ImmutableArray<FormatNode> children,
        bool isGrouped) =>
        new(
            "JPEG Image",
            NodeKind.Container,
            range,
            range,
            children,
            JpegParser.IdValue,
            isGrouped ? "jpeg-root:grouped" : "jpeg-root");

    private readonly record struct JpegStream(
        long Start,
        long End,
        bool EndsAtEoi,
        SourceRange? GapBefore,
        ImmutableArray<FormatNode> Children);
}
