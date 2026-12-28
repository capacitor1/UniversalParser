using UniversalParser.Core.Binary;
using UniversalParser.Core.Model;
using UniversalParser.Core.Parsing;

namespace UniversalParser.Core.Formats.BluRay;

/// <summary>
/// Blu-ray clip-information (<c>CLPI</c>) parser. A CLPI is the per-clip companion of an
/// <c>MPLS</c>: it maps source packets to presentation time, lists the program's streams and carries
/// the characteristic-point (EP map) index used for seeking. Framing follows the BDA Read-Only
/// Format; field names keep the specification's spelling.
/// </summary>
public sealed class ClpiParser : IFormatParser
{
    public const string IdValue = "clpi";
    public const string DisplayNameValue = "Blu-ray Clip Information (CLPI)";

    public string Id => IdValue;
    public string DisplayName => DisplayNameValue;
    public int ProbePriority => 940;
    public bool IsFallback => false;

    public ProbeResult Probe(IRandomAccessSource source, ParseLimits limits, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(limits);
        cancellationToken.ThrowIfCancellationRequested();
        return BluRayProbe.Check(source, BluRayConstants.ClipInfoIndicator, "HDMV", "Partial HDMV type indicator.");
    }

    public FormatNode Parse(ParseContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        context.ThrowIfCancellationRequested();
        return new ClpiDocumentParser(context).Parse();
    }

    public NodeParseResult ParseNode(ParseContext context, FormatNode node)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(node);
        context.ThrowIfCancellationRequested();
        return ClpiNodeParser.Parse(context, node);
    }
}
