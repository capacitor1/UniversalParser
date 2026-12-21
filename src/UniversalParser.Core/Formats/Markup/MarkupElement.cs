using System.Collections.Immutable;

namespace UniversalParser.Core.Formats.Markup;

/// <summary>
/// One parsed element. Only offsets and names are stored while the document is walked; text and
/// attribute values are read back from the source when the node is opened.
/// </summary>
internal sealed class MarkupElement
{
    private readonly List<MarkupChild> _children = [];

    public MarkupElement(string name, long offset)
    {
        Name = name;
        Offset = offset;
    }

    public string Name { get; }

    public long Offset { get; }

    /// <summary>End of the element, including the closing tag and any whitespace merged into it.</summary>
    public long End { get; set; }

    /// <summary>Offset just past the start tag, where the first child begins.</summary>
    public long ContentStart { get; set; }

    /// <summary>End of the last non-whitespace content byte; used to size a leaf element.</summary>
    public long ContentEnd { get; set; }

    public long StartTagLength { get; set; }

    public bool SelfClosing { get; set; }

    public bool ExplicitEndTag { get; set; }

    public bool EndTagMissing { get; set; }

    public bool UnterminatedStartTag { get; set; }

    public bool UnterminatedQuote { get; set; }

    public bool HasTextContent { get; set; }

    public List<MarkupAttribute>? Attributes { get; set; }

    public List<MarkupChild> Children => _children;

    /// <summary>True when the element has neither child elements nor non-whitespace text.</summary>
    public bool IsEmpty => _children.Count == 0 && !HasTextContent;

    /// <summary>Tree name kept verbatim so custom element and namespace prefixes survive unchanged.</summary>
    public string NodeName => Name;
}

/// <summary>A comment or CDATA run kept as its own node.</summary>
internal readonly record struct MarkupBlock(MarkupTokenKind Kind, long Offset, long Length, bool Terminated)
{
    public long End => Offset + Length;

    public string NodeName => Kind == MarkupTokenKind.CData ? "CDATA" : "Comment";
}

/// <summary>Display helpers for a node that is being opened, not for the whole document.</summary>
internal static class MarkupPresentation
{
    /// <summary>
    /// Formats an element title as <c>&lt;name&gt;</c>. Synthetic names that already carry brackets
    /// (like <c>&lt;text&gt;</c>) are returned unchanged so the title never doubles them.
    /// </summary>
    public static string Title(string name) =>
        name.StartsWith('<') ? name : $"<{name}>";

    /// <summary>
    /// Fixed comment node title. The body belongs in the field list, so the tree label stays constant
    /// no matter how long or how newline-heavy the comment is.
    /// </summary>
    public static string CommentTitle() => "Comment";

    public static ImmutableArray<MarkupAttribute> ToImmutable(List<MarkupAttribute>? attributes) =>
        attributes is null or { Count: 0 }
            ? ImmutableArray<MarkupAttribute>.Empty
            : ImmutableArray.CreateRange(attributes);
}
