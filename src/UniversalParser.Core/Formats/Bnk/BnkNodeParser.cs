using System.Collections.Immutable;
using System.Globalization;
using UniversalParser.Core.Binary;
using UniversalParser.Core.Formats.Riff;
using UniversalParser.Core.Model;
using UniversalParser.Core.Parsing;

namespace UniversalParser.Core.Formats.Bnk;

/// <summary>
/// Re-reads one BNK chunk, media entry or HIRC object header on demand. Embedded RIFF media
/// nodes delegate to the shared RIFF node parser so their chunk fields keep the normal RIFF rules.
/// </summary>
internal static class BnkNodeParser
{
    public static NodeParseResult Parse(ParseContext context, FormatNode node)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(node);

        if (node.StableId == "bnk-root")
        {
            return ParseRoot(node);
        }

        if (node.Name.StartsWith('<'))
        {
            return ParseSynthetic(node);
        }

        if (node.StableId?.StartsWith("riff:", StringComparison.Ordinal) == true)
        {
            return RiffNodeParser.Parse(context, node);
        }

        if (node.StableId?.StartsWith("bnk:media:", StringComparison.Ordinal) == true)
        {
            return ParseMedia(context, node);
        }

        if (node.StableId?.StartsWith("bnk:hirc:", StringComparison.Ordinal) == true)
        {
            return ParseHircObject(context, node);
        }

        return ParseChunk(context, node);
    }

    private static NodeParseResult ParseRoot(FormatNode node)
    {
        var fields = new FieldList(int.MaxValue);
        fields.Derived("<FileSize>", node.Range.Length, node.Range);
        fields.Derived(
            "<ChunkCount>",
            node.Children.Count(static child => child.StableId?.StartsWith("bnk:chunk:", StringComparison.Ordinal) == true),
            node.Range);
        fields.Note("Synthetic document root; select a chunk to inspect its fields.", node.Range);
        return Result(node, "Wwise SoundBank (BNK)", fields);
    }

    private static NodeParseResult ParseSynthetic(FormatNode node)
    {
        var fields = new FieldList(int.MaxValue);
        fields.Derived("<Length>", node.Range.Length, node.Range);
        fields.Note("This synthetic range is not a parsed BNK structure.", node.Range);
        return Result(node, node.Name, fields);
    }

    private static NodeParseResult ParseMedia(ParseContext context, FormatNode node)
    {
        var fields = context.CreateFieldList();
        var stableId = node.StableId ?? string.Empty;
        var parts = stableId.Split(':');
        if (parts.Length < 4
            || !long.TryParse(parts[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out var entryOffset))
        {
            fields.Warning(DiagnosticCodes.SchemaMismatch, "The media node does not carry a valid DIDX entry offset.", node.Range);
            return Result(node, "Media", fields);
        }

        Span<byte> entry = stackalloc byte[12];
        if (entryOffset < 0
            || context.Source.Length - entryOffset < entry.Length
            || BnkRead.ReadAtMost(context.Source, entryOffset, entry) < entry.Length)
        {
            fields.Warning(DiagnosticCodes.TruncatedPayload, "The DIDX entry for this media node is truncated.", node.Range);
            return Result(node, "Media", fields);
        }

        var mediaId = BnkRead.UInt32(entry, 0);
        fields.Raw("Offset", BnkRead.UInt32(entry, 4), new SourceRange(entryOffset + 4, 4));
        fields.Raw("Size", BnkRead.UInt32(entry, 8), new SourceRange(entryOffset + 8, 4));
        var title = string.Create(CultureInfo.InvariantCulture, $"Media '0x{mediaId:X8}'");
        return Result(node, title, fields);
    }

    private static NodeParseResult ParseHircObject(ParseContext context, FormatNode node)
    {
        var fields = context.CreateFieldList();
        var start = node.Range.Offset;
        var count = (int)Math.Min(node.Range.Length, 9);
        Span<byte> header = stackalloc byte[9];
        var read = count > 0 ? BnkRead.ReadAtMost(context.Source, start, header[..count]) : 0;
        if (read < 5)
        {
            fields.Warning(DiagnosticCodes.TruncatedHeader, "The HIRC object header is truncated.", node.Range);
            return Result(node, "HircObject", fields);
        }

        var type = header[0];
        var objectSize = BnkRead.UInt32(header, 1);
        var typeName = BnkFormatting.HircTypeName(type);
        fields.Raw(
            "type",
            string.Create(CultureInfo.InvariantCulture, $"{type} ({typeName})"),
            new SourceRange(start, 1));
        fields.Raw("size", objectSize, new SourceRange(start + 1, 4));
        if (node.Range.Length < 5 + (long)objectSize)
        {
            fields.Warning(
                DiagnosticCodes.TruncatedPayload,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"HIRC object declares {objectSize} byte(s) but only {node.Range.Length - 5} are available."),
                node.Range);
        }

        if (objectSize < 4 || read < 9)
        {
            fields.Warning(DiagnosticCodes.TruncatedPayload, "The HIRC object is shorter than its 4-byte id.", node.Range);
            return Result(node, typeName, fields);
        }

        var id = BnkRead.UInt32(header, 5);
        var payloadLength = Math.Max(0, (long)objectSize - 4);
        var availablePayload = Math.Max(0, node.Range.Length - 9);
        fields.Derived(
            "<PayloadLength>",
            payloadLength,
            new SourceRange(start + 9, Math.Min(payloadLength, availablePayload)));
        var title = string.Create(CultureInfo.InvariantCulture, $"{typeName} '0x{id:X8}'");
        return Result(node, title, fields);
    }

    private static NodeParseResult ParseChunk(ParseContext context, FormatNode node)
    {
        var fields = context.CreateFieldList();
        var start = node.Range.Offset;
        if (node.Range.Length < 8
            || !BnkRead.TryReadChunkHeader(context.Source, start, node.Range.End, out var tag, out var declaredSize))
        {
            fields.Warning(DiagnosticCodes.TruncatedHeader, "The BNK chunk header could not be read.", node.Range);
            return Result(node, node.Name, fields);
        }

        fields.Raw("size", declaredSize, new SourceRange(start + 4, 4));
        var payloadStart = start + 8;
        var payloadLength = Math.Max(0, node.Range.End - payloadStart);
        var payloadRange = new SourceRange(payloadStart, payloadLength);
        if (declaredSize > payloadLength)
        {
            fields.Warning(
                DiagnosticCodes.TruncatedPayload,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"Chunk '{BnkFormatting.FormatFourCc(tag)}' declares {declaredSize} byte(s) but only {payloadLength} are available."),
                node.Range);
        }

        switch (tag)
        {
            case "BKHD":
                ParseBankHeader(context, fields, payloadStart, payloadLength, payloadRange);
                return Result(node, BnkFormatting.ChunkTitle(tag), fields);
            case "DIDX":
                ParseDataIndex(context, fields, payloadStart, payloadLength, payloadRange);
                return Result(node, BnkFormatting.ChunkTitle(tag), fields);
            case "DATA":
                fields.Derived(
                    "<MediaCount>",
                    node.Children.Count(static child => child.StableId?.StartsWith("bnk:media:", StringComparison.Ordinal) == true),
                    node.Range);
                fields.Note("Select a media subnode to inspect its embedded RIFF structure.", node.Range);
                return Result(node, BnkFormatting.ChunkTitle(tag), fields);
            case "HIRC":
                ParseHircSection(context, fields, payloadStart, payloadLength, payloadRange);
                return Result(node, BnkFormatting.ChunkTitle(tag), fields);
            default:
                if (BnkFormatting.IsKnownChunk(tag))
                {
                    fields.Derived("<UnparsedPayloadLength>", payloadLength, payloadRange);
                }
                else
                {
                    fields.Derived("<PayloadLength>", payloadLength, payloadRange);
                    fields.Note("Unknown chunk; the entire block is unparsed.", node.Range);
                }

                return Result(node, BnkFormatting.ChunkTitle(tag), fields);
        }
    }

    private static void ParseBankHeader(
        ParseContext context,
        FieldList fields,
        long payloadStart,
        long payloadLength,
        SourceRange payloadRange)
    {
        var count = (int)Math.Min(payloadLength, 40);
        if (count <= 0)
        {
            fields.Warning(DiagnosticCodes.TruncatedPayload, "'BKHD' payload is empty.", payloadRange);
            return;
        }

        Span<byte> data = stackalloc byte[40];
        var read = BnkRead.ReadAtMost(context.Source, payloadStart, data[..count]);
        if (read < count)
        {
            fields.Warning(DiagnosticCodes.TruncatedPayload, "'BKHD' payload is truncated.", payloadRange);
        }

        uint version = 0;
        if (read >= 4)
        {
            version = BnkRead.UInt32(data, 0);
            fields.Raw("dwBankGeneratorVersion", version, new SourceRange(payloadStart, 4));
        }

        if (read >= 8)
        {
            fields.Raw("dwSoundBankID", BnkRead.UInt32(data, 4), new SourceRange(payloadStart + 4, 4));
        }

        if (read >= 12)
        {
            fields.Raw("dwLanguageID", BnkRead.UInt32(data, 8), new SourceRange(payloadStart + 8, 4));
        }

        if (read >= 16)
        {
            fields.Raw("uAlignment", BnkRead.UInt16(data, 12), new SourceRange(payloadStart + 12, 2));
            fields.Raw("uAltValues", BnkRead.UInt16(data, 14), new SourceRange(payloadStart + 14, 2));
        }

        if (read >= 20)
        {
            fields.Raw("dwProjectID", BnkRead.UInt32(data, 16), new SourceRange(payloadStart + 16, 4));
        }

        if (version >= 143 && read >= 40)
        {
            fields.Raw("dwBankType", BnkRead.UInt32(data, 20), new SourceRange(payloadStart + 20, 4));
            fields.Raw(
                "Hash",
                HexFormatting.Format(data.Slice(24, 16), 16),
                new SourceRange(payloadStart + 24, 16));
        }

        var required = version >= 143 ? 40L : 20L;
        if (payloadLength < required)
        {
            fields.Warning(
                DiagnosticCodes.TruncatedPayload,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"'BKHD' payload is {payloadLength} byte(s); version {version} requires {required}."),
                payloadRange);
        }
        else if (payloadLength > required)
        {
            fields.Derived(
                "<PaddingLength>",
                payloadLength - required,
                new SourceRange(payloadStart + required, payloadLength - required));
        }
    }

    private static void ParseDataIndex(
        ParseContext context,
        FieldList fields,
        long payloadStart,
        long payloadLength,
        SourceRange payloadRange)
    {
        var declaredRows = payloadLength / 12;
        var rows = (int)Math.Min(declaredRows, context.Limits.MaxDataLines);
        if (declaredRows > rows)
        {
            fields.Warning(
                DiagnosticCodes.LimitRecords,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"DIDX declares {declaredRows} entries; only the first {rows} are shown."),
                payloadRange);
        }

        Span<byte> entry = stackalloc byte[12];
        for (var index = 0; index < rows; index++)
        {
            context.ThrowIfCancellationRequested();
            var offset = payloadStart + ((long)index * 12);
            if (BnkRead.ReadAtMost(context.Source, offset, entry) < entry.Length)
            {
                fields.Warning(
                    DiagnosticCodes.TruncatedPayload,
                    $"DIDX entry {index} is truncated.",
                    new SourceRange(offset, Math.Max(0, payloadStart + payloadLength - offset)));
                break;
            }

            var prefix = string.Create(CultureInfo.InvariantCulture, $"MediaIndex[{index}]");
            fields.Raw($"{prefix}.id", BnkRead.UInt32(entry, 0), new SourceRange(offset, 4));
            fields.Raw($"{prefix}.offset", BnkRead.UInt32(entry, 4), new SourceRange(offset + 4, 4));
            fields.Raw($"{prefix}.size", BnkRead.UInt32(entry, 8), new SourceRange(offset + 8, 4));
        }

        var remainder = payloadLength % 12;
        if (remainder != 0)
        {
            fields.Warning(
                DiagnosticCodes.SchemaMismatch,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"DIDX payload has {remainder} trailing byte(s) that do not form a complete 12-byte entry."),
                new SourceRange(payloadStart + payloadLength - remainder, remainder));
        }
    }

    private static void ParseHircSection(
        ParseContext context,
        FieldList fields,
        long payloadStart,
        long payloadLength,
        SourceRange payloadRange)
    {
        if (payloadLength < 4 || !BnkRead.TryReadUInt32(context.Source, payloadStart, payloadStart + payloadLength, out var count))
        {
            fields.Warning(DiagnosticCodes.TruncatedPayload, "'HIRC' requires a 4-byte object count.", payloadRange);
            return;
        }

        fields.Raw("dwNumObjects", count, new SourceRange(payloadStart, 4));
        fields.Note("Select a child object to inspect its header.", payloadRange);
    }

    private static NodeParseResult Result(FormatNode node, string title, FieldList fields) =>
        new(
            title,
            node.Range,
            node.Range,
            fields.ToImmutable(),
            ImmutableArray.CreateRange(fields.Diagnostics));
}
