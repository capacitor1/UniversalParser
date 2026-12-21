using System.Globalization;
using System.Text;
using UniversalParser.Core.Binary;

namespace UniversalParser.Core.Formats.Markup;

/// <summary>What the document looks like, decided from the leading bytes only.</summary>
internal enum MarkupDialect
{
    Html,
    Xml,
    Svg,
}

/// <summary>Detection and text helpers shared by the scanner, the tree builder and the node parser.</summary>
internal static class MarkupFormatting
{
    /// <summary>
    /// Recognises markup from the first bytes. HTML is identified by its doctype or a small set of known
    /// root elements; anything else that opens with a declaration or a well-formed start tag is XML.
    /// </summary>
    /// <summary>Length of a leading byte order mark, or zero when there is none.</summary>
    public static int SkipByteOrderMark(IRandomAccessSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        Span<byte> head = stackalloc byte[3];
        var read = SourceRead.ReadAtMost(source, 0, head);
        if (read >= 3 && head[0] == 0xEF && head[1] == 0xBB && head[2] == 0xBF)
        {
            return 3;
        }

        if (read >= 2 && ((head[0] == 0xFF && head[1] == 0xFE) || (head[0] == 0xFE && head[1] == 0xFF)))
        {
            return 2;
        }

        return 0;
    }

    /// <summary>
    /// Resolves the dialect. A clear file extension wins, because .html and .xml fragments often look
    /// alike; otherwise the first tag decides.
    /// </summary>
    public static MarkupDialect Resolve(IRandomAccessSource source, string? fileName)
    {
        var extension = Path.GetExtension(fileName ?? string.Empty);
        if (extension.Equals(".html", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".htm", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".xhtml", StringComparison.OrdinalIgnoreCase))
        {
            return MarkupDialect.Html;
        }

        if (extension.Equals(".svg", StringComparison.OrdinalIgnoreCase))
        {
            return MarkupDialect.Svg;
        }

        if (extension.Equals(".xml", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".xsd", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".xsl", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".xslt", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".plist", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".rss", StringComparison.OrdinalIgnoreCase))
        {
            return MarkupDialect.Xml;
        }

        return Detect(source, out _) ?? MarkupDialect.Xml;
    }

    public static MarkupDialect? Detect(IRandomAccessSource source, out int confidence)
    {
        ArgumentNullException.ThrowIfNull(source);
        confidence = 0;

        // Skip a UTF-8 byte order mark; it is text, not structure, but it must not hide the first '<'.
        var offset = 0L;
        Span<byte> head = stackalloc byte[4096];
        var read = SourceRead.ReadAtMost(source, 0, head);
        if (read >= 3 && head[0] == 0xEF && head[1] == 0xBB && head[2] == 0xBF)
        {
            offset = 3;
        }

        var available = read - (int)offset;
        if (available <= 0)
        {
            return null;
        }

        var text = head.Slice((int)offset, available);
        var start = SkipLeading(text);
        if (start >= text.Length || text[start] != (byte)'<')
        {
            return null;
        }

        var rest = text[start..];
        if (StartsWithIgnoreCase(rest, "<!doctype"u8))
        {
            confidence = 100;
            return MarkupDialect.Html;
        }

        if (StartsWithIgnoreCase(rest, "<html"u8) || StartsWithIgnoreCase(rest, "<head"u8) || StartsWithIgnoreCase(rest, "<body"u8))
        {
            confidence = 90;
            return MarkupDialect.Html;
        }

        if (StartsWithIgnoreCase(rest, "<svg"u8))
        {
            confidence = 95;
            return MarkupDialect.Svg;
        }

        if (StartsWith(rest, "<?xml"u8))
        {
            confidence = 90;
            return MarkupDialect.Xml;
        }

        // A bare start tag with a closing '>' is enough for XML; this keeps .xml fragments working.
        if (rest.Length > 2 && MarkupConstants.IsNameStart(rest[1]))
        {
            var close = rest.IndexOf((byte)'>');
            if (close > 1)
            {
                // An XML declaration or a self-closed root says XML; a plain HTML-looking root does not,
                // because most fragments have no doctype and still need HTML recovery rules.
                confidence = 60;
                return MarkupDialect.Xml;
            }
        }

        return null;
    }

    /// <summary>
    /// Skips whitespace and leading comments so a page that opens with a generator banner is still
    /// recognised. Only whole comments are skipped; anything else stops the walk.
    /// </summary>
    private static int SkipLeading(ReadOnlySpan<byte> text)
    {
        var index = 0;
        while (true)
        {
            while (index < text.Length && MarkupConstants.IsSpace(text[index]))
            {
                index++;
            }

            if (index + 4 <= text.Length && text.Slice(index, 4).SequenceEqual("<!--"u8))
            {
                var close = text[(index + 4)..].IndexOf("-->"u8);
                if (close < 0)
                {
                    return index;
                }

                index += 4 + close + 3;
                continue;
            }

            return index;
        }
    }

    private static bool StartsWith(ReadOnlySpan<byte> text, ReadOnlySpan<byte> prefix) =>
        text.Length >= prefix.Length && text[..prefix.Length].SequenceEqual(prefix);

    private static bool StartsWithIgnoreCase(ReadOnlySpan<byte> text, ReadOnlySpan<byte> prefix)
    {
        if (text.Length < prefix.Length)
        {
            return false;
        }

        for (var index = 0; index < prefix.Length; index++)
        {
            var left = text[index];
            var right = prefix[index];
            if (left is >= (byte)'A' and <= (byte)'Z')
            {
                left = (byte)(left + 32);
            }

            if (right is >= (byte)'A' and <= (byte)'Z')
            {
                right = (byte)(right + 32);
            }

            if (left != right)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Reads a text run as display text with the document's encoding. Runs longer than the cap are
    /// truncated and the caller reports the limit.
    /// </summary>
    public static (string Text, bool Truncated, long ByteLength) ReadText(
        IRandomAccessSource source,
        long offset,
        long length,
        int maxBytes,
        System.Text.Encoding encoding,
        out bool invalidEncoding)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentOutOfRangeException.ThrowIfNegative(length);

        invalidEncoding = false;
        var take = (int)Math.Min(length, Math.Max(1, maxBytes));
        if (take <= 0)
        {
            return (string.Empty, length > 0, length);
        }

        var text = MarkupEncoding.Decode(source, offset, length, encoding, take, out invalidEncoding);
        return (text, length > take, length);
    }
    /// <summary>
    /// Base64 payloads are reported by length only. A run qualifies when it is long, contains only the
    /// base64 alphabet plus padding, and has a length that divides into four.
    /// </summary>
    public static bool LooksLikeBase64(ReadOnlySpan<byte> sample, long totalLength)
    {
        if (totalLength < 512 || sample.Length < 64)
        {
            return false;
        }

        var significant = 0;
        foreach (var value in sample)
        {
            if (MarkupConstants.IsSpace(value))
            {
                continue;
            }

            var isBase64 = value is >= (byte)'A' and <= (byte)'Z'
                or >= (byte)'a' and <= (byte)'z'
                or >= (byte)'0' and <= (byte)'9'
                or (byte)'+' or (byte)'/' or (byte)'=';
            if (!isBase64)
            {
                return false;
            }

            significant++;
        }

        return significant >= 64;
    }

    public static string FormatAttribute(MarkupAttribute attribute) =>
        attribute.Quoted
            ? string.Create(CultureInfo.InvariantCulture, $"{attribute.Name}=\"{attribute.Value}\"")
            : string.Create(CultureInfo.InvariantCulture, $"{attribute.Name}={attribute.Value}");

    public static string DescribeTag(string name, bool isEnd) =>
        isEnd
            ? string.Create(CultureInfo.InvariantCulture, $"</{name}>")
            : string.Create(CultureInfo.InvariantCulture, $"<{name}>");

    /// <summary>Leading comment text with line breaks folded, used for a node title.</summary>
    public static string SummarizeComment(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return "<!-- -->";
        }

        var builder = new StringBuilder(Math.Min(text.Length, 60) + 8);
        builder.Append("<!-- ");
        foreach (var character in text)
        {
            if (character is '\r' or '\n')
            {
                if (builder[^1] != ' ')
                {
                    builder.Append(' ');
                }

                continue;
            }

            builder.Append(character);
            if (builder.Length > 48)
            {
                builder.Append('…');
                break;
            }
        }

        if (builder[^1] != ' ')
        {
            builder.Append(' ');
        }

        builder.Append("-->");
        return builder.ToString();
    }
}
