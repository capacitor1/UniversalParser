using UniversalParser.Core.Binary;
using UniversalParser.Core.Model;
using UniversalParser.Core.Parsing;

namespace UniversalParser.Core.Formats.Mp3;

/// <summary>
/// MPEG audio (MP3) parser. The tree is an optional ID3v2 tag, the sequential frame chain, and an
/// optional trailing ID3v1/APEv2 tag. Frame headers are decoded one at a time; the compressed
/// payload is never read or decoded.
/// </summary>
public sealed class Mp3Parser : IFormatParser
{
    public const string IdValue = "mp3";
    public const string DisplayNameValue = "MPEG Audio Layer III";

    public string Id => IdValue;
    public string DisplayName => DisplayNameValue;

    /// <summary>
    /// Below the magic formats: MP3 has no mandatory signature (a file may start directly with a
    /// frame or with ID3v2), so the probe has to validate a frame header chain.
    /// </summary>
    public int ProbePriority => 115;

    public bool IsFallback => false;

    public ProbeResult Probe(IRandomAccessSource source, ParseLimits limits, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(limits);
        cancellationToken.ThrowIfCancellationRequested();

        if (source.Length < Mp3Constants.FrameHeaderLength)
        {
            return ProbeResult.NoMatch;
        }

        Span<byte> header = stackalloc byte[Mp3Constants.Id3v2HeaderLength];
        var count = (int)Math.Min(source.Length, header.Length);
        var read = SourceRead.ReadAtMost(source, 0, header[..count]);
        if (read >= 3 && header[..3].SequenceEqual(Mp3Constants.Id3v2Identifier))
        {
            // An ID3v2 tag proves "audio container with ID3", but not which codec. Confirm with a
            // side-agnostic frame check right after the tag before claiming a strong match.
            return HasFrameAfterId3v2(source, header[3], cancellationToken)
                ? ProbeResult.Strong("ID3v2 tag followed by an MPEG audio frame.")
                : ProbeResult.Weak("ID3v2 tag without a confirmed MPEG audio frame.");
        }

        // No tag: the file must start with a frame. Requiring two chained headers keeps random
        // high-entropy data from matching.
        if (Mp3FrameHeader.TryRead(source, 0, source.Length, out var first) && first.FrameLength > 0
            && Mp3FrameHeader.TryRead(source, first.FrameLength, source.Length, out var second)
            && second.FrameLength > 0)
        {
            return ProbeResult.Strong("Two chained MPEG audio frame headers.");
        }

        return ProbeResult.NoMatch;
    }

    public FormatNode Parse(ParseContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        context.ThrowIfCancellationRequested();
        using var parser = new Mp3DocumentParser(context);
        return parser.Parse();
    }

    public NodeParseResult ParseNode(ParseContext context, FormatNode node)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(node);
        context.ThrowIfCancellationRequested();
        return Mp3NodeParser.Parse(context, node);
    }

    private static bool HasFrameAfterId3v2(
        IRandomAccessSource source,
        byte major,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!Mp3TagLocator.TryReadId3v2(source, 0, out var tag))
        {
            return false;
        }

        // Padding-free tags are the norm, but a tag followed by zero fill is also common. Walk past
        // zero bytes before checking, bounded by the first 4 KiB.
        var position = tag.TotalLength;
        if (position >= source.Length)
        {
            return false;
        }

        var limit = Math.Min(source.Length, position + 4096);
        Span<byte> probe = stackalloc byte[4];
        while (position + probe.Length <= limit)
        {
            if (SourceRead.ReadAtMost(source, position, probe) < probe.Length)
            {
                return false;
            }

            if (probe.IndexOfAnyExcept((byte)0) >= 0)
            {
                break;
            }

            position++;
        }

        _ = major;
        return Mp3FrameHeader.TryRead(source, position, source.Length, out var frame) && frame.FrameLength > 0;
    }
}
