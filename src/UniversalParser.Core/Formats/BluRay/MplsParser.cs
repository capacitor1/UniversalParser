using UniversalParser.Core.Binary;
using UniversalParser.Core.Model;
using UniversalParser.Core.Parsing;

namespace UniversalParser.Core.Formats.BluRay;

/// <summary>
/// Blu-ray playlist (<c>MPLS</c>) parser. Framing follows the BDA Blu-ray Disc Read-Only Format
/// (header 5.3, PlayList 5.4, PlayListMark 5.5); field names keep the specification's spelling.
/// The tree is built from framing only, so payload fields appear when a node is selected.
/// </summary>
public sealed class MplsParser : IFormatParser
{
    public const string IdValue = "mpls";
    public const string DisplayNameValue = "Blu-ray Playlist (MPLS)";

    public string Id => IdValue;
    public string DisplayName => DisplayNameValue;
    public int ProbePriority => 950;
    public bool IsFallback => false;

    public ProbeResult Probe(IRandomAccessSource source, ParseLimits limits, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(limits);
        cancellationToken.ThrowIfCancellationRequested();
        return BluRayProbe.Check(source, BluRayConstants.PlayListIndicator, "MPLS", "Partial MPLS type indicator.");
    }

    public FormatNode Parse(ParseContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        context.ThrowIfCancellationRequested();
        return new MplsDocumentParser(context).Parse();
    }

    public NodeParseResult ParseNode(ParseContext context, FormatNode node)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(node);
        context.ThrowIfCancellationRequested();
        return MplsNodeParser.Parse(context, node);
    }
}
