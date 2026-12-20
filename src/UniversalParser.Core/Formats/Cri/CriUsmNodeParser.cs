using System.Collections.Immutable;
using System.Globalization;
using UniversalParser.Core.Binary;
using UniversalParser.Core.Model;
using UniversalParser.Core.Parsing;

namespace UniversalParser.Core.Formats.Cri;

/// <summary>
/// Re-reads one USM node on demand: the root summary, a chunk header, or a <c>@UTF</c> table with
/// its rows. Table rows are read cell by cell so a wide table never materializes as one string.
/// </summary>
internal static class CriUsmNodeParser
{
    public static NodeParseResult Parse(ParseContext context, FormatNode node)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(node);

        if (node.StableId == "usm-root")
        {
            return ParseRoot(node);
        }

        if (TryGetUtfOffset(node.StableId, out var utfOffset))
        {
            return ParseTable(context, node, utfOffset);
        }

        if (TryGetChunkOffset(node.StableId, out var chunkOffset))
        {
            return ParseChunk(context, node, chunkOffset);
        }

        var fields = context.CreateFieldList();
        fields.Derived("<Length>", node.Range.Length, node.Range);
        return Result(node, fields);
    }

    private static NodeParseResult ParseRoot(FormatNode node)
    {
        var fields = new FieldList(int.MaxValue);
        fields.Derived("<FileSize>", node.Range.Length, node.Range);

        var chunks = node.Children;
        fields.Derived("<ChunkCount>", chunks.Length, node.Range);
        fields.Derived(
            "<VideoChunkCount>",
            chunks.Count(static child => child.Name == "VideoChunk"),
            node.Range);
        fields.Derived(
            "<AudioChunkCount>",
            chunks.Count(static child => child.Name == "AudioChunk"),
            node.Range);
        fields.Derived(
            "<TableCount>",
            chunks.Count(static child => child.Children.Length > 0),
            node.Range);

        var audio = chunks.Where(static child => child.Name == "AudioChunk").ToImmutableArray();
        if (audio.Length > 0)
        {
            fields.Derived(
                "<AudioDataLength>",
                audio.Sum(static child => child.Range.Length),
                node.Range);
        }

        var video = chunks.Where(static child => child.Name == "VideoChunk").ToImmutableArray();
        if (video.Length > 0)
        {
            fields.Derived(
                "<VideoDataLength>",
                video.Sum(static child => child.Range.Length),
                node.Range);
        }

        return Result(node, fields);
    }

    private static NodeParseResult ParseChunk(ParseContext context, FormatNode node, long offset)
    {
        var fields = context.CreateFieldList();
        if (!CriUsmChunkHeader.TryRead(context.Source, offset, node.Range.End, out var header))
        {
            fields.Warning(DiagnosticCodes.TruncatedHeader, "The USM chunk header is truncated.", node.Range);
            return Result(node, fields);
        }

        var headerRange = new SourceRange(offset, CriUsmConstants.ChunkHeaderLength);
        fields.Raw("Length", header.Length, new SourceRange(offset + 4, 4));
        fields.Raw("HeaderSize", header.HeaderLength, new SourceRange(offset + 8, 2));
        fields.Raw("PaddingSize", header.PaddingLength, new SourceRange(offset + 0x0A, 2));
        fields.Raw("ChannelNumber", header.Channel, new SourceRange(offset + 0x0C, 1));
        fields.Raw("ChunkType", CriUtfFormatting.FormatChunkType(header.Type), new SourceRange(offset + 0x0E, 2));
        fields.Raw("FrameTime", header.FrameTime, new SourceRange(offset + 0x10, 4));
        fields.Raw("FrameRate", header.FrameRate, new SourceRange(offset + 0x14, 4));
        fields.Derived("<PayloadLength>", Math.Max(0, node.Range.Length - CriUsmConstants.ChunkHeaderLength), headerRange);

        // Header/seek chunks embed an @UTF table; its length is the useful derived value here.
        if (node.Children.Length > 0)
        {
            fields.Derived("<CriTableLength>", node.Children[0].Range.Length, node.Children[0].Range);
        }

        if (header.PaddingLength > 0)
        {
            fields.Derived("<PaddingLength>", header.PaddingLength, node.Range);
        }

        var title = string.Create(
            CultureInfo.InvariantCulture,
            $"{CriUsmConstants.GetChunkName(header.Id.Span)} '{header.IdText}'");
        return Result(node, fields, title);
    }

    private static NodeParseResult ParseTable(ParseContext context, FormatNode node, long offset)
    {
        // No private record cap: every row is emitted. Row count is bounded by the table's own
        // rows section, so the work is data-driven, never truncated by the parser.
        var fields = new FieldList(int.MaxValue);
        if (!CriUtfTable.TryRead(context, offset, node.Range.End, out var table, out var error) || table is null)
        {
            fields.Warning(
                DiagnosticCodes.InvalidSignature,
                error ?? "The @UTF table could not be read.",
                node.Range);
            return Result(node, fields);
        }

        fields.Raw("Name", table.Name, node.Range);
        fields.Raw("Version", table.Version, new SourceRange(offset + 8, 2));
        fields.Derived("<TableLength>", table.TableLength, node.Range);
        fields.Derived("<ColumnCount>", table.Columns.Length, node.Range);
        fields.Derived("<RowCount>", table.RowCount, node.Range);
        fields.Derived("<RowWidth>", table.RowWidth, node.Range);
        fields.Derived("<SchemaLength>", table.RowsStart - (offset + 0x20), node.Range);
        fields.Derived("<StringPoolLength>", table.DataStart - table.StringsStart, node.Range);
        fields.Derived("<DataPoolLength>", table.TableLength - (table.DataStart - offset), node.Range);

        // A declared row count that cannot fit its own rows section is a format error, not a limit:
        // report it and read the rows that physically exist instead of inventing bytes.
        var rowsLength = table.StringsStart - table.RowsStart;
        var availableRows = table.RowWidth > 0 ? rowsLength / table.RowWidth : 0;
        var rowCount = table.RowCount;
        if (rowCount > availableRows)
        {
            fields.Warning(
                DiagnosticCodes.SchemaMismatch,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"The table declares {rowCount:N0} row(s) of {table.RowWidth} byte(s), but its rows section holds only {availableRows:N0}."),
                node.Range);
            rowCount = availableRows;
        }

        for (var row = 0L; row < rowCount; row++)
        {
            context.ThrowIfCancellationRequested();
            foreach (var column in table.Columns)
            {
                var value = table.ReadCell(row, column);
                if (!value.IsValid)
                {
                    continue;
                }

                var key = string.Create(CultureInfo.InvariantCulture, $"Row[{row}].{column.Name}");
                fields.Raw(key, FormatCell(table, column.Name, value), node.Range);
            }
        }

        var title = string.Create(CultureInfo.InvariantCulture, $"CriTable '{table.Name}'");
        return Result(node, fields, title);
    }

    /// <summary>Formats one cell, adding the documented meaning for the known USM enum columns.</summary>
    private static string FormatCell(CriUtfTable table, string column, in CriUtfValue value)
    {
        if (value.Type is CriUtfType.UInt8 or CriUtfType.SInt8
            or CriUtfType.UInt16 or CriUtfType.SInt16
            or CriUtfType.UInt32 or CriUtfType.SInt32)
        {
            var number = (int)value.Integer;
            return column switch
            {
                "audio_codec" => CriUtfFormatting.FormatAudioCodec(number),
                "mpeg_codec" => CriUtfFormatting.FormatVideoCodec(number),
                "alpha_type" => CriUtfFormatting.FormatAlphaType((uint)value.Integer),
                "stmid" => CriUtfFormatting.FormatStreamId((uint)value.Integer),
                _ => table.Format(value),
            };
        }

        return table.Format(value);
    }

    private static bool TryGetChunkOffset(string? stableId, out long offset)
    {
        offset = 0;
        return stableId is not null
            && stableId.StartsWith("usm:chunk:", StringComparison.Ordinal)
            && long.TryParse(
                stableId.AsSpan("usm:chunk:".Length),
                NumberStyles.Integer,
                CultureInfo.InvariantCulture,
                out offset);
    }

    private static bool TryGetUtfOffset(string? stableId, out long offset)
    {
        offset = 0;
        return stableId is not null
            && stableId.StartsWith("usm:utf:", StringComparison.Ordinal)
            && long.TryParse(
                stableId.AsSpan("usm:utf:".Length),
                NumberStyles.Integer,
                CultureInfo.InvariantCulture,
                out offset);
    }

    private static NodeParseResult Result(FormatNode node, FieldList fields, string? title = null) =>
        new(
            title ?? node.Name,
            node.Range,
            node.Range,
            fields.ToImmutable(),
            [.. fields.Diagnostics]);
}

/// <summary>
/// CRI USM (Sofdec2) parser. The tree is the chunk sequence; header and seek chunks expose their
/// embedded <c>@UTF</c> table as a child. Elementary streams stay opaque.
/// </summary>
public sealed class CriUsmParser : IFormatParser
{
    public const string IdValue = "usm";
    public const string DisplayNameValue = "CRI USM (Sofdec2)";

    public string Id => IdValue;
    public string DisplayName => DisplayNameValue;

    /// <summary>Above the generic containers: the CRID magic plus a sane length is unambiguous.</summary>
    public int ProbePriority => 135;

    public bool IsFallback => false;

    public ProbeResult Probe(IRandomAccessSource source, ParseLimits limits, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(limits);
        cancellationToken.ThrowIfCancellationRequested();

        if (source.Length < CriUsmConstants.ChunkHeaderLength)
        {
            return ProbeResult.NoMatch;
        }

        Span<byte> header = stackalloc byte[CriUsmConstants.ChunkHeaderLength];
        var read = SourceRead.ReadAtMost(source, 0, header);
        if (read >= 4 && header[..4].SequenceEqual(CriUsmConstants.CridSignature))
        {
            if (read < 8)
            {
                return ProbeResult.Weak("Partial CRI 'CRID' signature.");
            }

            // A zero length would make the first chunk unreadable; do not claim the file then.
            var length = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(header[4..]);
            return length >= 8
                ? ProbeResult.Strong("CRI 'CRID' header chunk.")
                : ProbeResult.Weak("CRI 'CRID' signature with an empty first chunk.");
        }

        // Some rips drop the CRID header; two consecutive stream chunks are still convincing.
        if (read >= 4 && CriUsmConstants.IsStreamChunk(header[..4]))
        {
            return ProbeResult.Weak("CRI stream chunk without the CRID header.");
        }

        return ProbeResult.NoMatch;
    }

    public FormatNode Parse(ParseContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        context.ThrowIfCancellationRequested();
        using var parser = new CriUsmDocumentParser(context);
        return parser.Parse();
    }

    public NodeParseResult ParseNode(ParseContext context, FormatNode node)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(node);
        context.ThrowIfCancellationRequested();
        return CriUsmNodeParser.Parse(context, node);
    }
}
