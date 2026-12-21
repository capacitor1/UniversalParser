using System.Globalization;
using UniversalParser.Core.Binary;
using UniversalParser.Core.Model;
using UniversalParser.Core.Parsing;

namespace UniversalParser.Core.Formats.Markup;

/// <summary>
/// Re-reads one markup node on demand. An element node reports its start tag, its attributes, and a
/// bounded text summary; a comment node reports its body. Nothing is cached between nodes.
/// </summary>
internal static class MarkupNodeParser
{
    private const int AttributeTextLimit = 512;
    private const int CommentTextLimit = 2048;

    public static NodeParseResult Parse(ParseContext context, FormatNode node)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(node);

        var stableId = node.StableId ?? string.Empty;
        if (stableId.StartsWith("markup-root|", StringComparison.Ordinal))
        {
            return ParseRoot(context, node);
        }

        if (stableId.StartsWith("markup:block:", StringComparison.Ordinal))
        {
            return ParseBlock(context, node);
        }

        return ParseElement(context, node);
    }

    private static NodeParseResult ParseRoot(ParseContext context, FormatNode node)
    {
        var fields = context.CreateFieldList();
        fields.Derived("<FileSize>", node.Range.Length, node.Range);

        var parts = (node.StableId ?? string.Empty).Split('|');
        if (parts.Length >= 4
            && int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var elements)
            && int.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out var comments)
            && long.TryParse(parts[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out var textRuns))
        {
            fields.Derived("<ElementCount>", elements, node.Range);
            fields.Derived("<CommentCount>", comments, node.Range);
            fields.Derived("<TextRunCount>", textRuns, node.Range);
        }

        fields.Derived("<Dialect>", MarkupFormatting.Resolve(context.Source, context.FileName).ToString(), node.Range);

        var encoding = MarkupEncoding.Resolve(context.Source, out var encodingSource);
        fields.Derived("<Encoding>", $"{encoding.WebName} ({encodingSource})", node.Range);

        return Result(node, fields, "document");
    }

    private static NodeParseResult ParseElement(ParseContext context, FormatNode node)
    {
        var fields = context.CreateFieldList();

        // The node range starts at the element's '<', so the start tag is re-read from there.
        var maybeStartTag = MarkupTagReader.ReadStartTag(context, node, out var warning);
        if (maybeStartTag is not { } startTag)
        {
            fields.Derived("<UnparsedLength>", node.Range.Length, node.Range);
            if (warning is not null)
            {
                fields.Note(warning, node.Range, DiagnosticCodes.InvalidSignature);
            }

            return Result(node, fields, MarkupPresentation.Title(node.Name));
        }

        fields.Raw("name", startTag.Name, new SourceRange(startTag.Offset + 1, Math.Max(1, startTag.Name.Length)));

        foreach (var attribute in startTag.Attributes)
        {
            var value = attribute.Value.Length > AttributeTextLimit
                ? attribute.Value[..AttributeTextLimit] + "…"
                : attribute.Value;
            fields.Raw(
                attribute.Name,
                attribute.Quoted
                    ? string.Create(CultureInfo.InvariantCulture, $"\"{value}\"")
                    : value,
                new SourceRange(startTag.Offset, startTag.Length));
        }

        fields.Derived("<AttributeCount>", startTag.Attributes.Count, node.Range);
        fields.Derived("<ContentLength>", Math.Max(0, node.Range.Length - startTag.Length), node.Range);

        if (startTag.Void || startTag.SelfClosing)
        {
            fields.Derived("<SelfClosing>", startTag.Void ? "yes (void element)" : "yes", node.Range);
        }

        if (startTag.Unterminated)
        {
            fields.Warning(
                DiagnosticCodes.TruncatedHeader,
                "The start tag has no closing '>'.",
                node.Range);
        }

        if (startTag.UnterminatedQuote)
        {
            fields.Warning(
                DiagnosticCodes.InvalidEncoding,
                "An attribute value has no closing quote.",
                node.Range);
        }

        if (warning is not null)
        {
            fields.Note(warning, node.Range, DiagnosticCodes.InvalidSignature);
        }

        // Text content is summarised, not decoded as markup: base64 and long bodies stay lengths.
        if (node.Children.Length == 0)
        {
            AppendTextSummary(context, fields, node, startTag);
        }

        return Result(node, fields, MarkupPresentation.Title(node.Name));
    }

    /// <summary>
    /// Summarises the leaf text of an element. A base64-looking body is reported by length only, which
    /// keeps a 5 MB embedded image from filling the field list.
    /// </summary>
    private static void AppendTextSummary(
        ParseContext context,
        FieldList fields,
        FormatNode node,
        in MarkupStartTag startTag)
    {
        // The element range ends past the closing tag (and any whitespace merged into it), so the text
        // extent comes from the builder rather than from the node range.
        var contentStart = startTag.Offset + startTag.Length;
        var contentEnd = ResolveContentEnd(node, contentStart);
        if (contentEnd <= contentStart)
        {
            return;
        }

        var length = contentEnd - contentStart;
        var limit = Math.Min(context.Limits.MaxStringBytes, CommentTextLimit);
        var encoding = MarkupEncoding.Resolve(context.Source, out _);
        var (text, truncated, byteLength) = MarkupFormatting.ReadText(
            context.Source, contentStart, length, limit, encoding, out var invalidEncoding);
        fields.Derived("<TextLength>", byteLength, node.Range);
        if (invalidEncoding)
        {
            fields.Warning(
                DiagnosticCodes.InvalidEncoding,
                "The text is not valid for the document encoding; raw bytes are shown.",
                node.Range);
        }

        if (MarkupFormatting.LooksLikeBase64(SampleBytes(context.Source, contentStart, length), length))
        {
            fields.Raw("content", string.Create(CultureInfo.InvariantCulture, $"base64, {byteLength:N0} byte(s)"), node.Range);
            return;
        }

        if (text.Length == 0)
        {
            return;
        }

        fields.Raw("content", text, new SourceRange(contentStart, byteLength));
        if (truncated)
        {
            fields.Warning(
                DiagnosticCodes.LimitString,
                "The text is longer than the display limit; only the prefix is shown.",
                node.Range);
        }
    }

    /// <summary>
    /// Reads the text extent recorded in the node's stable id. Falls back to trimming a trailing closing
    /// tag when the id carries no such record.
    /// </summary>
    private static long ResolveContentEnd(FormatNode node, long contentStart)
    {
        var stableId = node.StableId ?? string.Empty;
        var separator = stableId.LastIndexOf('|');
        if (separator > 0
            && long.TryParse(
                stableId.AsSpan(separator + 1),
                NumberStyles.Integer,
                CultureInfo.InvariantCulture,
                out var recorded)
            && recorded >= contentStart)
        {
            return Math.Min(recorded, node.Range.End);
        }

        return Math.Max(contentStart, node.Range.End);
    }

    private static ReadOnlySpan<byte> SampleBytes(IRandomAccessSource source, long offset, long length)
    {
        var take = (int)Math.Min(length, 4096);
        var buffer = new byte[take];
        var read = SourceRead.ReadAtMost(source, offset, buffer);
        return buffer.AsSpan(0, Math.Max(0, read));
    }

    private static NodeParseResult ParseBlock(ParseContext context, FormatNode node)
    {
        var fields = context.CreateFieldList();
        var isCData = node.Name == "CDATA";
        var openLength = isCData ? 9 : 4;
        var closeLength = isCData ? 3 : 3;

        var bodyStart = node.Range.Offset + openLength;
        var bodyEnd = node.Range.End - closeLength;
        if (bodyEnd <= bodyStart)
        {
            bodyStart = Math.Min(bodyStart, node.Range.End);
            bodyEnd = node.Range.End;
        }

        var length = Math.Max(0, bodyEnd - bodyStart);
        var limit = Math.Min(context.Limits.MaxStringBytes, CommentTextLimit);
        var encoding = MarkupEncoding.Resolve(context.Source, out _);
        var (text, truncated, byteLength) = MarkupFormatting.ReadText(
            context.Source, bodyStart, length, limit, encoding, out var invalidEncoding);

        fields.Derived("<TextLength>", byteLength, node.Range);
        if (invalidEncoding)
        {
            fields.Warning(
                DiagnosticCodes.InvalidEncoding,
                "The text is not valid for the document encoding; raw bytes are shown.",
                node.Range);
        }

        // Line breaks are escaped so the field stays on one display row.
        fields.Raw(isCData ? "cdata" : "comment", text, new SourceRange(bodyStart, byteLength));
        if (truncated)
        {
            fields.Warning(
                DiagnosticCodes.LimitString,
                "The text is longer than the display limit; only the prefix is shown.",
                node.Range);
        }

        return Result(node, fields, isCData ? "CDATA" : MarkupPresentation.CommentTitle());
    }

    private static NodeParseResult Result(FormatNode node, FieldList fields, string? title = null) =>
        new(
            title ?? node.Name,
            node.Range,
            node.Range,
            fields.ToImmutable(),
            [.. fields.Diagnostics]);
}

/// <summary>Start tag re-read from the source, used by the node parser.</summary>
internal readonly record struct MarkupStartTag(
    string Name,
    long Offset,
    int Length,
    List<MarkupAttribute> Attributes,
    bool Void,
    bool SelfClosing,
    bool Unterminated,
    bool UnterminatedQuote);

/// <summary>Re-reads a start tag from the source without walking the rest of the document.</summary>
internal static class MarkupTagReader
{
    public static MarkupStartTag? ReadStartTag(ParseContext context, FormatNode node, out string? warning)
    {
        warning = null;
        if (node.Range.Length < 3)
        {
            return null;
        }

        using var scanner = new MarkupScanner(context.Source, node.Range.Offset, Math.Min(node.Range.Length, 1 << 20));
        var token = scanner.Next();
        if (token.Kind != MarkupTokenKind.StartTag)
        {
            warning = "The range does not start with a start tag.";
            return null;
        }

        return new MarkupStartTag(
            token.Name,
            token.Offset,
            (int)Math.Min(token.Length, int.MaxValue),
            token.Attributes ?? [],
            MarkupConstants.IsVoid(token.Name),
            token.SelfClosing,
            !token.Terminated,
            token.UnterminatedQuote);
    }
}
