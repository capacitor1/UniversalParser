using System.Buffers.Binary;
using System.Globalization;
using UniversalParser.Core.Binary;
using UniversalParser.Core.Formats.Bnk;
using UniversalParser.Core.Formats.Riff;
using UniversalParser.Core.Model;
using UniversalParser.Core.Parsing;

namespace UniversalParser.Core.Formats.Pck;

/// <summary>
/// Wwise File Package (.pck) parser. An AKPK package carries a language map and bank, stream and
/// external lookup tables in its header, followed by a contiguous data section. Bank entries reuse
/// the BNK parser and stream/external WEM entries reuse the RIFF parser as nested trees.
/// </summary>
public sealed class PckParser : IFormatParser
{
    public const string IdValue = "pck";

    public string Id => IdValue;
    public string DisplayName => "Wwise File Package (PCK)";
    public int ProbePriority => 955;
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

        Span<byte> magic = stackalloc byte[4];
        if (SourceRead.ReadAtMost(source, 0, magic) < magic.Length
            || magic[0] != (byte)'A'
            || magic[1] != (byte)'K'
            || magic[2] != (byte)'P'
            || magic[3] != (byte)'K')
        {
            return ProbeResult.NoMatch;
        }

        if (source.Length < PckRead.PrefixLength)
        {
            return ProbeResult.Weak("'AKPK' signature with a truncated package header.");
        }

        Span<byte> prefix = stackalloc byte[PckRead.PrefixLength];
        if (SourceRead.ReadAtMost(source, 0, prefix) < prefix.Length)
        {
            return ProbeResult.Weak("'AKPK' signature with a truncated package header.");
        }

        var headerSize = BinaryPrimitives.ReadUInt32LittleEndian(prefix[4..]);
        var version = BinaryPrimitives.ReadUInt32LittleEndian(prefix[8..]);
        var languagesSize = BinaryPrimitives.ReadUInt32LittleEndian(prefix[12..]);
        var banksSize = BinaryPrimitives.ReadUInt32LittleEndian(prefix[16..]);
        var streamsSize = BinaryPrimitives.ReadUInt32LittleEndian(prefix[20..]);
        if (headerSize < 20)
        {
            return ProbeResult.Weak("'AKPK' header size is smaller than the minimum header.");
        }

        if (headerSize > source.Length - 8)
        {
            return ProbeResult.Weak("'AKPK' header declares more bytes than the file contains.");
        }

        var tableBytes = (long)languagesSize + banksSize + streamsSize;
        var hasExternals = false;
        var externalsSize = 0U;
        if (headerSize == tableBytes + 16)
        {
            hasExternals = false;
        }
        else
        {
            if (source.Length < PckRead.ModernHeaderLength
                || !PckRead.TryReadUInt32(source, 24, source.Length, out externalsSize))
            {
                return ProbeResult.Weak("'AKPK' header has no readable external table size.");
            }

            hasExternals = true;
            if (headerSize != tableBytes + externalsSize + 20)
            {
                return ProbeResult.Weak("'AKPK' header table sizes are inconsistent.");
            }
        }

        if (version != 1)
        {
            return ProbeResult.Weak(
                string.Create(CultureInfo.InvariantCulture, $"'AKPK' package version {version} is not version 1."));
        }

        return ProbeResult.Strong(
            string.Create(
                CultureInfo.InvariantCulture,
                $"'AKPK' package header (version {version}, header {headerSize} bytes{(hasExternals ? ", with external table" : string.Empty)})."));
    }

    public FormatNode Parse(ParseContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        context.ThrowIfCancellationRequested();
        return new PckDocumentParser(context).Parse();
    }

    public NodeParseResult ParseNode(ParseContext context, FormatNode node)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(node);
        context.ThrowIfCancellationRequested();

        if (node.StableId?.StartsWith("riff:", StringComparison.Ordinal) == true)
        {
            return RiffNodeParser.Parse(context, node);
        }

        if (node.StableId?.StartsWith("bnk:", StringComparison.Ordinal) == true)
        {
            return BnkNodeParser.Parse(context, node);
        }

        return PckNodeParser.Parse(context, node);
    }
}
