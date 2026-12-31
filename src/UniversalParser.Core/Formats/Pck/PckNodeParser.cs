using System.Collections.Immutable;
using System.Globalization;
using UniversalParser.Core.Binary;
using UniversalParser.Core.Formatting;
using UniversalParser.Core.Model;
using UniversalParser.Core.Parsing;

namespace UniversalParser.Core.Formats.Pck;

/// <summary>
/// Re-reads PCK header tables and data entry metadata on demand. Nested BNK/RIFF nodes are
/// dispatched by <see cref="PckParser"/> to their own node parsers.
/// </summary>
internal static class PckNodeParser
{
    public static NodeParseResult Parse(ParseContext context, FormatNode node)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(node);

        if (node.StableId == "pck-root")
        {
            return ParseRoot(node);
        }

        if (node.Name.StartsWith('<'))
        {
            return ParseSynthetic(node);
        }

        if (node.StableId == "pck:header-container")
        {
            return ParseHeaderContainer(node);
        }

        if (node.StableId == "pck:data-container")
        {
            return ParseDataContainer(node);
        }

        if (node.StableId == "pck:header")
        {
            return ParsePackageHeader(context, node);
        }

        if (node.StableId == "pck:languages")
        {
            return ParseLanguages(context, node);
        }

        if (node.StableId is { } stable)
        {
            var parts = stable.Split(':');
            if (parts.Length >= 3 && parts[0] == "pck" && parts[1] == "index"
                && PckFormatting.TryParseKindToken(parts[2], out var indexKind))
            {
                if (parts.Length == 3)
                {
                    return ParseIndex(context, node, indexKind);
                }

                if (parts.Length == 4
                    && long.TryParse(parts[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out var indexEntryOffset))
                {
                    return ParseIndexEntry(context, node, indexKind, indexEntryOffset);
                }
            }

            if (parts.Length == 4 && parts[0] == "pck" && parts[1] == "data"
                && PckFormatting.TryParseKindToken(parts[2], out var dataKind)
                && long.TryParse(parts[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out var dataEntryOffset))
            {
                return ParseDataEntry(context, node, dataKind, dataEntryOffset);
            }
        }

        return ParseSynthetic(node);
    }

    private static NodeParseResult ParseRoot(FormatNode node)
    {
        var fields = new FieldList(int.MaxValue);
        fields.Derived("<FileSize>", node.Range.Length, node.Range);
        var header = node.Children.FirstOrDefault(static child => child.StableId == "pck:header-container");
        var bankCount = 0;
        var streamCount = 0;
        var externalCount = 0;
        if (header is not null)
        {
            foreach (var child in header.Children)
            {
                if (child.StableId == "pck:index:bank")
                {
                    bankCount += child.Children.Length;
                }
                else if (child.StableId == "pck:index:stream")
                {
                    streamCount += child.Children.Length;
                }
                else if (child.StableId == "pck:index:external")
                {
                    externalCount += child.Children.Length;
                }
            }
        }

        fields.Derived("<BankCount>", bankCount, node.Range);
        fields.Derived("<StreamCount>", streamCount, node.Range);
        fields.Derived("<ExternalCount>", externalCount, node.Range);
        fields.Note("Synthetic document root; select a header table or data entry to inspect its fields.", node.Range);
        return Result(node, "Wwise File Package (PCK)", fields);
    }

    private static NodeParseResult ParseHeaderContainer(FormatNode node)
    {
        var fields = new FieldList(int.MaxValue);
        fields.Derived("<HeaderLength>", node.Range.Length, node.Range);
        fields.Derived("<DataOffset>", node.Range.End, node.Range);
        fields.Note("Select the package header, an index table, or a data entry to inspect its fields.", node.Range);
        return Result(node, "Header", fields);
    }

    private static NodeParseResult ParseDataContainer(FormatNode node)
    {
        var fields = new FieldList(int.MaxValue);
        fields.Derived("<DataLength>", node.Range.Length, node.Range);
        var entryCount = node.Children.Count(static child =>
            child.StableId?.StartsWith("pck:data:", StringComparison.Ordinal) == true);
        fields.Derived("<EntryCount>", entryCount, node.Range);
        fields.Note("Select a data entry to inspect its metadata and nested content.", node.Range);
        return Result(node, "Data", fields);
    }

    private static NodeParseResult ParsePackageHeader(ParseContext context, FormatNode node)
    {
        var fields = context.CreateFieldList();
        var start = node.Range.Offset;
        var limit = node.Range.End;
        if (node.Range.Length < PckRead.PrefixLength)
        {
            fields.Warning(DiagnosticCodes.TruncatedHeader, "The PCK package header is truncated.", node.Range);
            return Result(node, "PackageHeader 'AKPK'", fields);
        }

        if (!PckRead.TryReadUInt32(context.Source, start + 4, limit, out var headerSize)
            || !PckRead.TryReadUInt32(context.Source, start + 8, limit, out var version)
            || !PckRead.TryReadUInt32(context.Source, start + 12, limit, out var languagesSize)
            || !PckRead.TryReadUInt32(context.Source, start + 16, limit, out var banksSize)
            || !PckRead.TryReadUInt32(context.Source, start + 20, limit, out var streamsSize))
        {
            fields.Warning(DiagnosticCodes.TruncatedHeader, "The PCK package header fields are truncated.", node.Range);
            return Result(node, "PackageHeader 'AKPK'", fields);
        }

        fields.Raw("headerSize", headerSize, new SourceRange(start + 4, 4));
        fields.Raw("version", version, new SourceRange(start + 8, 4));
        fields.Raw("languagesSize", languagesSize, new SourceRange(start + 12, 4));
        fields.Raw("banksSize", banksSize, new SourceRange(start + 16, 4));
        fields.Raw("streamsSize", streamsSize, new SourceRange(start + 20, 4));
        if (node.Range.Length >= PckRead.ModernHeaderLength
            && PckRead.TryReadUInt32(context.Source, start + 24, limit, out var externalsSize))
        {
            fields.Raw("externalsSize", externalsSize, new SourceRange(start + 24, 4));
        }

        fields.Derived("<DataOffset>", 8L + headerSize, node.Range);
        if (version != 1)
        {
            fields.Warning(
                DiagnosticCodes.UnsupportedVersion,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"PCK version {version} is not supported; the header is read with the version 1 layout."),
                new SourceRange(start + 8, 4));
        }

        return Result(node, "PackageHeader 'AKPK'", fields);
    }

    private static NodeParseResult ParseLanguages(ParseContext context, FormatNode node)
    {
        var fields = context.CreateFieldList();
        var start = node.Range.Offset;
        var limit = node.Range.End;
        if (node.Range.Length < 4 || !PckRead.TryReadUInt32(context.Source, start, limit, out var count))
        {
            fields.Warning(DiagnosticCodes.TruncatedPayload, "'Languages' requires a 4-byte language count.", node.Range);
            return Result(node, "Languages", fields);
        }

        fields.Raw("count", count, new SourceRange(start, 4));
        var rows = (int)Math.Min(count, (long)context.Limits.MaxDataLines);
        if (count > rows)
        {
            fields.Warning(
                DiagnosticCodes.LimitRecords,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"'Languages' declares {count} entries; only the first {rows} are shown."),
                new SourceRange(start, 4));
        }

        for (var index = 0; index < rows; index++)
        {
            context.ThrowIfCancellationRequested();
            var entryOffset = start + 4 + ((long)index * PckRead.LanguageEntrySize);
            if (entryOffset > limit - PckRead.LanguageEntrySize)
            {
                fields.Warning(
                    DiagnosticCodes.TruncatedPayload,
                    string.Create(CultureInfo.InvariantCulture, $"Language entry {index} is truncated."),
                    new SourceRange(entryOffset, Math.Max(0, limit - entryOffset)));
                break;
            }

            if (!PckRead.TryReadUInt32(context.Source, entryOffset, limit, out var nameOffset)
                || !PckRead.TryReadUInt32(context.Source, entryOffset + 4, limit, out var languageId))
            {
                fields.Warning(
                    DiagnosticCodes.TruncatedPayload,
                    string.Create(CultureInfo.InvariantCulture, $"Language entry {index} could not be read."),
                    new SourceRange(entryOffset, limit - entryOffset));
                break;
            }

            fields.Raw(
                string.Create(CultureInfo.InvariantCulture, $"Language[{index}].nameOffset"),
                nameOffset,
                new SourceRange(entryOffset, 4));
            fields.Raw(
                string.Create(CultureInfo.InvariantCulture, $"Language[{index}].languageId"),
                languageId,
                new SourceRange(entryOffset + 4, 4));
            if ((long)nameOffset >= node.Range.Length)
            {
                fields.Warning(
                    DiagnosticCodes.InvalidLength,
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"Language entry {index} nameOffset {nameOffset} lies outside the language table."),
                    new SourceRange(entryOffset, 8));
                continue;
            }

            var nameStart = start + nameOffset;
            var name = ReadLanguageName(context, nameStart, limit, out var nameRange);
            if (name is not null)
            {
                fields.Raw(string.Create(CultureInfo.InvariantCulture, $"Language[{index}].name"), name, nameRange);
            }
        }

        return Result(node, "Languages", fields);
    }

    private static string? ReadLanguageName(ParseContext context, long nameStart, long tableEnd, out SourceRange range)
    {
        range = new SourceRange(nameStart, 0);
        var remaining = tableEnd - nameStart;
        if (remaining <= 0)
        {
            return null;
        }

        var maxBytes = (int)Math.Min(remaining, context.Limits.MaxStringBytes);
        var buffer = new byte[maxBytes];
        var read = SourceRead.ReadAtMost(context.Source, nameStart, buffer);
        if (read <= 0)
        {
            return null;
        }

        var bytes = buffer.AsSpan(0, read);
        var wide = bytes.Length >= 4 && bytes[1] == 0 && bytes[3] == 0;
        if (!wide && bytes.Length >= 2 && bytes[0] == 0 && bytes[1] != 0)
        {
            wide = true;
        }

        var terminatorSize = wide ? 2 : 1;
        var terminator = FindTerminator(bytes, terminatorSize);
        var usedLength = terminator >= 0 ? terminator + terminatorSize : read;
        range = new SourceRange(nameStart, usedLength);
        if (terminator < 0)
        {
            if (read < remaining)
            {
                context.Diagnostics.Warning(
                    DiagnosticCodes.LimitString,
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"A language name exceeds MaxStringBytes ({context.Limits.MaxStringBytes} bytes); only the first {read} byte(s) are shown."),
                    new SourceRange(nameStart, read));
            }
            else
            {
                context.Diagnostics.Warning(
                    DiagnosticCodes.SchemaMismatch,
                    "A language name is not NUL-terminated before the end of the language table.",
                    new SourceRange(nameStart, read));
            }
        }

        var encoding = wide ? TextEncodings.StrictUtf16Le : TextEncodings.StrictUtf8;
        return terminator >= 0
            ? TextDecoding.DisplayNullTerminated(bytes[..usedLength], encoding, terminatorSize)
            : TextDecoding.Display(bytes, encoding);
    }

    private static int FindTerminator(ReadOnlySpan<byte> bytes, int terminatorSize)
    {
        if (terminatorSize == 1)
        {
            return bytes.IndexOf((byte)0);
        }

        for (var index = 0; index + 1 < bytes.Length; index += 2)
        {
            if (bytes[index] == 0 && bytes[index + 1] == 0)
            {
                return index;
            }
        }

        return -1;
    }

    private static NodeParseResult ParseIndex(ParseContext context, FormatNode node, PckEntryKind kind)
    {
        var fields = context.CreateFieldList();
        var start = node.Range.Offset;
        if (node.Range.Length < 4 || !PckRead.TryReadUInt32(context.Source, start, node.Range.End, out var count))
        {
            fields.Warning(
                DiagnosticCodes.TruncatedPayload,
                string.Create(CultureInfo.InvariantCulture, $"'{PckFormatting.IndexTitle(kind)}' requires a 4-byte entry count."),
                node.Range);
            return Result(node, PckFormatting.IndexTitle(kind), fields);
        }

        fields.Raw("count", count, new SourceRange(start, 4));
        return Result(node, PckFormatting.IndexTitle(kind), fields);
    }

    private static NodeParseResult ParseIndexEntry(
        ParseContext context,
        FormatNode node,
        PckEntryKind kind,
        long entryOffset)
    {
        var fields = context.CreateFieldList();
        if (!PckRead.TryReadEntry(context.Source, entryOffset, node.Range.End, kind, 0, entryOffset, out var entry)
            || entryOffset != node.Range.Offset)
        {
            fields.Warning(
                DiagnosticCodes.TruncatedPayload,
                string.Create(CultureInfo.InvariantCulture, $"The {PckFormatting.IndexTitle(kind)} entry is truncated."),
                node.Range);
            return Result(node, PckFormatting.IndexEntryFallbackTitle(kind), fields);
        }

        AddEntryFields(fields, kind, entry, entryOffset);
        if (kind == PckEntryKind.Stream)
        {
            fields.Derived("<Entry>", entry.Id, new SourceRange(entryOffset, 4));
        }
        else if (kind == PckEntryKind.External)
        {
            fields.Derived("<Entry>", entry.Id, new SourceRange(entryOffset, 8));
        }

        return Result(node, PckFormatting.IndexEntryTitle(kind, entry.Id), fields);
    }

    private static NodeParseResult ParseDataEntry(
        ParseContext context,
        FormatNode node,
        PckEntryKind kind,
        long entryOffset)
    {
        var fields = context.CreateFieldList();
        var entrySize = PckFormatting.EntrySize(kind);
        var entryLimit = Math.Min(context.Source.Length, entryOffset + entrySize);
        if (entryOffset < 0
            || !PckRead.TryReadEntry(context.Source, entryOffset, entryLimit, kind, 0, entryOffset, out var entry))
        {
            fields.Warning(
                DiagnosticCodes.TruncatedPayload,
                string.Create(CultureInfo.InvariantCulture, $"The {PckFormatting.DataFallbackTitle(kind)} entry metadata is truncated."),
                node.Range);
            return Result(node, PckFormatting.DataFallbackTitle(kind), fields);
        }

        AddEntryFields(fields, kind, entry, entryOffset);
        if (!PckRead.TryComputeOffset(entry.BlockSize, entry.StartBlock, out var fileOffset))
        {
            fields.Warning(
                DiagnosticCodes.InvalidLength,
                "The entry offset overflows 64-bit arithmetic.",
                node.Range);
        }
        else
        {
            fields.Derived("<FileOffset>", fileOffset, node.Range);
        }

        if (node.Range.Length < entry.Size)
        {
            fields.Warning(
                DiagnosticCodes.TruncatedPayload,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"Entry declares {entry.Size} byte(s) but only {node.Range.Length} are available."),
                node.Range);
        }

        return Result(node, PckFormatting.DataTitle(kind, entry.Id), fields);
    }

    private static void AddEntryFields(FieldList fields, PckEntryKind kind, PckEntry entry, long entryOffset)
    {
        var idSize = kind == PckEntryKind.External ? 8 : 4;
        fields.Raw("blockSize", entry.BlockSize, new SourceRange(entryOffset + idSize, 4));
        fields.Raw("size", entry.Size, new SourceRange(entryOffset + idSize + 4, 4));
        fields.Raw("startBlock", entry.StartBlock, new SourceRange(entryOffset + idSize + 8, 4));
        fields.Raw("languageId", entry.LanguageId, new SourceRange(entryOffset + idSize + 12, 4));
    }

    private static NodeParseResult ParseSynthetic(FormatNode node)
    {
        var fields = new FieldList(int.MaxValue);
        fields.Derived("<Length>", node.Range.Length, node.Range);
        fields.Note("This synthetic range is not a parsed PCK structure.", node.Range);
        return Result(node, node.Name, fields);
    }

    private static NodeParseResult Result(FormatNode node, string title, FieldList fields) =>
        new(
            title,
            node.Range,
            node.Range,
            fields.ToImmutable(),
            ImmutableArray.CreateRange(fields.Diagnostics));
}
