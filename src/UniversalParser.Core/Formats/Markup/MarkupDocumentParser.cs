using System.Collections.Immutable;
using System.Globalization;
using UniversalParser.Core.Binary;
using UniversalParser.Core.Model;
using UniversalParser.Core.Parsing;

namespace UniversalParser.Core.Formats.Markup;

/// <summary>One child of an element: either a nested element or a comment/CDATA block.</summary>
internal sealed class MarkupChild
{
    private MarkupChild(MarkupElement? element, MarkupBlock block)
    {
        Element = element;
        Block = block;
    }

    public MarkupElement? Element { get; }

    public MarkupBlock Block { get; }

    public bool IsElement => Element is not null;

    public long Offset => Element?.Offset ?? Block.Offset;

    public long End => Element?.End ?? Block.Offset + Block.Length;

    public static MarkupChild ForElement(MarkupElement element) => new(element, default);

    public static MarkupChild ForBlock(MarkupBlock block) => new(null, block);

    /// <summary>Extends this child's extent to <paramref name="end"/> when the caller found more bytes.</summary>
    public void ExtendTo(long end)
    {
        if (Element is not null && Element.End < end)
        {
            Element.End = end;
        }
    }
}

/// <summary>
/// Builds the element tree for one markup document. Nesting can reach thousands of levels, so the walk,
/// the extent pass and the node construction are all iterative.
/// </summary>
/// <remarks>
/// The open-element stack is the single source of truth for nesting. Implicitly closed elements (HTML
/// allows leaving many end tags out) are popped with their end set to the byte where the next tag
/// starts, so an unclosed element never swallows the rest of the document.
/// </remarks>
internal sealed class MarkupDocumentParser : IDisposable
{
    private readonly ParseContext _context;
    private readonly DiagnosticBag _diagnostics;
    private readonly MarkupScanner _scanner;
    private readonly MarkupElement _root;
    private readonly List<MarkupElement> _open = [];
    private readonly bool _html;
    private int _elementCount;
    private int _commentCount;
    private long _textRunCount;
    private long _lastContentEnd;

    public MarkupDocumentParser(ParseContext context, long offset, long length)
    {
        ArgumentNullException.ThrowIfNull(context);
        _context = context;
        _diagnostics = context.Diagnostics;
        _scanner = new MarkupScanner(context.Source, offset, length);
        _html = MarkupFormatting.Resolve(context.Source, context.FileName) == MarkupDialect.Html;
        _root = new MarkupElement("document", offset) { ContentStart = offset, ContentEnd = offset };
        _open.Add(_root);
    }

    public void Dispose() => _scanner.Dispose();

    private MarkupElement Current => _open[^1];

    public FormatNode Parse()
    {
        var start = _scanner.Position;
        var end = _scanner.End;

        while (true)
        {
            _context.ThrowIfCancellationRequested();
            _context.ReportProgress("Markup", _scanner.Position, end);

            var token = _scanner.Next();
            switch (token.Kind)
            {
                case MarkupTokenKind.EndOfInput:
                    return Finish(start, end);

                case MarkupTokenKind.Text:
                    _textRunCount++;
                    HandleText(token);
                    break;

                case MarkupTokenKind.StartTag:
                    HandleStartTag(token);
                    break;

                case MarkupTokenKind.EndTag:
                    HandleEndTag(token);
                    break;

                default:
                    HandleBlock(token);
                    break;
            }
        }
    }

    /// <summary>
    /// Whitespace between elements is layout, not content: it extends the previous sibling so a run of
    /// indentation stays inside the element it follows instead of becoming a node of its own.
    /// </summary>
    private void HandleText(in MarkupToken token)
    {
        if (token.IsWhitespaceOnlyText(_context.Source))
        {
            var siblings = Current.Children;
            if (siblings.Count > 0)
            {
                siblings[^1].ExtendTo(token.End);
            }

            return;
        }

        Current.HasTextContent = true;
        Current.ContentEnd = Math.Max(Current.ContentEnd, token.End);
        _lastContentEnd = Math.Max(_lastContentEnd, token.End);
    }

    private void HandleStartTag(in MarkupToken token)
    {
        var name = token.Name;
        ImplicitlyClose(name, token.Offset);

        var element = new MarkupElement(name, token.Offset)
        {
            ContentStart = token.End,
            ContentEnd = token.End,
            StartTagLength = token.Length,
            SelfClosing = token.SelfClosing || (_html && MarkupConstants.IsVoid(name)),
            UnterminatedStartTag = !token.Terminated,
            UnterminatedQuote = token.UnterminatedQuote,
            Attributes = token.Attributes,
        };

        if (element.UnterminatedStartTag)
        {
            _diagnostics.Warning(
                DiagnosticCodes.TruncatedHeader,
                string.Create(CultureInfo.InvariantCulture, $"Start tag '{name}' has no closing '>'."),
                new SourceRange(token.Offset, token.Length));
        }

        if (element.UnterminatedQuote)
        {
            _diagnostics.Warning(
                DiagnosticCodes.InvalidEncoding,
                string.Create(CultureInfo.InvariantCulture, $"An attribute value in '{name}' has no closing quote."),
                new SourceRange(token.Offset, token.Length));
        }

        _elementCount++;
        Current.Children.Add(MarkupChild.ForElement(element));

        if (element.SelfClosing)
        {
            element.End = token.End;
            return;
        }

        if (_html && (MarkupConstants.IsRawText(name) || MarkupConstants.IsEscapableRawText(name)))
        {
            ConsumeRawText(element);
            return;
        }

        _open.Add(element);
    }

    /// <summary>
    /// Pops elements that HTML allows to end implicitly. <paramref name="nextTagOffset"/> becomes their
    /// end, which keeps an omitted end tag from covering the rest of the document.
    /// </summary>
    private void ImplicitlyClose(string newName, long nextTagOffset)
    {
        // Implicit closing is an HTML rule; XML requires every end tag.
        while (_html && _open.Count > 1)
        {
            var top = Current;
            if (!MarkupConstants.AllowsOmittedEndTag(top.Name))
            {
                return;
            }

            var closes = string.Equals(top.Name, newName, StringComparison.OrdinalIgnoreCase)
                || MarkupConstants.ClosesImplicitly(top.Name, newName);
            if (!closes)
            {
                return;
            }

            Pop(top, nextTagOffset, reportMissing: false);
        }
    }

    /// <summary>
    /// Consumes the body of <c>script</c>/<c>style</c>/<c>textarea</c>/<c>title</c> up to the matching end
    /// tag, so markup characters inside a script or stylesheet cannot derail the tree.
    /// </summary>
    private void ConsumeRawText(MarkupElement element)
    {
        var raw = _scanner.ReadRawText(element.Name);
        if (raw.Length > 0)
        {
            element.HasTextContent = true;
            element.ContentEnd = raw.End;
        }

        element.End = raw.End;

        var close = _scanner.Next();
        if (close.Kind == MarkupTokenKind.EndTag
            && string.Equals(close.Name, element.Name, StringComparison.OrdinalIgnoreCase))
        {
            element.ExplicitEndTag = true;
            element.End = close.End;
            return;
        }

        ReportMissingEnd(element);
    }

    private void HandleEndTag(in MarkupToken token)
    {
        var name = token.Name;

        // Walk down to the nearest matching element; anything above it stayed unclosed.
        var depth = -1;
        for (var index = _open.Count - 1; index >= 1; index--)
        {
            if (string.Equals(_open[index].Name, name, StringComparison.OrdinalIgnoreCase))
            {
                depth = index;
                break;
            }
        }

        if (depth < 0)
        {
            _diagnostics.Note(
                DiagnosticCodes.SchemaMismatch,
                string.Create(CultureInfo.InvariantCulture, $"End tag '</{name}>' has no matching start tag."),
                new SourceRange(token.Offset, token.Length));
            return;
        }

        // Close the unclosed elements above the match at the point where this end tag starts.
        while (_open.Count - 1 > depth)
        {
            Pop(Current, token.Offset, reportMissing: true);
        }

        var target = Current;
        target.ExplicitEndTag = true;
        Pop(target, token.End, reportMissing: false);
    }

    /// <summary>
    /// Removes the top of the open stack and records where its extent ends. The parent grows to cover the
    /// child, which is what makes each node cover its own subtree without a second traversal.
    /// </summary>
    private void Pop(MarkupElement element, long end, bool reportMissing)
    {
        if (_open.Count <= 1 || !ReferenceEquals(_open[^1], element))
        {
            return;
        }

        if (!element.ExplicitEndTag && reportMissing)
        {
            element.EndTagMissing = true;
            ReportMissingEnd(element);
        }

        // The element ends exactly at the caller's boundary: the end tag for an explicit close, or the
        // next tag for an implicitly closed one. Content already folded in never extends past it.
        element.End = Math.Max(end, element.ContentStart);

        _open.RemoveAt(_open.Count - 1);
        var parent = Current;
        if (parent.End < element.End)
        {
            parent.End = element.End;
        }
    }

    private void ReportMissingEnd(MarkupElement element) =>
        _diagnostics.Warning(
            DiagnosticCodes.TruncatedChild,
            string.Create(CultureInfo.InvariantCulture, $"Element '{element.Name}' has no end tag."),
            new SourceRange(element.Offset, Math.Max(1, element.StartTagLength)));

    private void HandleBlock(in MarkupToken token)
    {
        if (token.Kind is MarkupTokenKind.Comment or MarkupTokenKind.CData)
        {
            _commentCount++;
            Current.Children.Add(MarkupChild.ForBlock(
                new MarkupBlock(token.Kind, token.Offset, token.Length, token.Terminated)));
        }

        if (!token.Terminated)
        {
            _diagnostics.Warning(
                DiagnosticCodes.TruncatedHeader,
                "A comment or declaration at the end of the document is unterminated.",
                new SourceRange(token.Offset, token.Length));
        }
    }

    /// <summary>
    /// Fills the gaps between an element's children so the container payload is fully covered: the start
    /// tag, any text between children, and the closing tag become explicit nodes.
    /// </summary>
    private static ImmutableArray<FormatNode> WithFraming(
        SourceRange range,
        ImmutableArray<FormatNode> children)
    {
        var builder = ImmutableArray.CreateBuilder<FormatNode>(children.Length + 2);
        var cursor = range.Offset;

        foreach (var child in children.OrderBy(static child => child.Range.Offset))
        {
            if (child.Range.Offset > cursor)
            {
                builder.Add(Framing(cursor, child.Range.Offset));
            }

            builder.Add(child);
            if (child.Range.End > cursor)
            {
                cursor = child.Range.End;
            }
        }

        if (cursor < range.End)
        {
            builder.Add(Framing(cursor, range.End));
        }

        return builder.ToImmutable();
    }

    /// <summary>One uncovered stretch inside an element: its start tag, text run, or closing tag.</summary>
    private static FormatNode Framing(long start, long end) =>
        new(
            "<text>",
            NodeKind.Synthetic,
            SourceRange.FromBounds(start, end),
            formatId: MarkupParser.IdValue,
            stableId: string.Create(CultureInfo.InvariantCulture, $"markup:text:{start}"));

    private FormatNode Finish(long start, long end)
    {
        // Whatever is still open ends at the last byte of the document.
        var documentEnd = Math.Max(_scanner.Position, _lastContentEnd);
        while (_open.Count > 1)
        {
            var element = Current;
            element.EndTagMissing = true;
            ReportMissingEnd(element);
            element.End = Math.Max(Math.Max(element.End, element.ContentEnd), element.ContentStart);
            _open.RemoveAt(_open.Count - 1);
            var parent = Current;
            if (parent.End < element.End)
            {
                parent.End = element.End;
            }
        }

        _root.End = Math.Max(Math.Max(_root.End, documentEnd), _root.ContentStart);
        var documentRange = SourceRange.FromBounds(start, Math.Max(start, end));
        return BuildTree(documentRange);
    }

    /// <summary>
    /// Converts the element tree into nodes without recursion. Each element is converted once, after its
    /// children, and the finished child arrays are attached to the parent on the way back up.
    /// </summary>
    private FormatNode BuildTree(SourceRange documentRange)
    {
        var stableId = string.Create(
            CultureInfo.InvariantCulture,
            $"markup-root|{_elementCount}|{_commentCount}|{_textRunCount}");

        var built = new Dictionary<MarkupElement, FormatNode>(_elementCount + 1, ReferenceEqualityComparer.Instance);
        var pending = new Stack<(MarkupElement Element, int NextChild)>();
        pending.Push((_root, 0));

        while (pending.Count > 0)
        {
            var (element, next) = pending.Pop();
            if (next < element.Children.Count)
            {
                pending.Push((element, next + 1));
                var child = element.Children[next];
                if (child.IsElement)
                {
                    pending.Push((child.Element!, 0));
                }

                continue;
            }

            var children = ImmutableArray.CreateBuilder<FormatNode>(element.Children.Count);
            foreach (var child in element.Children)
            {
                if (child.IsElement)
                {
                    children.Add(built[child.Element!]);
                    continue;
                }

                var block = child.Block;
                children.Add(new FormatNode(
                    block.Kind == MarkupTokenKind.CData ? "CDATA" : "Comment",
                    NodeKind.Leaf,
                    SourceRange.FromBounds(block.Offset, Math.Max(block.Offset + 1, block.End)),
                    formatId: MarkupParser.IdValue,
                    stableId: string.Create(CultureInfo.InvariantCulture, $"markup:block:{block.Offset}")));
            }

            var isDocument = ReferenceEquals(element, _root);
            var range = isDocument
                ? documentRange
                : SourceRange.FromBounds(element.Offset, Math.Max(element.Offset + 1, element.End));
            var isLeaf = !isDocument && (_html ? MarkupConstants.IsLeafElement(element.Name) : element.Children.Count == 0 && !element.HasTextContent);
            var kind = isLeaf || children.Count == 0 ? NodeKind.Leaf : NodeKind.Container;

            // A container's children are the element bodies; the framing between them (start tag, text,
            // end tag) is filled with explicit nodes so the parent payload stays fully covered.
            var containerChildren = kind == NodeKind.Container
                ? WithFraming(range, children.ToImmutable())
                : default;

            built[element] = new FormatNode(
                isDocument ? "document" : element.Name,
                kind,
                range,
                kind == NodeKind.Container ? range : null,
                containerChildren,
                MarkupParser.IdValue,
                isDocument
                    ? stableId
                    : string.Create(
                        CultureInfo.InvariantCulture,
                        $"markup:element:{element.Offset}|{element.ContentStart}|{element.ContentEnd}"));
        }

        return built[_root];
    }
}
