using System.Text;
using UniversalParser.Core.Binary;
using UniversalParser.Core.Formatting;

namespace UniversalParser.Core.Formats.Markup;

/// <summary>
/// Resolves the text encoding of a markup document. Unlike binary formats, markup states its own
/// encoding: XML in the declaration, HTML in a meta charset. Only when both are absent does the reader
/// fall back to UTF-8, which is what HTML5 mandates.
/// </summary>
internal static class MarkupEncoding
{
    /// <summary>Bytes inspected while looking for a declaration; charset tags live at the top of a file.</summary>
    private const int ProbeBytes = 4096;

    /// <summary>Determines the encoding from the byte order mark, then the declaration, then UTF-8.</summary>
    public static Encoding Resolve(IRandomAccessSource source, out string source_)
    {
        ArgumentNullException.ThrowIfNull(source);

        if (TryByteOrderMark(source, out var bom, out source_))
        {
            return bom;
        }

        var prefixBuffer = ReadPrefix(source, out var prefixLength);
        if (prefixLength <= 0)
        {
            source_ = "default (UTF-8)";
            return TextEncodings.StrictUtf8;
        }

        var prefix = prefixBuffer.AsSpan(0, prefixLength);

        if (TryXmlDeclaration(prefix, out var xmlName))
        {
            var encoding = Lookup(xmlName);
            if (encoding is not null)
            {
                source_ = $"XML declaration ({xmlName})";
                return encoding;
            }
        }

        if (TryHtmlMeta(prefix, out var htmlName))
        {
            var encoding = Lookup(htmlName);
            if (encoding is not null)
            {
                source_ = $"meta charset ({htmlName})";
                return encoding;
            }
        }

        source_ = "default (UTF-8)";
        return TextEncodings.StrictUtf8;
    }

    /// <summary>
    /// Decodes one run with the resolved encoding. A byte sequence the encoding cannot represent is shown
    /// as hex rather than replacement characters, so a wrong declaration stays visible.
    /// </summary>
    public static string Decode(
        IRandomAccessSource source,
        long offset,
        long length,
        Encoding encoding,
        int maxBytes,
        out bool invalid)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(encoding);

        var take = (int)Math.Min(length, Math.Max(1, maxBytes));
        var buffer = new byte[take];
        var read = SourceRead.ReadAtMost(source, offset, buffer);
        invalid = false;
        if (read <= 0)
        {
            return string.Empty;
        }

        var slice = buffer.AsSpan(0, read);
        try
        {
            return TextEscaping.Escape(TextEncodings.Strict(encoding).GetString(slice));
        }
        catch (DecoderFallbackException)
        {
            invalid = true;
            return TextDecoding.Hex(slice);
        }
    }

    private static bool TryByteOrderMark(IRandomAccessSource source, out Encoding encoding, out string source_)
    {
        Span<byte> head = stackalloc byte[3];
        var read = SourceRead.ReadAtMost(source, 0, head);
        encoding = TextEncodings.StrictUtf8;
        source_ = string.Empty;

        if (read >= 3 && head[0] == 0xEF && head[1] == 0xBB && head[2] == 0xBF)
        {
            source_ = "byte order mark (UTF-8)";
            return true;
        }

        if (read >= 2 && head[0] == 0xFF && head[1] == 0xFE)
        {
            encoding = TextEncodings.StrictUtf16Le;
            source_ = "byte order mark (UTF-16LE)";
            return true;
        }

        if (read >= 2 && head[0] == 0xFE && head[1] == 0xFF)
        {
            encoding = TextEncodings.StrictUtf16Be;
            source_ = "byte order mark (UTF-16BE)";
            return true;
        }

        return false;
    }

    /// <summary>
    /// Reads the probe window. The array is returned whole rather than as a span over a local so the
    /// caller never holds a span into a buffer that is already out of scope.
    /// </summary>
    private static byte[] ReadPrefix(IRandomAccessSource source, out int length)
    {
        var requested = (int)Math.Min(source.Length, ProbeBytes);
        length = 0;
        if (requested <= 0)
        {
            return [];
        }

        var buffer = new byte[requested];
        length = SourceRead.ReadAtMost(source, 0, buffer);
        return buffer;
    }

    /// <summary>Reads <c>encoding="..."</c> from an XML declaration at the very start of the document.</summary>
    private static bool TryXmlDeclaration(ReadOnlySpan<byte> prefix, out string name)
    {
        name = string.Empty;

        var start = prefix.Length >= 3 && prefix[0] == 0xEF && prefix[1] == 0xBB && prefix[2] == 0xBF ? 3 : 0;
        if (prefix.Length < start + 5 || !prefix[start..].StartsWith("<?xml"u8))
        {
            return false;
        }

        var end = prefix[start..].IndexOf("?>"u8);
        if (end < 0)
        {
            end = prefix.Length - start;
        }

        return TryAttribute(prefix.Slice(start, end), "encoding"u8, out name);
    }

    /// <summary>
    /// Reads the first <c>&lt;meta&gt;</c> charset from the prefix, covering both <c>charset="x"</c> and the
    /// legacy <c>http-equiv="content-type" content="...charset=x"</c> form.
    /// </summary>
    private static bool TryHtmlMeta(ReadOnlySpan<byte> prefix, out string name)
    {
        name = string.Empty;

        var position = 0;
        while (position < prefix.Length)
        {
            var index = prefix[position..].IndexOf("<meta"u8);
            if (index < 0)
            {
                return false;
            }

            var tagStart = position + index;
            var relativeEnd = prefix[tagStart..].IndexOf((byte)'>');
            if (relativeEnd < 0)
            {
                return false;
            }

            // IndexOf on a slice returns an offset relative to that slice, so the tag spans [tagStart, tagStart + relativeEnd).
            var tag = prefix.Slice(tagStart, relativeEnd);

            // A charset attribute wins, but only when it really is an attribute name: inside
            // content="text/html; charset=gbk" the word charset is a value, not an attribute.
            if (TryAttribute(tag, "charset"u8, out name))
            {
                return true;
            }

            if (TryAttribute(tag, "content"u8, out var content))
            {
                // content="text/html; charset=shift_jis"
                var marker = content.IndexOf("charset", StringComparison.OrdinalIgnoreCase);
                if (marker >= 0)
                {
                    var value = content[(marker + 7)..].TrimStart('=').Trim();
                    if (value.Length > 0)
                    {
                        name = value;
                        return true;
                    }
                }
            }

            position = tagStart + relativeEnd + 1;
        }

        return false;
    }

    /// <summary>
    /// Finds the attribute <paramref name="key"/> inside one tag. The scan walks real attribute names
    /// instead of searching for the text, so <c>content</c> can never match inside
    /// <c>http-equiv="Content-Type"</c> and <c>charset</c> can never match a value.
    /// </summary>
    private static bool TryAttribute(ReadOnlySpan<byte> tag, ReadOnlySpan<byte> key, out string value)
    {
        value = string.Empty;
        var cursor = 0;

        // Skip the element name.
        while (cursor < tag.Length && !MarkupConstants.IsSpace(tag[cursor]) && tag[cursor] != (byte)'>')
        {
            cursor++;
        }

        while (cursor < tag.Length)
        {
            while (cursor < tag.Length && (MarkupConstants.IsSpace(tag[cursor]) || tag[cursor] == (byte)'/'))
            {
                cursor++;
            }

            if (cursor >= tag.Length || tag[cursor] == (byte)'>')
            {
                return false;
            }

            var nameStart = cursor;
            while (cursor < tag.Length
                   && !MarkupConstants.IsSpace(tag[cursor])
                   && tag[cursor] is not ((byte)'=' or (byte)'>' or (byte)'/'))
            {
                cursor++;
            }

            var nameLength = cursor - nameStart;
            var isTarget = nameLength == key.Length
                && EqualsIgnoreCase(tag.Slice(nameStart, nameLength), key);

            while (cursor < tag.Length && MarkupConstants.IsSpace(tag[cursor]))
            {
                cursor++;
            }

            if (cursor >= tag.Length || tag[cursor] != (byte)'=')
            {
                // Valueless attribute: an empty value, or continue when it is not the one asked for.
                if (isTarget)
                {
                    return false;
                }

                continue;
            }

            cursor++;
            while (cursor < tag.Length && MarkupConstants.IsSpace(tag[cursor]))
            {
                cursor++;
            }

            if (cursor >= tag.Length)
            {
                return false;
            }

            var quote = tag[cursor];
            string captured;
            if (quote is (byte)'"' or (byte)'\'')
            {
                var close = tag[(cursor + 1)..].IndexOf(quote);
                if (close < 0)
                {
                    captured = Encoding.Latin1.GetString(tag[(cursor + 1)..]);
                    cursor = tag.Length;
                }
                else
                {
                    captured = Encoding.Latin1.GetString(tag.Slice(cursor + 1, close));
                    cursor = cursor + 1 + close + 1;
                }
            }
            else
            {
                var valueStart = cursor;
                while (cursor < tag.Length && !MarkupConstants.IsSpace(tag[cursor]) && tag[cursor] != (byte)'>')
                {
                    cursor++;
                }

                captured = Encoding.Latin1.GetString(tag[valueStart..cursor]);
            }

            if (isTarget)
            {
                value = captured;
                return value.Length > 0;
            }
        }

        return false;
    }

    /// <summary>ASCII case-insensitive comparison; charset names are always ASCII.</summary>
    private static bool EqualsIgnoreCase(ReadOnlySpan<byte> left, ReadOnlySpan<byte> right)
    {
        if (left.Length != right.Length)
        {
            return false;
        }

        for (var index = 0; index < left.Length; index++)
        {
            var a = left[index];
            var b = right[index];
            if (a is >= (byte)'A' and <= (byte)'Z')
            {
                a = (byte)(a + 32);
            }

            if (b is >= (byte)'A' and <= (byte)'Z')
            {
                b = (byte)(b + 32);
            }

            if (a != b)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Maps a charset name to an encoding, or null when the name is unknown or unavailable.</summary>
    private static Encoding? Lookup(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return null;
        }

        try
        {
            // Legacy code pages need their provider registered before they can be resolved.
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            return TextEncodings.Strict(Encoding.GetEncoding(name.Trim()));
        }
        catch (ArgumentException)
        {
            return null;
        }
        catch (NotSupportedException)
        {
            return null;
        }
    }
}
