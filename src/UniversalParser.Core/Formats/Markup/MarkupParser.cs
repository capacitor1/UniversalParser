using UniversalParser.Core.Binary;
using UniversalParser.Core.Model;
using UniversalParser.Core.Parsing;

namespace UniversalParser.Core.Formats.Markup;

/// <summary>
/// Markup parser for HTML, XML and SVG. Text documents are still block/container structures: every tag
/// is a block, and nesting follows the tag structure. The walk is byte-oriented and streaming, so a
/// 350 MB document is read one window at a time and never decoded as a whole.
/// </summary>
public sealed class MarkupParser : IFormatParser
{
    public const string IdValue = "markup";
    public const string DisplayNameValue = "Markup";

    public string Id => IdValue;

    public string DisplayName => DisplayNameValue;

    /// <summary>
    /// Below the binary formats: a text file that happens to start with '&lt;' must not outrank a real
    /// container signature. The dialects are distinguished by the first tag.
    /// </summary>
    public int ProbePriority => 140;

    public bool IsFallback => false;

    public ProbeResult Probe(IRandomAccessSource source, ParseLimits limits, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(limits);
        cancellationToken.ThrowIfCancellationRequested();

        var dialect = MarkupFormatting.Detect(source, out var confidence);
        if (dialect is null)
        {
            return ProbeResult.NoMatch;
        }

        return confidence >= 90
            ? ProbeResult.Strong($"{dialect} document signature.")
            : ProbeResult.Weak($"{dialect} start tag on the first line.");
    }

    public FormatNode Parse(ParseContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        context.ThrowIfCancellationRequested();

        // A byte order mark is a file marker, not content, so the walk starts after it.
        var offset = MarkupFormatting.SkipByteOrderMark(context.Source);
        using var parser = new MarkupDocumentParser(context, offset, context.Source.Length - offset);
        return parser.Parse();
    }

    public NodeParseResult ParseNode(ParseContext context, FormatNode node)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(node);
        context.ThrowIfCancellationRequested();
        return MarkupNodeParser.Parse(context, node);
    }
}
