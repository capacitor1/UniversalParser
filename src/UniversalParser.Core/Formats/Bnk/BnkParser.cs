using System.Globalization;
using UniversalParser.Core.Binary;
using UniversalParser.Core.Model;
using UniversalParser.Core.Parsing;

namespace UniversalParser.Core.Formats.Bnk;

/// <summary>
/// Wwise SoundBank (.bnk) parser. A bank is a flat sequence of little-endian chunks
/// (<c>4CC + u32 size + payload</c>); the tree is built from chunk headers and DIDX/DATA/HIRC
/// framing only. Fields are read lazily when a node is selected.
/// </summary>
public sealed class BnkParser : IFormatParser
{
    public const string IdValue = "bnk";

    public string Id => IdValue;
    public string DisplayName => "Wwise SoundBank (BNK)";
    public int ProbePriority => 945;
    public bool IsFallback => false;

    public ProbeResult Probe(IRandomAccessSource source, ParseLimits limits, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(limits);
        cancellationToken.ThrowIfCancellationRequested();

        if (source.Length < 4)
        {
            return ProbeResult.NoMatch;
        }

        Span<byte> header = stackalloc byte[12];
        var headerLength = (int)Math.Min(source.Length, header.Length);
        if (BnkRead.ReadAtMost(source, 0, header[..headerLength]) < 4)
        {
            return ProbeResult.NoMatch;
        }

        var tag = BnkFormatting.DecodeFourCc(header[..4]);
        if (tag != "BKHD")
        {
            return ProbeResult.NoMatch;
        }

        if (headerLength < header.Length)
        {
            return ProbeResult.Weak("'BKHD' signature with a truncated chunk header.");
        }

        var size = BnkRead.UInt32(header, 4);
        if (size < 20)
        {
            return ProbeResult.Weak("'BKHD' chunk is shorter than its 20-byte base header.");
        }

        var version = BnkRead.UInt32(header, 8);
        if (version == 0)
        {
            return ProbeResult.Weak("'BKHD' chunk has an invalid generator version 0.");
        }

        if (size > source.Length - 8)
        {
            return ProbeResult.Weak("'BKHD' chunk declares more bytes than the file contains.");
        }

        return ProbeResult.Strong(
            string.Create(CultureInfo.InvariantCulture, $"Wwise BKHD header (version {version})."));
    }

    public FormatNode Parse(ParseContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        context.ThrowIfCancellationRequested();
        return new BnkDocumentParser(context).Parse();
    }

    public NodeParseResult ParseNode(ParseContext context, FormatNode node)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(node);
        context.ThrowIfCancellationRequested();
        return BnkNodeParser.Parse(context, node);
    }
}
