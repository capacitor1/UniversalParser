using System.Buffers;
using System.Collections.Immutable;
using System.Globalization;
using UniversalParser.Core.Binary;
using UniversalParser.Core.Model;
using UniversalParser.Core.Parsing;

namespace UniversalParser.Core.Formats.Mp3;

/// <summary>
/// Builds the MPEG audio tree: optional leading ID3v2 tag, one container holding the sequential
/// frame chain, and an optional trailing ID3v1/APEv2 tag. Only 4-byte frame headers are read while
/// walking, so a 4 GB file costs one header decode per frame and no payload read. A forward scan
/// recovers from damaged frames the same way the Ogg parser recovers from page damage.
/// </summary>
internal sealed class Mp3DocumentParser : IDisposable
{
    private const int ScanBufferSize = 64 * 1024;

    private readonly ParseContext _context;
    private readonly IRandomAccessSource _source;
    private readonly BufferedReadSource? _window;
    private readonly DiagnosticBag _diagnostics;

    public Mp3DocumentParser(ParseContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        _context = context;

        // context.Source already checks cancellation before every physical read. Layering the
        // 16 MiB read-ahead window over it turns the sequential header walk into one read per
        // window instead of one per frame; cancellation is still evaluated per physical read.
        _window = context.Source.Length >= BufferedReadSource.MinimumLength
            ? new BufferedReadSource(context.Source)
            : null;
        _source = _window ?? context.Source;
        _diagnostics = context.Diagnostics;
    }

    public void Dispose() => _window?.Dispose();

    public FormatNode Parse()
    {
        var children = ImmutableArray.CreateBuilder<FormatNode>();

        // ---- leading ID3v2 tag -------------------------------------------------------------
        var position = 0L;
        var hasId3v2 = Mp3TagLocator.TryReadId3v2(_source, 0, out var id3v2);
        if (hasId3v2)
        {
            children.Add(new FormatNode(
                "ID3v2",
                NodeKind.Leaf,
                new SourceRange(id3v2.Offset, id3v2.TotalLength),
                formatId: Mp3Parser.IdValue,
                stableId: "mp3:id3v2"));
            position = id3v2.TotalLength;

            if (!id3v2.IsComplete)
            {
                _diagnostics.Warning(
                    DiagnosticCodes.TruncatedPayload,
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"The ID3v2 tag declares {id3v2.TotalLength} byte(s) but only {_source.Length - id3v2.Offset} are available."),
                    new SourceRange(id3v2.Offset, _source.Length - id3v2.Offset));
            }
        }

        // ---- trailing ID3v1/APEv2 tag ------------------------------------------------------
        var trailer = Mp3TagLocator.FindTrailer(_source, _source.Length);
        var audioEnd = trailer.Kind switch
        {
            Mp3TagLocator.TagKind.None => _source.Length,
            _ => trailer.Offset,
        };

        if (audioEnd < position)
        {
            // Tag ranges overlap: keep the audio region empty instead of inventing frames.
            audioEnd = position;
        }

        // ---- frame chain -------------------------------------------------------------------
        var audioChildren = ImmutableArray.CreateBuilder<FormatNode>();
        var audioStart = position;
        var frameCount = 0;
        var sawVbrHeader = false;
        var totalSamples = 0L;
        var totalBytes = 0L;
        var hasEstablishedStream = false;
        var streamReference = default(Mp3FrameHeader);
        while (position + Mp3Constants.FrameHeaderLength <= audioEnd)
        {
            _context.ThrowIfCancellationRequested();
            _context.ReportProgress("MP3", position, _source.Length);

            if (!Mp3FrameHeader.TryRead(_source, position, audioEnd, out var header))
            {
                var next = FindNextFrame(position + 1, audioEnd);
                if (next < 0)
                {
                    AddUnparsed(
                        audioChildren,
                        position,
                        audioEnd,
                        DiagnosticCodes.InvalidSignature,
                        $"{audioEnd - position:N0} byte(s) do not contain another valid MPEG audio frame header; the remainder is unparsed.");
                    position = audioEnd;
                    break;
                }

                AddUnparsed(
                    audioChildren,
                    position,
                    next,
                    DiagnosticCodes.InvalidSignature,
                    $"{next - position:N0} byte(s) before the next MPEG audio frame are not part of a frame.");
                position = next;
                continue;
            }

            if (!header.HasDerivableLength)
            {
                // Free-format frames have no computable length; report the header and stop.
                audioChildren.Add(BuildFrameNode(position, position + Mp3Constants.FrameHeaderLength, frameCount, isVbrHeader: false, string.Empty));
                frameCount++;
                _diagnostics.Warning(
                    DiagnosticCodes.InvalidLength,
                    "A free-format frame declares bitrate_index 0; its length is not derivable, so the frame sequence stops here.",
                    new SourceRange(position, Mp3Constants.FrameHeaderLength));
                position += Mp3Constants.FrameHeaderLength;
                break;
            }

            if (!header.IsFreeFormat && hasEstablishedStream && !header.IsSameStream(streamReference))
            {
                // Version/layer/sampling cannot change inside one stream, so a lone mismatching header
                // is a false sync. A coherent chain starting here is a genuinely concatenated stream
                // and is adopted instead of being thrown away.
                if (Mp3Parser.TryFindFrameChain(_source, position, audioEnd, out var nextStream))
                {
                    streamReference = nextStream;
                }
                else
                {
                    var next = FindNextFrame(position + 1, audioEnd);
                    if (next < 0)
                    {
                        AddUnparsed(
                            audioChildren,
                            position,
                            audioEnd,
                            DiagnosticCodes.InvalidSignature,
                            $"{audioEnd - position:N0} byte(s) do not continue the established MPEG stream; the remainder is unparsed.");
                        position = audioEnd;
                        break;
                    }

                    AddUnparsed(
                        audioChildren,
                        position,
                        next,
                        DiagnosticCodes.InvalidSignature,
                        $"{next - position:N0} byte(s) contain a frame header that disagrees with the established stream and are not part of a frame.");
                    position = next;
                    continue;
                }
            }

            if (!hasEstablishedStream)
            {
                hasEstablishedStream = true;
                streamReference = header;
            }

            var frameEnd = position + header.FrameLength;
            if (frameEnd > audioEnd)
            {
                audioChildren.Add(BuildFrameNode(position, audioEnd, frameCount, isVbrHeader: false, string.Empty));
                frameCount++;
                _diagnostics.Warning(
                    DiagnosticCodes.TruncatedPayload,
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"The frame at offset {position} declares {header.FrameLength} byte(s) but only {audioEnd - position} remain."),
                    SourceRange.FromBounds(position, audioEnd));
                position = audioEnd;
                break;
            }

            // The very first frame may carry a Xing/Info/VBR header instead of audio samples.
            var vbrKind = Mp3VbrHeader.Detect(_source, header, frameEnd);
            var isVbr = vbrKind != Mp3VbrHeader.Kind.None;
            if (isVbr && !sawVbrHeader)
            {
                sawVbrHeader = true;
                audioChildren.Add(BuildFrameNode(
                    position,
                    frameEnd,
                    frameCount,
                    isVbrHeader: true,
                    FormatVbrKind(vbrKind)));
            }
            else
            {
                audioChildren.Add(BuildFrameNode(position, frameEnd, frameCount, isVbrHeader: false, string.Empty));
            }

            frameCount++;
            totalSamples += header.SamplesPerFrame;
            totalBytes += header.FrameLength;
            position = frameEnd;
        }

        if (frameCount > 0)
        {
            var audioRange = SourceRange.FromBounds(audioChildren[0].Range.Offset, audioChildren[^1].Range.End);
            children.Add(new FormatNode(
                "AudioFrames",
                NodeKind.Container,
                audioRange,
                audioRange,
                audioChildren.ToImmutable(),
                Mp3Parser.IdValue,
                "mp3:audio"));
        }

        if (frameCount == 0)
        {
            ExplainMissingFrames(children, hasId3v2, id3v2, audioStart, audioEnd);
        }

        // ---- trailing tag node -------------------------------------------------------------
        if (trailer.Kind != Mp3TagLocator.TagKind.None)
        {
            children.Add(new FormatNode(
                Mp3TagLocator.Describe(trailer.Kind),
                NodeKind.Leaf,
                new SourceRange(trailer.Offset, trailer.Length),
                formatId: Mp3Parser.IdValue,
                stableId: string.Create(CultureInfo.InvariantCulture, $"mp3:trailer:{trailer.Kind}")));
        }

        var range = new SourceRange(0, _source.Length);
        return new FormatNode(
            Mp3Parser.DisplayNameValue,
            NodeKind.Container,
            range,
            range,
            children.ToImmutable(),
            Mp3Parser.IdValue,
            "mp3-root");
    }

    /// <summary>
    /// Handles a file that carries an ID3v2 tag but no audio frames. The tag stays selectable (that
    /// is the whole point of an "ID3 dump" or of a tagged file whose payload is not MPEG audio), and
    /// the bytes after it are kept visible as one explicit trailing-data node so the root never hides
    /// them. A file that is only a tag produces just the tag node and no warning.
    /// </summary>
    private void ExplainMissingFrames(
        ImmutableArray<FormatNode>.Builder children,
        bool hasId3v2,
        Mp3TagLocator.Id3v2Tag id3v2,
        long audioStart,
        long audioEnd)
    {
        if (hasId3v2 && id3v2.TotalLength >= _source.Length)
        {
            // "ID3 dump": the tag is the whole file, which the probe reports as Weak. Nothing is
            // wrong with it, so no warning is emitted.
            return;
        }

        if (audioStart < audioEnd)
        {
            // The frame walk already reported why these bytes are not frames; this node only makes
            // the range visible.
            children.Add(new FormatNode(
                "<trailing data>",
                NodeKind.Unparsed,
                SourceRange.FromBounds(audioStart, audioEnd)));
        }
        else
        {
            // Tag (plus maybe a trailer) covers the whole file: a complete tag dump, not a defect.
            return;
        }

        _diagnostics.Warning(
            DiagnosticCodes.TruncatedChild,
            hasId3v2
                ? "No MPEG audio frame was found; only the ID3 tag(s) were parsed."
                : "No MPEG audio frame was found; the file may be truncated or may not be MPEG audio.",
            new SourceRange(0, _source.Length));
    }

    private static string FormatVbrKind(Mp3VbrHeader.Kind kind) => kind switch
    {
        Mp3VbrHeader.Kind.Xing => "Xing",
        Mp3VbrHeader.Kind.Info => "Info",
        Mp3VbrHeader.Kind.Vbri => "VBRI",
        _ => string.Empty,
    };

    private static FormatNode BuildFrameNode(
        long start,
        long end,
        int index,
        bool isVbrHeader,
        string vbrKind) =>
        new(
            isVbrHeader ? "VbrHeader" : string.Create(CultureInfo.InvariantCulture, $"Frame[{index}]"),
            NodeKind.Leaf,
            SourceRange.FromBounds(start, end),
            formatId: Mp3Parser.IdValue,
            stableId: isVbrHeader
                ? string.Create(CultureInfo.InvariantCulture, $"mp3:vbr:{vbrKind}:{start}")
                : string.Create(CultureInfo.InvariantCulture, $"mp3:frame:{start}"));

    /// <summary>
    /// Scans forward for the next plausible frame start. A candidate is accepted only when
    /// <see cref="Mp3Parser.TryFindFrameChain"/> confirms a coherent chain, which keeps a stray
    /// 0xFF byte pair from splitting the chain.
    /// </summary>
    private long FindNextFrame(long start, long audioEnd)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(ScanBufferSize);
        try
        {
            var position = start;
            while (position + Mp3Constants.FrameHeaderLength <= audioEnd)
            {
                _context.ThrowIfCancellationRequested();
                _context.ReportProgress("MP3 scan", position, _source.Length);

                var count = (int)Math.Min(buffer.Length, audioEnd - position);
                var read = SourceRead.ReadAtMost(_source, position, buffer.AsSpan(0, count));
                if (read < Mp3Constants.FrameHeaderLength)
                {
                    return -1;
                }

                var span = buffer.AsSpan(0, read);
                var searchFrom = 0;
                while (searchFrom < span.Length - 1)
                {
                    var index = span[searchFrom..].IndexOf((byte)0xFF);
                    if (index < 0)
                    {
                        break;
                    }

                    var candidate = searchFrom + index;
                    if (candidate + Mp3Constants.FrameHeaderLength > read)
                    {
                        break;
                    }

                    if (HasValidChain(position + candidate, audioEnd))
                    {
                        return position + candidate;
                    }

                    searchFrom = candidate + 1;
                }

                // Keep one byte of overlap so a sync word split across the buffer edge is not lost.
                position += Math.Max(1, read - (Mp3Constants.FrameHeaderLength - 1));
            }

            return -1;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private bool HasValidChain(long candidate, long audioEnd) =>
        Mp3Parser.TryFindFrameChain(_source, candidate, audioEnd, out _);

    private void AddUnparsed(
        ImmutableArray<FormatNode>.Builder children,
        long start,
        long end,
        string code,
        string message)
    {
        if (start < end)
        {
            children.Add(new FormatNode(
                "<unparsed data>",
                NodeKind.Unparsed,
                SourceRange.FromBounds(start, end)));
        }

        _diagnostics.Warning(code, message, SourceRange.FromBounds(start, end));
    }
}
