using System.Globalization;
using UniversalParser.Core.Binary;
using UniversalParser.Core.Model;
using UniversalParser.Core.Parsing;

namespace UniversalParser.Core.Formats.Gguf;

/// <summary>
/// GGUF (GGML Universal File) parser. The tree is the header, one node per metadata pair, one node
/// per tensor info, and the aligned tensor-data region. Weight bytes are never decoded.
/// </summary>
public sealed partial class GgufParser : IFormatParser
{
    public const string IdValue = "gguf";
    public const string DisplayNameValue = "GGUF (GGML Universal File)";

    public string Id => IdValue;
    public string DisplayName => DisplayNameValue;

    /// <summary>Magic plus a plausible version; above the structure-heuristic formats.</summary>
    public int ProbePriority => 118;

    public bool IsFallback => false;

    public ProbeResult Probe(IRandomAccessSource source, ParseLimits limits, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(limits);
        cancellationToken.ThrowIfCancellationRequested();

        if (source.Length < GgufConstants.HeaderLength)
        {
            return ProbeResult.NoMatch;
        }

        Span<byte> header = stackalloc byte[GgufConstants.HeaderLength];
        var read = SourceRead.ReadAtMost(source, 0, header);
        if (read < 4 || !header[..4].SequenceEqual(GgufConstants.MagicBytes))
        {
            return ProbeResult.NoMatch;
        }

        if (read < GgufConstants.HeaderLength)
        {
            return ProbeResult.Weak("Partial GGUF 'GGUF' signature.");
        }

        var little = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(header[4..]);
        var big = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(header[4..]);
        if (little is >= 1 and <= GgufConstants.SupportedVersion)
        {
            return ProbeResult.Strong("GGUF 'GGUF' magic with a supported version.");
        }

        return big is >= 1 and <= GgufConstants.SupportedVersion
            ? ProbeResult.Strong("GGUF 'GGUF' magic with a supported big-endian version.")
            : ProbeResult.Weak("GGUF 'GGUF' magic with an unsupported version.");
    }

    public FormatNode Parse(ParseContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        context.ThrowIfCancellationRequested();
        return new GgufDocumentParser(context).Parse();
    }

    public NodeParseResult ParseNode(ParseContext context, FormatNode node)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(node);
        context.ThrowIfCancellationRequested();
        return GgufNodeParser.Parse(context, node);
    }

    /// <summary>
    /// Reads <c>general.alignment</c> from the header area. The value is needed before the tree can
    /// place the tensor-data node, so the tree builder asks for it directly instead of inspecting
    /// already-created children.
    /// </summary>
    internal static long ReadAlignment(IRandomAccessSource source, ParseLimits limits, out bool valid)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(limits);
        valid = true;

        Span<byte> header = stackalloc byte[GgufConstants.HeaderLength];
        if (source.Length < GgufConstants.HeaderLength
            || SourceRead.ReadAtMost(source, 0, header) < header.Length
            || !header[..4].SequenceEqual(GgufConstants.MagicBytes))
        {
            return GgufConstants.DefaultAlignment;
        }

        var little = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(header[4..]);
        var big = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(header[4..]);
        var littleEndian = little is >= 1 and <= GgufConstants.SupportedVersion;

        var reader = new GgufReader(source, GgufConstants.MagicLength, source.Length - GgufConstants.MagicLength, littleEndian);

        // The cursor starts right after the magic: the version word must be consumed first or every
        // following field is read four bytes early.
        if (!reader.TryUInt32(out _) || !reader.TryUInt64(out _) || !reader.TryUInt64(out var metadataCount))
        {
            return GgufConstants.DefaultAlignment;
        }

        // Walk the metadata entries until general.alignment is found; every value is skipped using
        // its declared type, so no payload is materialized.
        for (ulong index = 0; index < metadataCount; index++)
        {
            if (!reader.TryString(limits.MaxStringBytes, out var keyBytes, out var keyLength, out _))
            {
                return GgufConstants.DefaultAlignment;
            }

            var key = GgufReader.FormatString(keyBytes, keyLength);
            if (!reader.TryUInt32(out var type))
            {
                return GgufConstants.DefaultAlignment;
            }

            if (key == "general.alignment")
            {
                if (type != GgufConstants.MetadataTypeUInt32 || !reader.TryUInt32(out var alignment))
                {
                    return GgufConstants.DefaultAlignment;
                }

                if (alignment == 0 || alignment % 8 != 0)
                {
                    valid = false;
                    return GgufConstants.DefaultAlignment;
                }

                return alignment;
            }

            if (!GgufParser.TrySkipHeaderValue(reader, type))
            {
                return GgufConstants.DefaultAlignment;
            }
        }

        return GgufConstants.DefaultAlignment;
    }

    private static bool TrySkipHeaderValue(GgufReader reader, uint type)
    {
        if (type == GgufConstants.MetadataTypeString)
        {
            return reader.TryString(0, out _, out _, out _);
        }

        if (type == GgufConstants.MetadataTypeArray)
        {
            if (!reader.TryUInt32(out var elementType) || !reader.TryUInt64(out var count))
            {
                return false;
            }

            if (elementType == GgufConstants.MetadataTypeString)
            {
                for (ulong index = 0; index < count; index++)
                {
                    if (!reader.TryString(0, out _, out _, out _))
                    {
                        return false;
                    }
                }

                return true;
            }

            if (elementType == GgufConstants.MetadataTypeArray)
            {
                for (ulong index = 0; index < count; index++)
                {
                    if (!reader.TryUInt32(out var inner) || !TrySkipHeaderValue(reader, inner))
                    {
                        return false;
                    }
                }

                return true;
            }

            var width = GgufConstants.ScalarWidth(elementType);
            return width != 0
                && count <= (ulong)long.MaxValue / (ulong)width
                && reader.TrySkip((long)count * width);
        }

        var size = GgufConstants.ScalarWidth(type);
        return size != 0 && reader.TrySkip(size);
    }

    internal static string FormatRootStableId(GgufDocumentParser.Summary summary)
    {
        var info = summary.Info;
        return string.Create(
            CultureInfo.InvariantCulture,
            $"gguf-root|{summary.Version}|{summary.TensorCount}|{summary.MetadataCount}|{(summary.LittleEndian ? "le" : "be")}|{Encode(info.Architecture)}|{Encode(info.Name)}|{Encode(info.SizeLabel)}|{Encode(info.FileType)}|{Encode(info.QuantizationVersion)}");

        static string Encode(string? value) =>
            string.IsNullOrEmpty(value) ? "-" : Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(value));
    }

    internal static GgufDocumentParser.GgufRootInfo ParseRootStableId(string? stableId)
    {
        if (stableId is null || !stableId.StartsWith("gguf-root|", StringComparison.Ordinal))
        {
            return default;
        }

        var segments = stableId.Split('|');
        return segments.Length < 10
            ? default
            : new GgufDocumentParser.GgufRootInfo(
                Decode(segments[5]),
                Decode(segments[6]),
                Decode(segments[7]),
                Decode(segments[8]),
                Decode(segments[9]));

        static string? Decode(string value) =>
            value is "-" or ""
                ? null
                : System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(value));
    }

    internal static (uint Version, ulong TensorCount, ulong MetadataCount, bool LittleEndian) ParseRootCounts(string? stableId)
    {
        if (stableId is null || !stableId.StartsWith("gguf-root|", StringComparison.Ordinal))
        {
            return (0, 0, 0, true);
        }

        var segments = stableId.Split('|');
        if (segments.Length < 5)
        {
            return (0, 0, 0, true);
        }

        return (
            uint.TryParse(segments[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var version) ? version : 0,
            ulong.TryParse(segments[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out var tensors) ? tensors : 0,
            ulong.TryParse(segments[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out var metadata) ? metadata : 0,
            segments[4] != "be");
    }
}
