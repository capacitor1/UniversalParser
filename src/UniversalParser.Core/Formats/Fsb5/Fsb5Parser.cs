using System.Globalization;
using UniversalParser.Core.Binary;
using UniversalParser.Core.Model;
using UniversalParser.Core.Parsing;

namespace UniversalParser.Core.Formats.Fsb5;

/// <summary>
/// FMOD FSB5 sound bank parser. The tree exposes the base header, variable-length sample headers
/// (packed mode word plus extra chunks), the optional name table and per-sample data ranges.
/// Codec payloads are never decoded; sample data ranges end at the next sample offset.
/// </summary>
public sealed class Fsb5Parser : IFormatParser
{
    public const string IdValue = "fsb5";

    public string Id => IdValue;
    public string DisplayName => "FMOD SoundBank (FSB5)";
    public int ProbePriority => 958;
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

        var count = (int)Math.Min(source.Length, 4);
        Span<byte> magic = stackalloc byte[4];
        var read = SourceRead.ReadAtMost(source, 0, magic[..count]);
        if (read == 0)
        {
            return ProbeResult.NoMatch;
        }

        var bytes = magic[..read];
        if (read < 4)
        {
            return "FSB5"u8[..read].SequenceEqual(bytes)
                ? ProbeResult.Weak("Partial FSB5 signature.")
                : ProbeResult.NoMatch;
        }

        if (!bytes.SequenceEqual("FSB5"u8))
        {
            return ProbeResult.NoMatch;
        }

        if (source.Length < Fsb5Read.PrefixLength)
        {
            return ProbeResult.Weak("'FSB5' signature with a truncated base header.");
        }

        if (!Fsb5Read.TryReadHeader(source, 0, source.Length, out var header))
        {
            return ProbeResult.Weak("The FSB5 base header could not be read.");
        }

        if (header.Version is not (0 or 1))
        {
            return ProbeResult.Weak(
                string.Create(CultureInfo.InvariantCulture, $"FSB5 version {header.Version} is not 0 or 1."));
        }

        var expected = (long)header.BaseHeaderSize
            + header.SampleHeadersSize
            + header.NameTableSize
            + header.SampleDataSize;
        if (expected != source.Length)
        {
            return ProbeResult.Weak(
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"FSB5 sections declare {expected} byte(s) but the file is {source.Length} byte(s)."));
        }

        return ProbeResult.Strong(
            string.Create(
                CultureInfo.InvariantCulture,
                $"FSB5 version {header.Version} bank ({header.SampleCount} sample(s))."));
    }

    public FormatNode Parse(ParseContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        context.ThrowIfCancellationRequested();
        return new Fsb5DocumentParser(context).Parse();
    }

    public NodeParseResult ParseNode(ParseContext context, FormatNode node)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(node);
        context.ThrowIfCancellationRequested();
        return Fsb5NodeParser.Parse(context, node);
    }
}
