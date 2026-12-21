using UniversalParser.Core.Binary;
using UniversalParser.Core.Model;
using UniversalParser.Core.Parsing;

namespace UniversalParser.Core.Formats.Clip;

/// <summary>
/// CLIP STUDIO PAINT (.clip) parser. A clip file is a big-endian chunk container whose last large
/// chunk holds a complete SQLite database; the pixel tiles live in the external chunks before it.
/// The tree exposes the container, the database summary and the tile structure, but never decodes
/// pixels, vectors, text objects or 3D scenes.
/// </summary>
public sealed class ClipParser : IFormatParser
{
    public const string IdValue = "clip";
    public const string DisplayNameValue = "CLIP STUDIO PAINT (CLIP)";

    public string Id => IdValue;
    public string DisplayName => DisplayNameValue;

    /// <summary>
    /// An eight-byte signature plus a 40-byte head chunk with a fixed format value is a magic-only
    /// decision, so this sits just above the structural-heuristic formats and below ISOBMFF.
    /// </summary>
    public int ProbePriority => 168;

    public bool IsFallback => false;

    public ProbeResult Probe(IRandomAccessSource source, ParseLimits limits, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(limits);
        cancellationToken.ThrowIfCancellationRequested();

        if (source.Length < ClipConstants.FileHeaderLength || !ClipChunkReader.HasMagic(source))
        {
            return ProbeResult.NoMatch;
        }

        // The signature alone is distinctive, but a real clip always continues with a head chunk. The
        // head chunk is checked only when it fits, so a truncated file keeps a weak match.
        var (declaredLength, firstChunkOffset) = ClipChunkReader.ReadFileHeader(source);
        if (firstChunkOffset != ClipConstants.FileHeaderLength)
        {
            return ProbeResult.Weak("'CSFCHUNK' with an unexpected first chunk offset.");
        }

        if (declaredLength != 0 && declaredLength != (ulong)source.Length)
        {
            return ProbeResult.Weak("'CSFCHUNK' whose declared size differs from the file size.");
        }

        Span<byte> head = stackalloc byte[ClipConstants.ChunkHeaderLength];
        if (source.Length < ClipConstants.FileHeaderLength + ClipConstants.ChunkHeaderLength
            || SourceRead.ReadAtMost(source, ClipConstants.FileHeaderLength, head) < head.Length)
        {
            return ProbeResult.Weak("'CSFCHUNK' with no readable chunk header.");
        }

        return head[..8].SequenceEqual("CHNKHead"u8)
            ? ProbeResult.Strong("'CSFCHUNK' header followed by a 'CHNKHead' chunk.")
            : ProbeResult.Weak("'CSFCHUNK' without a 'CHNKHead' chunk.");
    }

    public FormatNode Parse(ParseContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        context.ThrowIfCancellationRequested();
        return new ClipDocumentParser(context).Parse();
    }

    public NodeParseResult ParseNode(ParseContext context, FormatNode node)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(node);
        context.ThrowIfCancellationRequested();
        return ClipNodeParser.Parse(context, node);
    }
}
