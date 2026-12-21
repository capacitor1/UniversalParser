using System.Buffers;
using System.Text;
using UniversalParser.Core.Binary;

namespace UniversalParser.Core.Formats.Markup;

/// <summary>
/// Forward-only scanner over a byte range that yields markup events. It reads one window at a time, so
/// a 350 MB document never has to fit in memory.
/// </summary>
/// <remarks>
/// Recovery is deliberate rather than exceptional: an unterminated quote, an unquoted value, or stray
/// bytes inside text produce an event plus a warning instead of stopping the walk. One malformed byte
/// in a saved page must not hide the rest of the file.
/// </remarks>
internal sealed class MarkupScanner : IDisposable
{
    private const int WindowSize = 1 << 20;
    private const int MaxNameBytes = 4096;

    private readonly IRandomAccessSource _source;
    private readonly long _end;
    private readonly byte[] _window;
    private long _windowOffset;
    private int _windowLength;
    private long _position;

    public MarkupScanner(IRandomAccessSource source, long offset, long length)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentOutOfRangeException.ThrowIfNegative(offset);
        ArgumentOutOfRangeException.ThrowIfNegative(length);
        _source = source;
        _position = Math.Min(offset, source.Length);
        _end = Math.Min(source.Length, _position + length);
        _window = ArrayPool<byte>.Shared.Rent((int)Math.Min(WindowSize, Math.Max(64, _end - _position)));
        _windowOffset = _position;
        _windowLength = 0;
    }

    public long Position => _position;

    public long End => _end;

    public void Dispose() => ArrayPool<byte>.Shared.Return(_window);

    /// <summary>Reads the next event, or <see cref="MarkupTokenKind.EndOfInput"/> at the range end.</summary>
    public MarkupToken Next()
    {
        if (_position >= _end)
        {
            return MarkupToken.EndOfInput(_position);
        }

        if (PeekAt(_position) == (byte)'<')
        {
            var construct = TryReadAngleConstruct(_position);
            if (construct is { } token)
            {
                return token;
            }
        }

        return ReadText(_position);
    }

    /// <summary>Reads a raw-text body up to its own end tag; the end tag itself is left for <see cref="Next"/>.</summary>
    public MarkupToken ReadRawText(string elementName)
    {
        var start = _position;
        var closeAt = FindRawTextEnd(elementName);
        _position = closeAt < 0 ? _end : closeAt;
        return new MarkupToken(MarkupTokenKind.Text, start, _position - start);
    }

    private long FindRawTextEnd(string elementName)
    {
        var target = Encoding.ASCII.GetBytes("</" + elementName);
        var position = _position;
        while (position < _end)
        {
            var index = IndexOfByte((byte)'<', position);
            if (index < 0)
            {
                return -1;
            }

            // Compare the whole "</name" sequence from the angle bracket, not from the byte after it.
            if (MatchesIgnoreCaseASCII(index, target))
            {
                return index;
            }

            position = index + 1;
        }

        return -1;
    }

    private bool MatchesIgnoreCaseASCII(long offset, ReadOnlySpan<byte> expected)
    {
        for (var index = 0; index < expected.Length; index++)
        {
            var actual = PeekAt(offset + index);
            if (actual < 0 || ToLower((byte)actual) != ToLower(expected[index]))
            {
                return false;
            }
        }

        return true;
    }

    private static byte ToLower(byte value) => value is >= (byte)'A' and <= (byte)'Z' ? (byte)(value + 32) : value;

    private MarkupToken? TryReadAngleConstruct(long start)
    {
        var next = PeekAt(start + 1);
        if (next < 0)
        {
            return null;
        }

        if (next == (byte)'/' && IsNameStart(PeekAt(start + 2)))
        {
            return ReadEndTag(start);
        }

        if (MarkupConstants.IsNameStart((byte)next))
        {
            return ReadStartTag(start);
        }

        if (next != (byte)'!' && next != (byte)'?')
        {
            return null;
        }

        if (StartsWith(start, "<!--"u8))
        {
            return ReadDelimited(start, 4, "-->"u8, MarkupTokenKind.Comment);
        }

        if (StartsWith(start, "<![CDATA["u8))
        {
            return ReadDelimited(start, 9, "]]>"u8, MarkupTokenKind.CData);
        }

        if (next == (byte)'!')
        {
            return StartsWithIgnoreCase(start, "<!doctype"u8)
                ? ReadDeclaration(start, MarkupTokenKind.Doctype)
                : ReadDeclaration(start, MarkupTokenKind.Declaration);
        }

        return ReadDeclaration(start, MarkupTokenKind.ProcessingInstruction);
    }

    private static bool IsNameStart(long value) =>
        value >= 0 && MarkupConstants.IsNameStart((byte)value);

    private MarkupToken ReadEndTag(long start)
    {
        _position = start + 2;
        var name = ReadName();
        SkipSpace();
        if (PeekAt(_position) == (byte)'>')
        {
            _position++;
        }

        return new MarkupToken(MarkupTokenKind.EndTag, start, _position - start) { Name = name };
    }

    private MarkupToken ReadStartTag(long start)
    {
        _position = start + 1;
        var name = ReadName();
        var attributes = new List<MarkupAttribute>();
        var selfClosing = false;
        var terminated = false;
        var unterminatedQuote = false;

        while (_position < _end)
        {
            SkipSpace();
            if (_position >= _end)
            {
                break;
            }

            var value = PeekAt(_position);
            if (value == (byte)'>')
            {
                _position++;
                terminated = true;
                break;
            }

            if (value == (byte)'/' && PeekAt(_position + 1) == (byte)'>')
            {
                _position += 2;
                selfClosing = true;
                terminated = true;
                break;
            }

            // A new tag before this one closed: the browser starts a new element here.
            if (value == (byte)'<')
            {
                break;
            }

            var attribute = ReadAttribute(out var quoteUnterminated);
            unterminatedQuote |= quoteUnterminated;
            if (attribute is { } parsed)
            {
                attributes.Add(parsed);
            }
        }

        return new MarkupToken(MarkupTokenKind.StartTag, start, _position - start)
        {
            Name = name,
            SelfClosing = selfClosing,
            Terminated = terminated,
            UnterminatedQuote = unterminatedQuote,
            Attributes = attributes,
        };
    }

    /// <summary>
    /// Reads one attribute. A missing <c>=</c> yields a valueless attribute; an unterminated quote keeps
    /// what could be read and flags the token so the caller warns once.
    /// </summary>
    private MarkupAttribute? ReadAttribute(out bool unterminatedQuote)
    {
        unterminatedQuote = false;
        var nameStart = _position;
        while (_position < _end)
        {
            var value = PeekAt(_position);
            if (!MarkupConstants.IsNameChar((byte)value))
            {
                break;
            }

            _position++;
        }

        if (_position == nameStart)
        {
            // Not a name: consume one byte so the loop always advances.
            _position++;
            return null;
        }

        var nameLength = (int)Math.Min(_position - nameStart, MaxNameBytes);
        var name = ReadAscii(nameStart, nameLength);
        SkipSpace();
        if (PeekAt(_position) != (byte)'=')
        {
            return new MarkupAttribute(name, string.Empty, false, nameLength);
        }

        _position++;
        SkipSpace();
        var quote = PeekAt(_position);
        if (quote is (byte)'"' or (byte)'\'')
        {
            var contentStart = _position + 1;
            var close = IndexOfByte((byte)quote, contentStart);
            if (close < 0)
            {
                unterminatedQuote = true;
                var rest = (int)Math.Min(_end - contentStart, MaxNameBytes);
                var text = ReadAscii(contentStart, Math.Max(0, rest));
                _position = _end;
                return new MarkupAttribute(name, text, true, Math.Max(0, rest));
            }

            var length = (int)Math.Min(close - contentStart, MaxNameBytes);
            var value = ReadAscii(contentStart, length);
            _position = close + 1;
            return new MarkupAttribute(name, value, true, length);
        }

        var rawStart = _position;
        while (_position < _end)
        {
            var value = PeekAt(_position);
            if (MarkupConstants.IsSpace((byte)value) || value is (byte)'>' or (byte)'/')
            {
                break;
            }

            _position++;
        }

        var rawLength = (int)Math.Min(_position - rawStart, MaxNameBytes);
        return new MarkupAttribute(name, ReadAscii(rawStart, rawLength), false, rawLength);
    }

    /// <summary>Reads a construct delimited by <paramref name="closer"/>; the body start is skipped by the caller.</summary>
    private MarkupToken ReadDelimited(long start, int openerLength, ReadOnlySpan<byte> closer, MarkupTokenKind kind)
    {
        var bodyStart = start + openerLength;
        var close = IndexOfSequence(closer, bodyStart);
        if (close < 0)
        {
            _position = _end;
            return new MarkupToken(kind, start, _end - start)
            {
                ValueOffset = bodyStart,
                ValueLength = _end - bodyStart,
                Terminated = false,
            };
        }

        _position = close + closer.Length;
        return new MarkupToken(kind, start, _position - start)
        {
            ValueOffset = bodyStart,
            ValueLength = close - bodyStart,
            Terminated = true,
        };
    }

    /// <summary>
    /// Reads <c>&lt;!DOCTYPE&gt;</c>, other declarations and <c>&lt;?processing?&gt;</c>. A declaration may
    /// carry an internal subset in brackets, so the closing <c>&gt;</c> outside brackets is used.
    /// </summary>
    private MarkupToken ReadDeclaration(long start, MarkupTokenKind kind)
    {
        var position = start + 2;
        var depth = 0;
        while (position < _end)
        {
            var value = PeekAt(position);
            if (value < 0)
            {
                break;
            }

            if (value == (byte)'[')
            {
                depth++;
            }
            else if (value == (byte)']')
            {
                depth = Math.Max(0, depth - 1);
            }
            else if (value == (byte)'>' && depth == 0)
            {
                position++;
                break;
            }
            else if (value == (byte)'?' && kind == MarkupTokenKind.ProcessingInstruction && PeekAt(position + 1) == (byte)'>')
            {
                position += 2;
                break;
            }

            position++;
        }

        _position = Math.Min(position, _end);
        return new MarkupToken(kind, start, _position - start)
        {
            Terminated = _position == _end || PeekAt(_position - 1) == (byte)'>',
        };
    }

    private MarkupToken ReadText(long start)
    {
        var position = start;
        while (position < _end)
        {
            var index = IndexOfByte((byte)'<', position);
            if (index < 0)
            {
                position = _end;
                break;
            }

            // An angle that cannot start a construct belongs to the text. A closing tag starts with '/'.
            var next = PeekAt(index + 1);
            if (next >= 0
                && (MarkupConstants.IsNameStart((byte)next)
                    || next is (byte)'!' or (byte)'?' or (byte)'/'))
            {
                position = index;
                break;
            }

            position = index + 1;
        }

        _position = position;
        return new MarkupToken(MarkupTokenKind.Text, start, position - start);
    }

    private string ReadName()
    {
        var start = _position;
        while (_position < _end && MarkupConstants.IsNameChar((byte)PeekAt(_position)))
        {
            _position++;
        }

        return ReadAscii(start, (int)Math.Min(_position - start, MaxNameBytes));
    }

    private void SkipSpace()
    {
        while (_position < _end && MarkupConstants.IsSpace((byte)PeekAt(_position)))
        {
            _position++;
        }
    }

    /// <summary>Decodes an ASCII run; non-ASCII bytes are preserved as Latin-1 so names stay verbatim.</summary>
    private string ReadAscii(long offset, int length)
    {
        if (length <= 0)
        {
            return string.Empty;
        }

        var buffer = new byte[length];
        var read = 0;
        while (read < length)
        {
            EnsureWindow(offset + read);
            var relative = (int)(offset + read - _windowOffset);
            if (relative < 0 || relative >= _windowLength)
            {
                break;
            }

            var available = Math.Min(_windowLength - relative, length - read);
            _window.AsSpan(relative, available).CopyTo(buffer.AsSpan(read));
            read += available;
        }

        return Encoding.Latin1.GetString(buffer, 0, read);
    }

    private long PeekAt(long offset)
    {
        if (offset < 0 || offset >= _end)
        {
            return -1;
        }

        EnsureWindow(offset);
        var relative = (int)(offset - _windowOffset);
        return relative >= 0 && relative < _windowLength ? _window[relative] : -1;
    }

    private bool StartsWith(long offset, ReadOnlySpan<byte> prefix)
    {
        for (var index = 0; index < prefix.Length; index++)
        {
            if (PeekAt(offset + index) != prefix[index])
            {
                return false;
            }
        }

        return true;
    }

    private bool StartsWithIgnoreCase(long offset, ReadOnlySpan<byte> prefix)
    {
        for (var index = 0; index < prefix.Length; index++)
        {
            var actual = PeekAt(offset + index);
            if (actual < 0 || ToLower((byte)actual) != ToLower(prefix[index]))
            {
                return false;
            }
        }

        return true;
    }

    private long IndexOfByte(byte value, long from)
    {
        var position = from;
        while (position < _end)
        {
            EnsureWindow(position);
            var relative = (int)(position - _windowOffset);
            if (relative < 0)
            {
                position = _windowOffset;
                continue;
            }

            var available = Math.Min(_windowLength - relative, (int)Math.Min(int.MaxValue, _end - position));
            if (available <= 0)
            {
                return -1;
            }

            var index = _window.AsSpan(relative, available).IndexOf(value);
            if (index >= 0)
            {
                return position + index;
            }

            position += available;
        }

        return -1;
    }

    private long IndexOfSequence(ReadOnlySpan<byte> needle, long from)
    {
        var position = from;
        while (position + needle.Length <= _end)
        {
            var index = IndexOfByte(needle[0], position);
            if (index < 0 || index + needle.Length > _end)
            {
                return -1;
            }

            if (StartsWith(index, needle))
            {
                return index;
            }

            position = index + 1;
        }

        return -1;
    }

    /// <summary>Slides the window so it covers <paramref name="offset"/>.</summary>
    private void EnsureWindow(long offset)
    {
        if (offset >= _windowOffset && offset < _windowOffset + _windowLength)
        {
            return;
        }

        if (offset < 0 || offset >= _end)
        {
            _windowOffset = offset;
            _windowLength = 0;
            return;
        }

        var requested = (int)Math.Min(_window.Length, _end - offset);
        if (requested <= 0)
        {
            _windowOffset = offset;
            _windowLength = 0;
            return;
        }

        _windowOffset = offset;
        _windowLength = SourceRead.ReadAtMost(_source, offset, _window.AsSpan(0, requested));
    }
}
