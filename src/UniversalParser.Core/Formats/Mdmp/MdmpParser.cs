using UniversalParser.Core.Binary;
using UniversalParser.Core.Model;
using UniversalParser.Core.Parsing;

namespace UniversalParser.Core.Formats.Mdmp;

/// <summary>
/// Windows MiniDump (MDMP) parser. The tree exposes the header, stream directory, each stream and
/// common stream records (threads, modules, memory ranges, exception, system/misc info, comments,
/// unloaded modules, thread names and VM counters). Referenced memory bytes are never decoded and
/// remain explicit root-level ranges when not covered by stream data.
/// </summary>
public sealed class MdmpParser : IFormatParser
{
    public const string IdValue = "mdmp";

    public string Id => IdValue;
    public string DisplayName => "Windows MiniDump (MDMP)";
    public int ProbePriority => 963;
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
            return "MDMP"u8[..read].SequenceEqual(bytes)
                ? ProbeResult.Weak("Partial MiniDump 'MDMP' signature.")
                : ProbeResult.NoMatch;
        }

        if (!bytes.SequenceEqual("MDMP"u8))
        {
            return ProbeResult.NoMatch;
        }

        if (source.Length < MdmpRead.HeaderLength)
        {
            return ProbeResult.Weak("'MDMP' signature with a truncated MiniDump header.");
        }

        if (!MdmpRead.TryReadHeader(source, 0, source.Length, out var header))
        {
            return ProbeResult.Weak("The MiniDump header could not be read.");
        }

        if ((header.Version & 0xFFFF) != MdmpFormatting.MinidumpVersion)
        {
            return ProbeResult.Weak(
                string.Create(
                    System.Globalization.CultureInfo.InvariantCulture,
                    $"MiniDump version 0x{header.Version:X8} is not 0x{MdmpFormatting.MinidumpVersion:X4}."));
        }

        var directoryLength = (long)header.NumberOfStreams * MdmpRead.DirectoryEntryLength;
        if (header.StreamDirectoryRva < MdmpRead.HeaderLength
            || header.StreamDirectoryRva > source.Length
            || directoryLength > source.Length - header.StreamDirectoryRva)
        {
            return ProbeResult.Weak("MiniDump stream directory lies outside the file.");
        }

        return ProbeResult.Strong(
            string.Create(
                System.Globalization.CultureInfo.InvariantCulture,
                $"MiniDump header with {header.NumberOfStreams} stream(s)."));
    }

    public FormatNode Parse(ParseContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        context.ThrowIfCancellationRequested();
        return new MdmpDocumentParser(context).Parse();
    }

    public NodeParseResult ParseNode(ParseContext context, FormatNode node)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(node);
        context.ThrowIfCancellationRequested();
        return MdmpNodeParser.Parse(context, node);
    }
}
