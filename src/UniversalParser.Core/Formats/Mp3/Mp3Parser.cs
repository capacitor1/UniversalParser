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
    public int ProbePriority => 690;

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
            // An ID3v2 tag is shared metadata, not a codec signature: FLAC, AIFF and WAV files can
            // carry one too. It only becomes MP3 evidence when a coherent frame chain follows it.
            return ProbeId3v2(source, cancellationToken);
        }

        // No tag: the file must start with a frame chain. Three headers that agree on version, layer
        // and sampling frequency are required; see TryFindFrameChain.
        return TryFindFrameChain(source, 0, source.Length, out _)
            ? ProbeResult.Strong("A chain of MPEG audio frame headers.")
            : ProbeResult.NoMatch;
    }

    /// <summary>
    /// Classifies a file that opens with an ID3v2 tag. Strong only when a coherent MPEG audio frame
    /// chain follows. A well-formed tag that is not followed by audio is Weak: the tag itself is
    /// real, parseable metadata (an "ID3 dump" or a tag written in front of unrelated data), so the
    /// tag must stay selectable instead of falling back to Raw. A malformed tag is not evidence of
    /// anything and yields NoMatch.
    /// </summary>
    private static ProbeResult ProbeId3v2(
        IRandomAccessSource source,
        CancellationToken cancellationToken)
    {
        if (!Mp3TagLocator.TryReadId3v2(source, 0, out var tag))
        {
            return ProbeResult.NoMatch;
        }

        if (HasFrameAfterId3v2(source, tag, cancellationToken))
        {
            return ProbeResult.Strong("ID3v2 tag followed by a chain of MPEG audio frame headers.");
        }

        if (tag.TotalLength >= source.Length)
        {
            return ProbeResult.Weak("ID3v2 tag with no audio bytes; the codec is unknown.");
        }

        return tag.IsComplete
            ? ProbeResult.Weak("ID3v2 tag not followed by MPEG audio frames; the tag is parsed alone.")
            : ProbeResult.NoMatch;
    }

    /// <summary>
    /// Walks <see cref="Mp3Constants.RequiredChainLength"/> consecutive frames from
    /// <paramref name="offset"/> and reports the first one. A chain is accepted only when every
    /// header has a derivable length and all headers agree on MPEG version, layer and sampling
    /// frequency. That agreement is what distinguishes real audio from a stray 11-bit sync pattern,
    /// which FLAC frame headers and other high-entropy bitstreams can produce.
    /// </summary>
    internal static bool TryFindFrameChain(
        IRandomAccessSource source,
        long offset,
        long limit,
        out Mp3FrameHeader first)
    {
        first = default;
        var position = offset;
        for (var index = 0; index < Mp3Constants.RequiredChainLength; index++)
        {
            if (!Mp3FrameHeader.TryRead(source, position, limit, out var header)
                || !header.HasDerivableLength
                || (index > 0 && !header.IsSameStream(first)))
            {
                return false;
            }

            if (index == 0)
            {
                first = header;
            }

            position += header.FrameLength;
        }

        return true;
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

    /// <summary>
    /// Confirms that the audio area after an ID3v2 tag starts with a coherent frame chain. Leading
    /// zero fill is allowed because tags are frequently padded; the walk is bounded by the first
    /// 4 KiB so a padded tag cannot turn into an unbounded read.
    /// </summary>
    private static bool HasFrameAfterId3v2(
        IRandomAccessSource source,
        Mp3TagLocator.Id3v2Tag tag,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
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

        return TryFindFrameChain(source, position, source.Length, out _);
    }
}
