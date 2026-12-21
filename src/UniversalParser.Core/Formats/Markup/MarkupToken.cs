using UniversalParser.Core.Binary;

namespace UniversalParser.Core.Formats.Markup;

/// <summary>What kind of construct the scanner found.</summary>
internal enum MarkupTokenKind
{
    Text,
    StartTag,
    EndTag,
    Comment,
    CData,
    Doctype,
    Declaration,
    ProcessingInstruction,
    EndOfInput,
}

/// <summary>One attribute of a start tag, keeping whether the source quoted it.</summary>
internal readonly record struct MarkupAttribute(string Name, string Value, bool Quoted, int SourceLength);

/// <summary>
/// One scanner event. Text and comment bodies stay in the source; only offset and length are carried,
/// so a document with millions of runs does not allocate a string per run.
/// </summary>
internal readonly record struct MarkupToken
{
    public MarkupToken(MarkupTokenKind kind, long offset, long length)
    {
        Kind = kind;
        Offset = offset;
        Length = length;
    }

    public MarkupTokenKind Kind { get; }

    public long Offset { get; }

    public long Length { get; }

    public string Name { get; init; } = string.Empty;

    public bool SelfClosing { get; init; }

    public bool Terminated { get; init; }

    public bool UnterminatedQuote { get; init; }

    public long ValueOffset { get; init; }

    public long ValueLength { get; init; }

    public List<MarkupAttribute>? Attributes { get; init; }

    public long End => Offset + Length;

    public static MarkupToken EndOfInput(long offset) => new(MarkupTokenKind.EndOfInput, offset, 0);

    /// <summary>True when the text run holds only whitespace, which merges into the previous sibling.</summary>
    public bool IsWhitespaceOnlyText(IRandomAccessSource source)
    {
        if (Length <= 0)
        {
            return true;
        }

        Span<byte> buffer = stackalloc byte[256];
        var position = Offset;
        var end = Offset + Length;
        while (position < end)
        {
            var take = (int)Math.Min(buffer.Length, end - position);
            var read = SourceRead.ReadAtMost(source, position, buffer[..take]);
            if (read <= 0)
            {
                return true;
            }

            for (var index = 0; index < read; index++)
            {
                if (!MarkupConstants.IsSpace(buffer[index]) && buffer[index] != 0)
                {
                    return false;
                }
            }

            position += read;
        }

        return true;
    }
}
