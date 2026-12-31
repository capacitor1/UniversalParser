using UniversalParser.Core.Binary;
using UniversalParser.Core.Model;
using UniversalParser.Core.Parsing;

namespace UniversalParser.Core.Formats.Ivf;

/// <summary>
/// IVF video container parser. The layout follows libvpx/libaom/FFmpeg: a 32-byte DKIF header
/// followed by frame records (12-byte header + compressed payload). Frame payloads are never
/// decoded. Extra header bytes and truncated/zero-fill/trailing ranges stay explicit.
/// </summary>
public sealed class IvfParser : IFormatParser
{
    public const string IdValue = "ivf";

    public string Id => IdValue;
    public string DisplayName => "Indeo Video Format (IVF)";
    public int ProbePriority => 962;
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
            return "DKIF"u8[..read].SequenceEqual(bytes)
                ? ProbeResult.Weak("Partial IVF 'DKIF' signature.")
                : ProbeResult.NoMatch;
        }

        if (!bytes.SequenceEqual("DKIF"u8))
        {
            return ProbeResult.NoMatch;
        }

        if (source.Length < IvfRead.HeaderLength)
        {
            return ProbeResult.Weak("'DKIF' signature with a truncated IVF file header.");
        }

        if (!IvfRead.TryReadHeader(source, 0, source.Length, out var header))
        {
            return ProbeResult.Weak("The IVF file header could not be read.");
        }

        if (header.Version != 0)
        {
            return ProbeResult.Weak(
                string.Create(
                    System.Globalization.CultureInfo.InvariantCulture,
                    $"IVF version {header.Version} is not version 0."));
        }

        if (header.HeaderLength < IvfRead.HeaderLength)
        {
            return ProbeResult.Weak("IVF header length is smaller than 32 bytes.");
        }

        if (header.HeaderLength > source.Length)
        {
            return ProbeResult.Weak("IVF header length exceeds the file size.");
        }

        return ProbeResult.Strong(
            string.Create(
                System.Globalization.CultureInfo.InvariantCulture,
                $"'DKIF' IVF header (version {header.Version}, header {header.HeaderLength} bytes)."));
    }

    public FormatNode Parse(ParseContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        context.ThrowIfCancellationRequested();
        return new IvfDocumentParser(context).Parse();
    }

    public NodeParseResult ParseNode(ParseContext context, FormatNode node)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(node);
        context.ThrowIfCancellationRequested();
        return IvfNodeParser.Parse(context, node);
    }
}
