using System.Buffers.Binary;
using UniversalParser.Core.Binary;
using UniversalParser.Core.Model;
using UniversalParser.Core.Parsing;

namespace UniversalParser.Core.Formats.Pe;

/// <summary>
/// PE/COFF image parser (EXE, DLL, SYS). The tree is the header chain plus one node per section's raw
/// bytes; section contents are never decoded, exactly like a packer tool showing <c>.text</c> without
/// reading instructions. The resource section keeps its directory structure because the format
/// defines one there, but resource payloads stay opaque.
/// </summary>
public sealed class PeParser : IFormatParser
{
    public const string IdValue = "pe";
    public const string DisplayNameValue = "Portable Executable (PE)";

    public string Id => IdValue;
    public string DisplayName => DisplayNameValue;

    /// <summary>
    /// An explicit <c>MZ</c> header plus a <c>PE\0\0</c> signature is a magic-only decision, so this
    /// sits above every structure-heuristic parser and only below nothing that shares the prefix.
    /// </summary>
    public int ProbePriority => 172;

    public bool IsFallback => false;

    public ProbeResult Probe(IRandomAccessSource source, ParseLimits limits, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(limits);
        cancellationToken.ThrowIfCancellationRequested();

        if (source.Length < 2)
        {
            return ProbeResult.NoMatch;
        }

        Span<byte> dos = stackalloc byte[PeConstants.DosHeaderLength];
        var read = SourceRead.ReadAtMost(source, 0, dos);
        if (read < 2 || BinaryPrimitives.ReadUInt16LittleEndian(dos) != PeConstants.DosSignature)
        {
            return ProbeResult.NoMatch;
        }

        if (read < PeConstants.DosHeaderLength)
        {
            return ProbeResult.Weak("Partial DOS 'MZ' signature.");
        }

        var lfanew = BinaryPrimitives.ReadUInt32LittleEndian(dos[PeConstants.ELfanewOffset..]);
        var signatureOffset = (long)lfanew;
        if (signatureOffset < PeConstants.DosHeaderLength || signatureOffset > source.Length - 4)
        {
            // A pure DOS image has no PE header at all. It is still a real executable container, so it
            // matches weakly: the DOS header is structural, everything else is opaque bytes.
            return ProbeResult.Weak("DOS 'MZ' image without a PE signature.");
        }

        Span<byte> signature = stackalloc byte[4];
        if (SourceRead.ReadAtMost(source, signatureOffset, signature) < 4
            || signature[0] != (byte)'P'
            || signature[1] != (byte)'E'
            || signature[2] != 0
            || signature[3] != 0)
        {
            return ProbeResult.Weak("DOS 'MZ' image whose e_lfanew is not a PE signature.");
        }

        return ProbeResult.Strong("DOS 'MZ' header with a 'PE' signature at e_lfanew.");
    }

    public FormatNode Parse(ParseContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        context.ThrowIfCancellationRequested();
        return new PeDocumentParser(context).Parse();
    }

    public NodeParseResult ParseNode(ParseContext context, FormatNode node)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(node);
        context.ThrowIfCancellationRequested();
        return PeNodeParser.Parse(context, node);
    }
}
