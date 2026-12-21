using System.Buffers.Binary;
using System.Globalization;
using UniversalParser.Core.Binary;
using UniversalParser.Core.Model;
using UniversalParser.Core.Parsing;

namespace UniversalParser.Core.Formats.Clip;

/// <summary>
/// Re-reads one CLIP node on demand: the root header, a chunk header, the database summary, an
/// external payload prefix, a tile, or one of the two tile-summary arrays. Nothing here decompresses
/// a tile or interprets resource contents.
/// </summary>
internal static class ClipNodeParser
{
    public static NodeParseResult Parse(ParseContext context, FormatNode node)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(node);

        var stableId = node.StableId ?? string.Empty;

        if (stableId == ClipDocumentParser.RootStableId)
        {
            return ParseRoot(context, node);
        }

        if (stableId == ClipDocumentParser.FileHeaderStableId)
        {
            return ParseFileHeader(context, node);
        }

        if (stableId == ClipDocumentParser.HeadStableId)
        {
            return ParseHead(context, node);
        }

        if (stableId == ClipDocumentParser.SqliteStableId)
        {
            return ParseSqlite(context, node);
        }

        if (stableId == ClipDocumentParser.FootStableId)
        {
            return ParseFoot(context, node);
        }

        if (stableId.StartsWith(ClipBlockData.TilePrefix, StringComparison.Ordinal))
        {
            return ParseTile(context, node);
        }

        if (stableId == ClipBlockData.StatusStableId)
        {
            return ParseBlockSummary(context, node, isChecksum: false);
        }

        if (stableId == ClipBlockData.CheckSumStableId)
        {
            return ParseBlockSummary(context, node, isChecksum: true);
        }

        if (TryGetChunkOffset(stableId, out _))
        {
            return ParseExternalChunk(context, node);
        }

        return ParseSynthetic(context, node);
    }

    private static NodeParseResult ParseRoot(ParseContext context, FormatNode node)
    {
        var fields = context.CreateFieldList();
        fields.Derived("<FileSize>", node.Range.Length, node.Range);

        var (declaredLength, firstChunkOffset) = ClipChunkReader.ReadFileHeader(context.Source);
        fields.Raw("DeclaredFileSize", declaredLength, new SourceRange(8, 8));
        fields.Raw("FirstChunkOffset", firstChunkOffset, new SourceRange(16, 8));

        var chunkCount = node.Children.Count(static child =>
            child.StableId is ClipDocumentParser.HeadStableId
                or ClipDocumentParser.SqliteStableId
                or ClipDocumentParser.FootStableId
            || child.StableId?.StartsWith("clip:exta:", StringComparison.Ordinal) == true);

        fields.Derived("<ChunkCount>", chunkCount, node.Range);
        fields.Derived(
            "<ExternalChunkCount>",
            node.Children.Count(static child => child.StableId?.StartsWith("clip:exta:", StringComparison.Ordinal) == true),
            node.Range);

        var sqlite = node.Children.FirstOrDefault(static child => child.StableId == ClipDocumentParser.SqliteStableId);
        if (sqlite is not null)
        {
            fields.Derived("<DatabaseLength>", sqlite.PayloadRange?.Length ?? 0, sqlite.Range);
        }

        var tiles = 0;
        foreach (var child in node.Children)
        {
            if (child.StableId?.StartsWith("clip:exta:", StringComparison.Ordinal) == true && child.IsContainer)
            {
                tiles += child.Children.Length;
            }
        }

        if (tiles > 0)
        {
            fields.Derived("<TileCount>", tiles, node.Range);
        }

        return Result(node, fields);
    }

    private static NodeParseResult ParseFileHeader(ParseContext context, FormatNode node)
    {
        var fields = context.CreateFieldList();
        var reader = new SourceReader(context.Source, node.Range.Offset, node.Range.Length);

        Span<byte> magic = stackalloc byte[8];
        if (node.Range.Length < ClipConstants.FileHeaderLength || reader.Remaining < ClipConstants.FileHeaderLength)
        {
            fields.Warning(DiagnosticCodes.TruncatedHeader, "The root header is truncated.", node.Range);
            return Result(node, fields);
        }

        reader.ReadExactly(magic);
        if (!magic.SequenceEqual(ClipConstants.FileMagic))
        {
            fields.Warning(DiagnosticCodes.InvalidSignature, "The root signature is not 'CSFCHUNK'.", new SourceRange(node.Range.Offset, 8));
            return Result(node, fields);
        }

        var declared = reader.ReadUInt64(Endian.Big);
        var first = reader.ReadUInt64(Endian.Big);
        fields.Raw("FileSize", declared, new SourceRange(8, 8));
        fields.Raw("FirstChunkOffset", first, new SourceRange(16, 8));
        fields.Derived("<HeaderLength>", ClipConstants.FileHeaderLength, node.Range);

        if (declared != (ulong)context.Source.Length)
        {
            fields.Warning(
                DiagnosticCodes.SchemaMismatch,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"The header declares {declared:N0} byte(s) but the file is {context.Source.Length:N0} bytes."),
                new SourceRange(8, 8));
        }

        return Result(node, fields, "FileHeader 'CSFCHUNK'");
    }

    private static NodeParseResult ParseHead(ParseContext context, FormatNode node)
    {
        var fields = context.CreateFieldList();

        if (node.Range.Length < ClipConstants.ChunkHeaderLength)
        {
            fields.Warning(DiagnosticCodes.TruncatedHeader, "The header chunk is truncated.", node.Range);
            return Result(node, fields);
        }

        var chunk = ReadChunkAt(context, node.Range.Offset);
        if (chunk is null || !ClipBodyReader.TryReadHead(context.Source, chunk.Value, out var head))
        {
            fields.Derived("<UnparsedLength>", node.Range.Length, node.Range);
            return Result(node, fields);
        }

        fields.Raw("FormatValue", head.FormatValue, new SourceRange(chunk.Value.BodyOffset, 8));
        fields.Raw("SqliteChunkOffset", head.SqliteOffset, new SourceRange(chunk.Value.BodyOffset + 8, 8));
        fields.Raw("FileIdentifierLength", head.IdentifierLength, new SourceRange(chunk.Value.BodyOffset + 16, 8));
        fields.Raw("FileIdentifier", ClipFormatting.FormatFileIdentifier(head.Identifier.Span), new SourceRange(chunk.Value.BodyOffset + 24, head.Identifier.Length));

        // The recorded offset is what a reader uses to jump straight to the database; report whether
        // it lands on a real chunk so a damaged header is visible.
        if (head.SqliteOffset == 0 || head.SqliteOffset > (ulong)context.Source.Length)
        {
            fields.Derived("<SqliteChunkPresent>", "no", node.Range);
        }
        else
        {
            var targetOffset = head.SqliteOffset <= (ulong)context.Source.Length
                ? (long)head.SqliteOffset
                : context.Source.Length;
            var target = ReadChunkAt(context, targetOffset);
            var isSqlite = target is not null && target.Value.TagName == "SqliteChunk";
            fields.Derived("<SqliteChunkPresent>", isSqlite ? "yes" : "no", node.Range);
            if (isSqlite && target is not null)
            {
                fields.Derived("<SqliteChunkLength>", target.Value.ReadableBodyLength, node.Range);
            }
        }

        fields.Derived("<BodyLength>", chunk.Value.ReadableBodyLength, node.Range);
        return Result(node, fields, "HeaderChunk 'CHNKHead'");
    }

    private static NodeParseResult ParseExternalChunk(ParseContext context, FormatNode node)
    {
        var fields = context.CreateFieldList();
        if (node.Range.Length < ClipConstants.ChunkHeaderLength)
        {
            fields.Warning(DiagnosticCodes.TruncatedHeader, "The external chunk is truncated.", node.Range);
            return Result(node, fields);
        }

        var chunk = ReadChunkAt(context, node.Range.Offset);
        if (chunk is null || !ClipBodyReader.TryReadExternalHeader(context.Source, chunk.Value, out var header))
        {
            fields.Derived("<UnparsedLength>", node.Range.Length, node.Range);
            return Result(node, fields);
        }

        fields.Raw("ExternalIdLength", header.IdentifierLength, new SourceRange(chunk.Value.BodyOffset, 8));
        fields.Raw("ExternalId", header.Identifier, new SourceRange(chunk.Value.BodyOffset + 8, (long)header.IdentifierLength));
        fields.Raw("BodyLength", header.BodyLength, new SourceRange(chunk.Value.BodyOffset + 8 + (long)header.IdentifierLength, 8));
        fields.Derived("<PayloadLength>", header.PayloadLength, node.Range);

        var kind = ClipPayloadDetection.Detect(context.Source, header.PayloadOffset, header.PayloadLength);
        fields.Derived("<PayloadKind>", kind.DisplayName(), node.Range);

        if (node.IsContainer)
        {
            // Only the tile nodes are counted; BlockStatus and BlockCheckSum are separate leaves.
            fields.Derived(
                "<TileCount>",
                node.Children.Count(static child =>
                    child.StableId?.StartsWith(ClipBlockData.TilePrefix, StringComparison.Ordinal) == true),
                node.Range);
            return Result(node, fields, string.Create(CultureInfo.InvariantCulture, $"BlockData '{header.Identifier}'"));
        }

        if (kind is ClipPayloadKind.ZlibCompressedLittleEndianLength or ClipPayloadKind.ZlibCompressedBigEndianLength)
        {
            // The length prefix is a real field; the stream itself is never inflated.
            Span<byte> prefix = stackalloc byte[6];
            if (SourceRead.ReadAtMost(context.Source, header.PayloadOffset, prefix) >= 6)
            {
                var declared = kind == ClipPayloadKind.ZlibCompressedLittleEndianLength
                    ? BinaryPrimitives.ReadUInt32LittleEndian(prefix)
                    : BinaryPrimitives.ReadUInt32BigEndian(prefix);
                fields.Raw("CompressedLength", declared, new SourceRange(header.PayloadOffset, 4));
                fields.Raw("ZlibHeader", ClipFormatting.FormatZlibHeader(prefix[4..]), new SourceRange(header.PayloadOffset + 4, 2));
                fields.Derived("<Compression>", "zlib", node.Range);
            }
        }
        else if (kind == ClipPayloadKind.ClipStudio3D)
        {
            Span<byte> prefix = stackalloc byte[4];
            if (SourceRead.ReadAtMost(context.Source, header.PayloadOffset, prefix) >= 4)
            {
                fields.Raw("HeaderLength", BinaryPrimitives.ReadUInt32LittleEndian(prefix), new SourceRange(header.PayloadOffset, 4));
                fields.Derived("<PayloadTag>", "CLIP_STUDIO_3D_DATA2", node.Range);
            }
        }

        if (header.PayloadLength != (long)Math.Min(header.BodyLength, (ulong)header.PayloadLength))
        {
            fields.Warning(
                DiagnosticCodes.SchemaMismatch,
                "The declared body length does not match the available payload.",
                node.Range);
        }

        return Result(node, fields);
    }

    private static NodeParseResult ParseSqlite(ParseContext context, FormatNode node)
    {
        var fields = context.CreateFieldList();
        if (node.Range.Length < ClipConstants.ChunkHeaderLength)
        {
            fields.Warning(DiagnosticCodes.TruncatedHeader, "The database chunk is truncated.", node.Range);
            return Result(node, fields);
        }

        var chunk = ReadChunkAt(context, node.Range.Offset);
        if (chunk is null)
        {
            fields.Derived("<UnparsedLength>", node.Range.Length, node.Range);
            return Result(node, fields);
        }

        var payloadLength = node.PayloadRange?.Length ?? chunk.Value.ReadableBodyLength;
        fields.Derived("<DatabaseLength>", payloadLength, node.Range);

        if (!ClipSqliteDatabase.TryOpen(context.Source, chunk.Value.BodyOffset, payloadLength, out var database, out var error)
            || database is null)
        {
            fields.Warning(
                DiagnosticCodes.InvalidSignature,
                string.Create(CultureInfo.InvariantCulture, $"The database could not be opened: {error}"),
                node.Range);
            return Result(node, fields);
        }

        fields.Raw("PageSize", database.PageSize, node.Range);
        fields.Raw("UsableSize", database.UsableSize, node.Range);
        fields.Raw("PageCount", database.PageCount, node.Range);
        fields.Raw("SchemaFormat", database.SchemaFormat, node.Range);
        fields.Raw("SchemaCookie", database.SchemaCookie, node.Range);
        fields.Raw("TextEncoding", string.Create(CultureInfo.InvariantCulture, $"{database.TextEncoding} ({database.EncodingName})"), node.Range);
        fields.Raw("UserVersion", database.UserVersion, node.Range);
        fields.Raw("SqliteVersion", string.Create(CultureInfo.InvariantCulture, $"{database.SqliteVersion / 1_000_000}.{database.SqliteVersion / 1_000 % 1_000}.{database.SqliteVersion % 1_000}"), node.Range);
        fields.Raw("FreelistPageCount", database.FreelistCount, node.Range);
        fields.Derived("<DeclaredByteLength>", database.DeclaredByteLength, node.Range);

        if (database.DeclaredByteLength != payloadLength)
        {
            fields.Derived("<PaddedBytes>", payloadLength - database.DeclaredByteLength, node.Range);
        }

        var schema = new List<ClipSchemaObject>();
        if (!database.TryReadSchema(schema, context.CancellationToken))
        {
            fields.Warning(
                DiagnosticCodes.SchemaMismatch,
                "The schema table could not be walked.",
                node.Range);
            return Result(node, fields);
        }

        var tables = schema.Count(static entry => entry.IsTable);
        var indexes = schema.Count(static entry => entry.IsIndex);
        var triggers = schema.Count(static entry => entry.IsTrigger);
        fields.Derived("<TableCount>", tables, node.Range);
        fields.Derived("<IndexCount>", indexes, node.Range);
        fields.Derived("<TriggerCount>", triggers, node.Range);

        // Table names are the useful part of the schema for a reader who does not have a SQL client.
        foreach (var table in schema.Where(static entry => entry.IsTable).OrderBy(static entry => entry.Name, StringComparer.Ordinal))
        {
            fields.Derived(
                string.Create(CultureInfo.InvariantCulture, $"<Table:{table.Name}>"),
                table.RootPage > 0
                    ? string.Create(CultureInfo.InvariantCulture, $"root page {table.RootPage}")
                    : "virtual or without pages",
                node.Range);
        }

        var layerCount = ClipSqliteQueries.CountRows(context, database, schema, "Layer");
        if (layerCount > 0)
        {
            fields.Derived("<LayerCount>", layerCount, node.Range);
        }

        var thumbnailCount = ClipSqliteQueries.CountRows(context, database, schema, "LayerThumbnail");
        if (thumbnailCount > 0)
        {
            fields.Derived("<LayerThumbnailCount>", thumbnailCount, node.Range);
        }

        var canvas = ClipSqliteQueries.TryReadSingleRow(context, database, schema, "Canvas");
        if (canvas is not null)
        {
            foreach (var field in canvas)
            {
                fields.Derived(field.Key, field.Value, node.Range);
            }
        }

        return Result(node, fields, "SqliteChunk 'CHNKSQLi'");
    }

    private static NodeParseResult ParseFoot(ParseContext context, FormatNode node)
    {
        var fields = context.CreateFieldList();
        if (node.Range.Length < ClipConstants.ChunkHeaderLength)
        {
            fields.Warning(DiagnosticCodes.TruncatedHeader, "The footer chunk is truncated.", node.Range);
            return Result(node, fields);
        }

        var chunk = ReadChunkAt(context, node.Range.Offset);
        fields.Derived("<BodyLength>", chunk?.ReadableBodyLength ?? 0, node.Range);
        if (chunk is not null && chunk.Value.ReadableBodyLength != 0)
        {
            fields.Derived("<UnparsedLength>", chunk.Value.ReadableBodyLength, node.Range);
        }

        return Result(node, fields, "FooterChunk 'CHNKFoot'");
    }

    private static NodeParseResult ParseTile(ParseContext context, FormatNode node)
    {
        var fields = context.CreateFieldList();
        var stableId = node.StableId ?? string.Empty;
        var separator = stableId.LastIndexOf('|');
        if (separator < 0
            || !long.TryParse(
                stableId.AsSpan(separator + 1),
                NumberStyles.Integer,
                CultureInfo.InvariantCulture,
                out var blockOffset))
        {
            fields.Derived("<UnparsedLength>", node.Range.Length, node.Range);
            return Result(node, fields);
        }

        if (!ClipBlockData.TryReadLabel(context.Source, blockOffset, node.Range.End, out var label, out var labelEnd, out var totalLength)
            || label != ClipConstants.BlockDataBeginLabel)
        {
            fields.Warning(DiagnosticCodes.InvalidSignature, "The block label could not be read.", node.Range);
            return Result(node, fields);
        }

        fields.Raw("TotalLength", totalLength, new SourceRange(blockOffset, 4));
        fields.Derived("<LabelLength>", ClipConstants.LabelLength(ClipConstants.BlockDataBeginLabel.Length), node.Range);

        if (!ClipBlockData.TryReadTileHeader(context.Source, labelEnd, node.Range.End, out var tile))
        {
            fields.Warning(DiagnosticCodes.TruncatedPayload, "The tile header is truncated.", node.Range);
            return Result(node, fields);
        }

        fields.Raw("BlockIndex", tile.Index, new SourceRange(labelEnd, 4));
        fields.Raw("ChannelCount", tile.Channels, new SourceRange(labelEnd + 4, 2));
        fields.Raw("BlockWidth", tile.Width, new SourceRange(labelEnd + 8, 4));
        fields.Raw("BlockHeight", tile.Height, new SourceRange(labelEnd + 12, 4));
        fields.Raw("HasData", tile.HasData ? "1 (present)" : "0 (empty)", new SourceRange(labelEnd + 16, 4));

        if (tile.HasData)
        {
            fields.Raw("DataLength", tile.OuterLength, new SourceRange(labelEnd + 20, 4));
            fields.Raw("CompressedLength", tile.InnerLength, new SourceRange(labelEnd + 24, 4));

            Span<byte> zlib = stackalloc byte[2];
            if (SourceRead.ReadAtMost(context.Source, tile.PayloadOffset, zlib) >= 2)
            {
                fields.Raw("ZlibHeader", ClipFormatting.FormatZlibHeader(zlib), new SourceRange(tile.PayloadOffset, 2));
                fields.Derived("<Compression>", "zlib", node.Range);
            }

            // The tile is channel-major; the byte count is arithmetic on documented fields, not a decode.
            var channels = tile.Channels;
            if (channels > 0 && tile.Width > 0 && tile.Height > 0)
            {
                var bytes = (long)channels * tile.Width * tile.Height;
                fields.Derived("<UncompressedLength>", bytes, node.Range);
            }

            fields.Derived("<PayloadLength>", tile.PayloadLength, node.Range);
        }

        if (!tile.EndLabelPresent)
        {
            fields.Warning(
                DiagnosticCodes.SchemaMismatch,
                "The block does not end with its 'BlockDataEndChunk' label.",
                node.Range);
        }

        return Result(node, fields, string.Create(CultureInfo.InvariantCulture, $"Tile[{tile.Index}]"));
    }

    private static NodeParseResult ParseBlockSummary(ParseContext context, FormatNode node, bool isChecksum)
    {
        var fields = context.CreateFieldList();
        var label = isChecksum ? ClipConstants.BlockCheckSumLabel : ClipConstants.BlockStatusLabel;

        if (!ClipBlockData.TryReadLabel(context.Source, node.Range.Offset, node.Range.End, out var read, out var labelEnd, out _)
            || read != label)
        {
            fields.Warning(DiagnosticCodes.InvalidSignature, "The summary label could not be read.", node.Range);
            return Result(node, fields);
        }

        if (!ClipBlockData.TryReadSummary(context.Source, labelEnd, node.Range.End, out _, out var summary))
        {
            fields.Warning(DiagnosticCodes.TruncatedPayload, "The summary block is truncated.", node.Range);
            return Result(node, fields);
        }

        fields.Raw("ElementCount", summary.ElementCount, new SourceRange(labelEnd + 4, 4));
        fields.Raw("ElementSize", summary.ElementSize, new SourceRange(labelEnd + 8, 4));
        fields.Derived("<Summary>", summary.Describe(), node.Range);

        // Distinct values are shown instead of thousands of identical entries; no element is dropped
        // from the count, and a varied array is reported as varied rather than sampled.
        if (summary.IsUniform)
        {
            fields.Derived("<Value>", summary.Distinct[0], node.Range);
        }
        else if (summary.Distinct.Count is > 1 and <= 8)
        {
            fields.Derived(
                "<DistinctValues>",
                string.Join(", ", summary.Distinct.Select(static value => value.ToString(CultureInfo.InvariantCulture))),
                node.Range);
        }

        return Result(node, fields, isChecksum ? "BlockCheckSum" : "BlockStatus");
    }

    private static NodeParseResult ParseSynthetic(ParseContext context, FormatNode node)
    {
        var fields = context.CreateFieldList();
        switch (node.Kind)
        {
            case NodeKind.Padding:
                fields.Derived("<PaddingLength>", node.Range.Length, node.Range);
                break;
            default:
                fields.Derived("<UnparsedLength>", node.Range.Length, node.Range);
                break;
        }

        return Result(node, fields);
    }

    /// <summary>Re-reads the sixteen-byte chunk header at <paramref name="offset"/>.</summary>
    private static ClipChunk? ReadChunkAt(ParseContext context, long offset)
    {
        if (offset < 0 || offset > context.Source.Length - ClipConstants.ChunkHeaderLength)
        {
            return null;
        }

        Span<byte> header = stackalloc byte[ClipConstants.ChunkHeaderLength];
        if (SourceRead.ReadAtMost(context.Source, offset, header) < header.Length)
        {
            return null;
        }

        var tagBytes = header[..8].ToArray();
        var bodyLength = BinaryPrimitives.ReadUInt64BigEndian(header[8..]);
        var bodyOffset = offset + ClipConstants.ChunkHeaderLength;
        var remaining = (ulong)(context.Source.Length - bodyOffset);
        var declaredEnd = bodyLength > remaining || bodyLength > (ulong)long.MaxValue
            ? context.Source.Length
            : bodyOffset + (long)bodyLength;

        return new ClipChunk(
            offset,
            bodyOffset,
            bodyLength,
            declaredEnd,
            context.Source.Length,
            ClipConstants.ChunkTagName(tagBytes),
            tagBytes);
    }

    private static bool TryGetChunkOffset(string stableId, out long offset)
    {
        offset = 0;
        return stableId.StartsWith("clip:exta:", StringComparison.Ordinal)
            && long.TryParse(
                stableId.AsSpan("clip:exta:".Length),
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
