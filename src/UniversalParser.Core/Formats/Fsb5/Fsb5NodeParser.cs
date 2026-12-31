using System.Collections.Immutable;
using System.Globalization;
using UniversalParser.Core.Binary;
using UniversalParser.Core.Formatting;
using UniversalParser.Core.Model;
using UniversalParser.Core.Parsing;

namespace UniversalParser.Core.Formats.Fsb5;

/// <summary>
/// Re-reads FSB5 headers, sample metadata, extra chunks, names and data ranges on demand. Codec
/// payloads are never decoded.
/// </summary>
internal static class Fsb5NodeParser
{
    public static NodeParseResult Parse(ParseContext context, FormatNode node)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(node);

        if (node.StableId == "fsb5-root")
        {
            return ParseRoot(context, node);
        }

        if (node.Name.StartsWith('<'))
        {
            return ParseSynthetic(node);
        }

        if (node.StableId == "fsb5:header")
        {
            return ParseFileHeader(context, node);
        }

        if (node.StableId == "fsb5:sample-headers")
        {
            return ParseSampleHeaders(node);
        }

        if (node.StableId == "fsb5:data-container")
        {
            return ParseSampleDataContainer(node);
        }

        if (node.StableId?.StartsWith("fsb5:names:", StringComparison.Ordinal) == true)
        {
            return ParseNameTable(context, node);
        }

        if (node.StableId?.StartsWith("fsb5:sample-header:", StringComparison.Ordinal) == true)
        {
            return ParseSampleHeader(context, node);
        }

        if (node.StableId?.StartsWith("fsb5:data:", StringComparison.Ordinal) == true)
        {
            return ParseSampleData(node);
        }

        return ParseSynthetic(node);
    }

    private static NodeParseResult ParseRoot(ParseContext context, FormatNode node)
    {
        var fields = context.CreateFieldList();
        fields.Derived("<FileSize>", node.Range.Length, node.Range);
        var sampleHeaders = node.Children.FirstOrDefault(static child => child.StableId == "fsb5:sample-headers");
        fields.Derived(
            "<SampleCount>",
            sampleHeaders is null
                ? 0
                : sampleHeaders.Children.Count(static child => child.StableId?.StartsWith("fsb5:sample-header:", StringComparison.Ordinal) == true),
            node.Range);
        var data = node.Children.FirstOrDefault(static child => child.StableId == "fsb5:data-container");
        fields.Derived(
            "<SampleDataCount>",
            data is null
                ? 0
                : data.Children.Count(static child => child.StableId?.StartsWith("fsb5:data:", StringComparison.Ordinal) == true),
            node.Range);
        if (node.Range.Length >= Fsb5Read.Version1HeaderLength
            && Fsb5Read.TryReadHeader(context.Source, 0, node.Range.End, out var header))
        {
            fields.Derived("<Codec>", Fsb5Formatting.FormatCodec(header.Codec), node.Range);
        }
        else
        {
            fields.Note("The FSB5 base header is missing or truncated; codec metadata is unavailable.", node.Range);
        }

        fields.Note("Synthetic document root; select the file header, a sample header or sample data to inspect its fields.", node.Range);
        return Result(node, "FMOD SoundBank (FSB5)", fields);
    }

    private static NodeParseResult ParseFileHeader(ParseContext context, FormatNode node)
    {
        var fields = context.CreateFieldList();
        var start = node.Range.Offset;
        var limit = node.Range.End;
        if (node.Range.Length < Fsb5Read.PrefixLength
            || !Fsb5Read.TryReadHeader(context.Source, start, limit, out var header))
        {
            fields.Warning(
                DiagnosticCodes.TruncatedHeader,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"The FSB5 base header needs at least {Fsb5Read.PrefixLength} readable bytes but only {node.Range.Length} are available."),
                node.Range);
            return Result(node, "FileHeader 'FSB5'", fields);
        }

        fields.Raw("version", header.Version, new SourceRange(start + 4, 4));
        fields.Raw("sampleCount", header.SampleCount, new SourceRange(start + 8, 4));
        fields.Raw("sampleHeadersSize", header.SampleHeadersSize, new SourceRange(start + 12, 4));
        fields.Raw("nameTableSize", header.NameTableSize, new SourceRange(start + 16, 4));
        fields.Raw("sampleDataSize", header.SampleDataSize, new SourceRange(start + 20, 4));
        fields.Raw("codec", Fsb5Formatting.FormatCodec(header.Codec), new SourceRange(start + 24, 4));
        fields.Raw("reserved", header.Reserved, new SourceRange(start + 28, 4));
        if (header.Version == 1)
        {
            fields.Raw("flags", string.Create(CultureInfo.InvariantCulture, $"0x{header.Flags:X8}"), new SourceRange(start + 32, 4));
            AddHashFields(context, fields, start + 36, start + 52, limit, node);
        }
        else
        {
            fields.Raw("unknown1", header.Unknown1, new SourceRange(start + 32, 4));
            fields.Raw("unknown2", header.Unknown2, new SourceRange(start + 36, 4));
            AddHashFields(context, fields, start + 40, start + 56, limit, node);
        }

        fields.Derived(
            "<SampleDataOffset>",
            (long)header.BaseHeaderSize + header.SampleHeadersSize + header.NameTableSize,
            node.Range);
        if (header.Version is not (0 or 1))
        {
            fields.Warning(
                DiagnosticCodes.UnsupportedVersion,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"FSB5 version {header.Version} is not supported; the header is read with the version 1 layout."),
                new SourceRange(start + 4, 4));
        }

        var expected = (long)header.BaseHeaderSize
            + header.SampleHeadersSize
            + header.NameTableSize
            + header.SampleDataSize;
        if (expected != context.Source.Length)
        {
            fields.Warning(
                DiagnosticCodes.SchemaMismatch,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"FSB5 header declares {expected} total byte(s) but the file is {context.Source.Length} byte(s)."),
                node.Range);
        }

        return Result(node, "FileHeader 'FSB5'", fields);
    }

    private static void AddHashFields(
        ParseContext context,
        FieldList fields,
        long hashOffset,
        long subHashOffset,
        long limit,
        FormatNode node)
    {
        Span<byte> hash = stackalloc byte[16];
        if (hashOffset + hash.Length <= limit && Fsb5Read.ReadAtMost(context.Source, hashOffset, hash) == hash.Length)
        {
            fields.Raw("hash", HexFormatting.Format(hash, hash.Length), new SourceRange(hashOffset, hash.Length));
        }
        else
        {
            fields.Warning(DiagnosticCodes.TruncatedHeader, "The FSB5 128-bit hash is truncated.", node.Range);
        }

        Span<byte> subHash = stackalloc byte[8];
        if (subHashOffset + subHash.Length <= limit && Fsb5Read.ReadAtMost(context.Source, subHashOffset, subHash) == subHash.Length)
        {
            fields.Raw("subHash", HexFormatting.Format(subHash, subHash.Length), new SourceRange(subHashOffset, subHash.Length));
        }
        else
        {
            fields.Warning(DiagnosticCodes.TruncatedHeader, "The FSB5 64-bit sub-hash is truncated.", node.Range);
        }
    }

    private static NodeParseResult ParseSampleHeaders(FormatNode node)
    {
        var fields = new FieldList(int.MaxValue);
        fields.Derived("<SectionLength>", node.Range.Length, node.Range);
        fields.Derived(
            "<SampleHeaderCount>",
            node.Children.Count(static child => child.StableId?.StartsWith("fsb5:sample-header:", StringComparison.Ordinal) == true),
            node.Range);
        fields.Note("Select a sample header to inspect its mode word and extra chunks.", node.Range);
        return Result(node, "SampleHeaders", fields);
    }

    private static NodeParseResult ParseSampleDataContainer(FormatNode node)
    {
        var fields = new FieldList(int.MaxValue);
        fields.Derived("<DataLength>", node.Range.Length, node.Range);
        fields.Derived(
            "<SampleDataCount>",
            node.Children.Count(static child => child.StableId?.StartsWith("fsb5:data:", StringComparison.Ordinal) == true),
            node.Range);
        fields.Note("Select a sample data range to inspect its offset and length.", node.Range);
        return Result(node, "SampleData", fields);
    }

    private static NodeParseResult ParseNameTable(ParseContext context, FormatNode node)
    {
        var fields = context.CreateFieldList();
        var parts = node.StableId?.Split(':');
        if (parts is not { Length: 3 }
            || !uint.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out var sampleCount))
        {
            fields.Warning(DiagnosticCodes.SchemaMismatch, "The name table does not carry a valid sample count.", node.Range);
            return Result(node, "NameTable", fields);
        }

        var rows = (int)Math.Min(sampleCount, (long)context.Limits.MaxDataLines);
        if (sampleCount > rows)
        {
            fields.Warning(
                DiagnosticCodes.LimitRecords,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"The name table declares {sampleCount} sample(s); only the first {rows} are shown."),
                node.Range);
        }

        var start = node.Range.Offset;
        var limit = node.Range.End;
        for (var index = 0; index < rows; index++)
        {
            context.ThrowIfCancellationRequested();
            var entryOffset = start + ((long)index * 4);
            if (entryOffset > limit - 4 || !Fsb5Read.TryReadUInt32(context.Source, entryOffset, limit, out var nameOffset))
            {
                fields.Warning(
                    DiagnosticCodes.TruncatedPayload,
                    string.Create(CultureInfo.InvariantCulture, $"Name table offset entry {index} is truncated."),
                    new SourceRange(entryOffset, Math.Max(0, limit - entryOffset)));
                break;
            }

            fields.Raw(
                string.Create(CultureInfo.InvariantCulture, $"Sample[{index}].nameOffset"),
                nameOffset,
                new SourceRange(entryOffset, 4));
            if ((long)nameOffset >= node.Range.Length)
            {
                fields.Warning(
                    DiagnosticCodes.InvalidLength,
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"Sample[{index}] name offset {nameOffset} lies outside the name table."),
                    new SourceRange(entryOffset, 4));
                continue;
            }

            var nameStart = start + nameOffset;
            var remaining = limit - nameStart;
            var maxBytes = (int)Math.Min(remaining, context.Limits.MaxStringBytes);
            var buffer = new byte[maxBytes];
            var read = Fsb5Read.ReadAtMost(context.Source, nameStart, buffer);
            if (read <= 0)
            {
                continue;
            }

            var bytes = buffer.AsSpan(0, read);
            var terminator = bytes.IndexOf((byte)0);
            if (terminator >= 0)
            {
                fields.Raw(
                    string.Create(CultureInfo.InvariantCulture, $"Sample[{index}].Name"),
                    TextDecoding.DisplayPredictedNullTerminated(bytes[..(terminator + 1)]),
                    new SourceRange(nameStart, terminator + 1));
            }
            else
            {
                fields.Raw(
                    string.Create(CultureInfo.InvariantCulture, $"Sample[{index}].Name"),
                    TextDecoding.DisplayPredicted(bytes),
                    new SourceRange(nameStart, read));
                if (read < remaining)
                {
                    fields.Warning(
                        DiagnosticCodes.LimitString,
                        string.Create(
                            CultureInfo.InvariantCulture,
                            $"A sample name exceeds MaxStringBytes ({context.Limits.MaxStringBytes} bytes); only the first {read} byte(s) are shown."),
                        new SourceRange(nameStart, read));
                }
                else
                {
                    fields.Warning(
                        DiagnosticCodes.SchemaMismatch,
                        "A sample name is not NUL-terminated before the end of the name table.",
                        new SourceRange(nameStart, read));
                }
            }
        }

        return Result(node, "NameTable", fields);
    }

    private static NodeParseResult ParseSampleHeader(ParseContext context, FormatNode node)
    {
        var fields = context.CreateFieldList();
        var start = node.Range.Offset;
        var limit = node.Range.End;
        if (node.Range.Length < Fsb5Read.SampleModeLength
            || !Fsb5Read.TryReadUInt64(context.Source, start, limit, out var mode))
        {
            fields.Warning(
                DiagnosticCodes.TruncatedHeader,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"The sample header mode word needs {Fsb5Read.SampleModeLength} bytes but only {node.Range.Length} are available."),
                node.Range);
            return Result(node, "SampleHeader", fields);
        }

        fields.Raw("mode", string.Create(CultureInfo.InvariantCulture, $"0x{mode:X16}"), new SourceRange(start, 8));
        var hasExtra = (mode & 0x01) != 0;
        var rateIndex = (int)((mode >> 1) & 0x0F);
        var channelsCode = (int)((mode >> 5) & 0x03);
        var offsetBlocks = (mode >> 7) & 0x07FF_FFFF;
        var sampleFrames = (mode >> 34) & 0x3FFF_FFFF;
        long? overrideRate = null;
        int? overrideChannels = null;
        var chunkIndex = 0;
        var position = start + 8;
        while (hasExtra && position < limit)
        {
            context.ThrowIfCancellationRequested();
            if (chunkIndex >= context.Limits.MaxDataLines)
            {
                fields.Warning(DiagnosticCodes.LimitRecords, "Extra chunk count exceeds MaxDataLines; remaining chunks are not shown.", node.Range);
                break;
            }

            if (limit - position < 4 || !Fsb5Read.TryReadUInt32(context.Source, position, limit, out var chunkHeader))
            {
                fields.Warning(
                    DiagnosticCodes.TruncatedHeader,
                    "The extra chunk header is truncated.",
                    new SourceRange(position, limit - position));
                break;
            }

            var chunkStart = position;
            position += 4;
            var moreChunks = (chunkHeader & 0x01) != 0;
            var chunkSize = (chunkHeader >> 1) & 0x00FF_FFFF;
            var chunkType = (chunkHeader >> 25) & 0x7F;
            fields.Raw(
                string.Create(CultureInfo.InvariantCulture, $"Chunk[{chunkIndex}].type"),
                Fsb5Formatting.FormatChunkType(chunkType),
                new SourceRange(chunkStart, 4));
            fields.Raw(
                string.Create(CultureInfo.InvariantCulture, $"Chunk[{chunkIndex}].size"),
                chunkSize,
                new SourceRange(chunkStart, 4));
            if (chunkSize > limit - position)
            {
                fields.Warning(
                    DiagnosticCodes.TruncatedPayload,
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"Extra chunk {chunkIndex} declares {chunkSize} byte(s) but only {limit - position} are available."),
                    new SourceRange(chunkStart, limit - chunkStart));
                break;
            }

            var dataStart = position;
            position += chunkSize;
            ParseExtraChunk(context, fields, chunkIndex, chunkType, chunkSize, dataStart, limit, ref overrideRate, ref overrideChannels);
            chunkIndex++;
            hasExtra = moreChunks;
        }

        if (hasExtra && position >= limit)
        {
            fields.Warning(
                DiagnosticCodes.TruncatedPayload,
                "The extra chunk chain is truncated.",
                node.Range);
        }

        var channels = overrideChannels ?? Fsb5Formatting.ChannelsFromCode(channelsCode);
        fields.Derived("<Channels>", channels, node.Range);
        uint? sampleRate = overrideRate.HasValue ? (uint)overrideRate.Value : null;
        if (!sampleRate.HasValue)
        {
            if (Fsb5Formatting.TryGetSampleRate(rateIndex, out var baseRate))
            {
                sampleRate = baseRate;
            }
            else
            {
                fields.Warning(
                    DiagnosticCodes.SchemaMismatch,
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"Sample rate index {rateIndex} is invalid and no frequency extra chunk overrides it."),
                    new SourceRange(start, 8));
            }
        }

        if (sampleRate.HasValue)
        {
            fields.Derived("<SampleRate>", sampleRate.Value, node.Range);
        }

        fields.Derived("<DataOffset>", (long)offsetBlocks * 32L, node.Range);
        fields.Derived("<SampleFrames>", sampleFrames, node.Range);
        fields.Derived("<ExtraChunkCount>", chunkIndex, node.Range);
        return Result(node, "SampleHeader", fields);
    }

    private static void ParseExtraChunk(
        ParseContext context,
        FieldList fields,
        int chunkIndex,
        uint chunkType,
        uint chunkSize,
        long dataStart,
        long limit,
        ref long? overrideRate,
        ref int? overrideChannels)
    {
        switch (chunkType)
        {
            case 1:
                if (chunkSize < 1)
                {
                    break;
                }

                Span<byte> channel = stackalloc byte[1];
                if (Fsb5Read.ReadAtMost(context.Source, dataStart, channel) == 1)
                {
                    fields.Raw(
                        string.Create(CultureInfo.InvariantCulture, $"Chunk[{chunkIndex}].channels"),
                        channel[0],
                        new SourceRange(dataStart, 1));
                    overrideChannels = channel[0];
                }

                break;
            case 2:
                if (chunkSize >= 4 && Fsb5Read.TryReadUInt32(context.Source, dataStart, limit, out var frequency))
                {
                    fields.Raw(
                        string.Create(CultureInfo.InvariantCulture, $"Chunk[{chunkIndex}].frequency"),
                        frequency,
                        new SourceRange(dataStart, 4));
                    overrideRate = frequency;
                }

                break;
            case 3:
                if (chunkSize >= 8
                    && Fsb5Read.TryReadUInt32(context.Source, dataStart, limit, out var loopStart)
                    && Fsb5Read.TryReadUInt32(context.Source, dataStart + 4, limit, out var loopEnd))
                {
                    fields.Raw(
                        string.Create(CultureInfo.InvariantCulture, $"Chunk[{chunkIndex}].loopStart"),
                        loopStart,
                        new SourceRange(dataStart, 4));
                    fields.Raw(
                        string.Create(CultureInfo.InvariantCulture, $"Chunk[{chunkIndex}].loopEnd"),
                        loopEnd,
                        new SourceRange(dataStart + 4, 4));
                }

                break;
            case 11:
                if (chunkSize >= 8
                    && Fsb5Read.TryReadUInt32(context.Source, dataStart, limit, out var crc32)
                    && Fsb5Read.TryReadUInt32(context.Source, dataStart + 4, limit, out var seekTableSize))
                {
                    fields.Raw(
                        string.Create(CultureInfo.InvariantCulture, $"Chunk[{chunkIndex}].crc32"),
                        string.Create(CultureInfo.InvariantCulture, $"0x{crc32:X8}"),
                        new SourceRange(dataStart, 4));
                    fields.Raw(
                        string.Create(CultureInfo.InvariantCulture, $"Chunk[{chunkIndex}].seekTableSize"),
                        seekTableSize,
                        new SourceRange(dataStart + 4, 4));
                }

                break;
            default:
                break;
        }
    }

    private static NodeParseResult ParseSampleData(FormatNode node)
    {
        var fields = new FieldList(int.MaxValue);
        fields.Derived("<PayloadLength>", node.Range.Length, node.Range);
        var parts = node.StableId?.Split(':');
        if (parts is { Length: 5 }
            && long.TryParse(parts[4], NumberStyles.Integer, CultureInfo.InvariantCulture, out var dataOffset))
        {
            fields.Derived("<DataOffset>", dataOffset, node.Range);
        }

        return Result(node, "SampleData", fields);
    }

    private static NodeParseResult ParseSynthetic(FormatNode node)
    {
        var fields = new FieldList(int.MaxValue);
        fields.Derived("<Length>", node.Range.Length, node.Range);
        fields.Note("This synthetic range is not a parsed FSB5 structure.", node.Range);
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
