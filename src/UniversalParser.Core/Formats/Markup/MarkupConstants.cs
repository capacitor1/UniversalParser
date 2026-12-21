using System.Collections.Frozen;
using System.Globalization;

namespace UniversalParser.Core.Formats.Markup;

/// <summary>
/// Constants for the markup family (HTML, XML, SVG). Tag names are never enumerated: any name the
/// document uses is accepted, so custom elements and namespaced XML work without a table.
/// </summary>
internal static class MarkupConstants
{
    /// <summary>Void elements from the HTML living standard; they never have an end tag.</summary>
    private static readonly FrozenSet<string> VoidElements = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "area", "base", "br", "col", "embed", "hr", "img", "input", "link", "meta", "param", "source",
        "track", "wbr", "basefont", "bgsound", "frame", "keygen",
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>Elements whose content is raw text: no tags are recognised inside them.</summary>
    private static readonly FrozenSet<string> RawTextElements = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "script", "style",
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>Elements whose content is escaped text but may still hold markup-like characters.</summary>
    private static readonly FrozenSet<string> EscapableRawTextElements = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "textarea", "title",
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Elements that implicitly close an open element of the same name. HTML permits omitting these
    /// end tags, so a missing close is normal usage rather than an error.
    /// </summary>
    private static readonly FrozenSet<string> OptionalEndTag = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "p", "li", "dt", "dd", "tr", "td", "th", "thead", "tbody", "tfoot", "option", "optgroup",
        "colgroup", "caption", "rt", "rp", "head", "body", "html",
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    public static bool IsVoid(string name) => VoidElements.Contains(name);

    /// <summary>Whether an element is always a leaf node: void elements never have content.</summary>
    public static bool IsLeafElement(string name) => VoidElements.Contains(name);

    /// <summary>
    /// Which open elements a new start tag implicitly closes, beyond its own name. HTML permits leaving
    /// these end tags out, so a missing close there is normal markup rather than an error.
    /// </summary>
    public static bool ClosesImplicitly(string openName, string newName) =>
        (openName, newName) switch
        {
            ("head", "body") or ("head", "html") => true,
            ("body", "html") => true,
            ("p", _) => newName is "div" or "ul" or "ol" or "table" or "section" or "article" or "header"
                or "footer" or "nav" or "aside" or "h1" or "h2" or "h3" or "h4" or "h5" or "h6" or "pre"
                or "blockquote" or "form" or "hr" or "address" or "fieldset",
            ("li", "li") => true,
            ("dt", "dt") or ("dt", "dd") or ("dd", "dd") or ("dd", "dt") => true,
            ("td", _) => newName is "td" or "th" or "tr" or "tbody" or "tfoot" or "thead",
            ("th", _) => newName is "td" or "th" or "tr" or "tbody" or "tfoot" or "thead",
            ("tr", "tr") => true,
            ("thead", _) or ("tbody", _) or ("tfoot", _) => newName is "tbody" or "tfoot" or "thead",
            ("option", "option") or ("optgroup", "optgroup") => true,
            _ => false,
        };

    public static bool IsRawText(string name) => RawTextElements.Contains(name);

    public static bool IsEscapableRawText(string name) => EscapableRawTextElements.Contains(name);

    public static bool AllowsOmittedEndTag(string name) => OptionalEndTag.Contains(name);

    /// <summary>Node name for a tag, used verbatim so custom element names survive unchanged.</summary>
    public static string TagNodeName(string name) => name;

    /// <summary>True when the byte can start a tag name (ASCII letter).</summary>
    public static bool IsNameStart(byte value) => value is >= (byte)'a' and <= (byte)'z' or >= (byte)'A' and <= (byte)'Z';

    /// <summary>
    /// Name characters, including the colon that XML namespaces use and the characters HTML allows in
    /// custom element names.
    /// </summary>
    public static bool IsNameChar(byte value) =>
        value is >= (byte)'a' and <= (byte)'z'
            or >= (byte)'A' and <= (byte)'Z'
            or >= (byte)'0' and <= (byte)'9'
            or (byte)'-' or (byte)'_' or (byte)'.' or (byte)':';

    /// <summary>Whitespace as HTML and XML define it for tag syntax.</summary>
    public static bool IsSpace(byte value) => value is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n' or 0x0C;

    public static string FormatCount(long value) => value.ToString("N0", CultureInfo.InvariantCulture);
}
