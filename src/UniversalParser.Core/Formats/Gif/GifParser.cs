using UniversalParser.Core.Binary;
using UniversalParser.Core.Model;
using UniversalParser.Core.Parsing;

namespace UniversalParser.Core.Formats.Gif;

/// <summary>
/// GIF87a/GIF89a parser. The tree is a flat block sequence built from headers and sub-block framing
/// only; LZW image data is never decoded. Image data and extension payloads may span any number of
/// sub-blocks and remain one explicit range per image or extension.
/// </summary>
public sealed class GifParser : IFormatParser
{
    public const string IdValue = "gif";

    public string Id => IdValue;
    public string DisplayName => "Graphics Interchange Format";
    public int ProbePriority => 965;
    public bool IsFallback => false;

    public ProbeResult Probe(IRandomAccessSource source, ParseLimits limits, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(limits);
        cancellationToken.ThrowIfCancellationRequested();

        if (source.Length == 0)
        {
            return ProbeResult.NoMatch;
        }

        var count = (int)Math.Min(source.Length, GifRead.HeaderLength);
        Span<byte> header = stackalloc byte[GifRead.HeaderLength];
        var read = SourceRead.ReadAtMost(source, 0, header[..count]);
        if (read == 0)
        {
            return ProbeResult.NoMatch;
        }

        var bytes = header[..read];
        if (read == GifRead.HeaderLength)
        {
            if (IsSignature(bytes))
            {
                return ProbeResult.Strong("GIF87a/GIF89a signature.");
            }

            return ProbeResult.NoMatch;
        }

        if (IsPartialSignature(bytes))
        {
            return ProbeResult.Weak("Partial GIF signature; the 6-byte header is truncated.");
        }

        return ProbeResult.NoMatch;
    }

    public FormatNode Parse(ParseContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        context.ThrowIfCancellationRequested();
        return new GifDocumentParser(context).Parse();
    }

    public NodeParseResult ParseNode(ParseContext context, FormatNode node)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(node);
        context.ThrowIfCancellationRequested();
        return GifNodeParser.Parse(context, node);
    }

    internal static bool IsSignature(ReadOnlySpan<byte> bytes) =>
        bytes.SequenceEqual("GIF87a"u8) || bytes.SequenceEqual("GIF89a"u8);

    internal static bool IsPartialSignature(ReadOnlySpan<byte> bytes)
    {
        if (bytes.IsEmpty || bytes.Length >= GifRead.HeaderLength)
        {
            return false;
        }

        return ("GIF87a"u8[..bytes.Length].SequenceEqual(bytes))
            || ("GIF89a"u8[..bytes.Length].SequenceEqual(bytes));
    }
}
