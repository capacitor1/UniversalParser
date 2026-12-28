using System.Buffers.Binary;
using System.Globalization;
using UniversalParser.Core.Binary;
using UniversalParser.Core.Formats.Embedded;
using UniversalParser.Core.Model;
using UniversalParser.Core.Parsing;

namespace UniversalParser.Core.Formats.BluRay;

/// <summary>
/// Re-reads one CLPI node on demand: the header, ClipInfo, SequenceInfo, ProgramInfo, CPI or
/// ClipMark. Each reader stays inside the node range it was given.
/// </summary>
internal static class ClpiNodeParser
{
    public static NodeParseResult Parse(ParseContext context, FormatNode node)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(node);

        return (node.StableId ?? string.Empty) switch
        {
            "clpi-root" => ParseRoot(node),
            "clpi:header" => ParseHeader(context, node),
            "clpi:clipinfo" => ParseClipInfo(context, node),
            "clpi:sequence" => ParseSequenceInfo(context, node),
            "clpi:program" => ParseProgramInfo(context, node),
            "clpi:cpi" => ParseCpi(context, node),
            "clpi:marks" => ParseMarks(context, node),
            _ => Placeholder(node),
        };
    }

    private static NodeParseResult ParseRoot(FormatNode node)
    {
        var fields = new FieldList(int.MaxValue);
        fields.Derived("<FileSize>", node.Range.Length, node.Range);
        return Result(node, fields, "ClipInformation");
    }

    private static NodeParseResult ParseHeader(ParseContext context, FormatNode node)
    {
        var fields = context.CreateFieldList();
        Span<byte> raw = stackalloc byte[BluRayConstants.ClipInfoHeaderLength];
        if (SourceRead.ReadAtMost(context.Source, 0, raw) < raw.Length)
        {
            fields.Warning(DiagnosticCodes.TruncatedHeader, "The CLPI header is truncated.", node.Range);
            return Result(node, fields, "Header 'HDMV'");
        }

        fields.Raw("type_indicator", BluRayFormatting.FormatIdentifier(raw[..4]), new SourceRange(0, 4));
        fields.Raw("version_number", BluRayFormatting.FormatVersion(raw[4..8]), new SourceRange(4, 4));
        fields.Raw("SequenceInfo_start", BinaryPrimitives.ReadUInt32BigEndian(raw[8..]), new SourceRange(8, 4));
        fields.Raw("ProgramInfo_start", BinaryPrimitives.ReadUInt32BigEndian(raw[12..]), new SourceRange(12, 4));
        fields.Raw("CPI_start", BinaryPrimitives.ReadUInt32BigEndian(raw[16..]), new SourceRange(16, 4));
        fields.Raw("ClipMark_start", BinaryPrimitives.ReadUInt32BigEndian(raw[20..]), new SourceRange(20, 4));
        fields.Raw("ExtensionData_start", BinaryPrimitives.ReadUInt32BigEndian(raw[24..]), new SourceRange(24, 4));
        fields.Raw("reserved", HexFormatting.Format(raw[28..40], 12), new SourceRange(28, 12));
        return Result(node, fields, "Header 'HDMV'");
    }

    /// <summary>
    /// ClipInfo: <c>u32</c> length, reserved, clip_stream_type, application_type, one flag word
    /// (31 reserved bits + is_ATC_delta), TS_recording_rate, number_of_source_packets, 128 reserved
    /// bytes, a sized TS_type_info block and optional ATC delta / font tables.
    /// </summary>
    private static NodeParseResult ParseClipInfo(ParseContext context, FormatNode node)
    {
        var fields = context.CreateFieldList();
        var data = new BigEndianReader(context.Source, node.Range.Offset, node.Range.Length);

        if (!data.TryUInt32BE(out var length))
        {
            Truncated(fields, data, "length");
            return Result(node, fields, "ClipInfo");
        }

        fields.Raw("length", length, data.LastRange);

        if (!data.TryUInt16BE(out var reserved)
            || !data.TryByte(out var streamType)
            || !data.TryByte(out var applicationType))
        {
            Truncated(fields, data, "ClipInfo header");
            return Result(node, fields, "ClipInfo");
        }

        fields.Raw("reserved", reserved, new SourceRange(data.LastRange.Offset - 3, 2));
        fields.Raw("clip_stream_type", BluRayFormatting.FormatClipStreamType(streamType), new SourceRange(data.LastRange.Offset - 2, 1));
        fields.Raw("application_type", BluRayFormatting.FormatApplicationType(applicationType), data.LastRange);

        if (!data.TryUInt32BE(out var flags))
        {
            Truncated(fields, data, "is_ATC_delta");
            return Result(node, fields, "ClipInfo");
        }

        var isAtcDelta = (flags & 1) != 0;
        fields.Raw("is_ATC_delta", (isAtcDelta ? 1 : 0).ToString(CultureInfo.InvariantCulture), data.LastRange);

        if (!data.TryUInt32BE(out var recordingRate) || !data.TryUInt32BE(out var sourcePackets))
        {
            Truncated(fields, data, "TS_recording_rate or number_of_source_packets");
            return Result(node, fields, "ClipInfo");
        }

        fields.Raw("TS_recording_rate", recordingRate, new SourceRange(data.LastRange.Offset - 4, 4));
        fields.Raw("number_of_source_packets", sourcePackets, data.LastRange);

        if (!data.TryReadBytes(new byte[128]))
        {
            Truncated(fields, data, "reserved (128 bytes)");
            return Result(node, fields, "ClipInfo");
        }

        fields.Raw("reserved_128", HexFormatting.Format(context.Source.Length > 0 ? ReadAt(context, data.LastRange) : [], 32), data.LastRange);

        ParseTsTypeInfo(context, fields, data);

        if (isAtcDelta)
        {
            ParseAtcDeltas(context, fields, data);
        }

        if (applicationType == 6)
        {
            ParseFonts(context, fields, data);
        }

        Remaining(fields, data);
        return Result(node, fields, "ClipInfo");
    }

    private static void ParseTsTypeInfo(ParseContext context, FieldList fields, BigEndianReader data)
    {
        if (!data.TryUInt16BE(out var length))
        {
            Truncated(fields, data, "TS_type_info length");
            return;
        }

        fields.Raw("TS_type_info.length", length, data.LastRange);
        if (length > data.Remaining)
        {
            fields.Warning(
                DiagnosticCodes.TruncatedPayload,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"TS_type_info declares {length} byte(s) but only {data.Remaining} remain in ClipInfo."),
                data.CurrentRange);
            data.SkipRemaining();
            return;
        }

        if (length == 0)
        {
            return;
        }

        var info = new BigEndianReader(context.Source, data.Position, length);
        if (info.TryByte(out var validity))
        {
            fields.Raw("TS_type_info.validity", string.Create(CultureInfo.InvariantCulture, $"0x{validity:X2}"), info.LastRange);
        }

        Span<byte> formatId = stackalloc byte[4];
        if (info.TryReadBytes(formatId))
        {
            fields.Raw("TS_type_info.format_identifier", BluRayFormatting.FormatIdentifier(formatId), info.LastRange);
        }

        data.Skip(length);
    }

    private static void ParseAtcDeltas(ParseContext context, FieldList fields, BigEndianReader data)
    {
        if (!data.TryByte(out var reserved) || !data.TryByte(out var count))
        {
            Truncated(fields, data, "ATC_delta_count");
            return;
        }

        fields.Raw("reserved_atc_delta", reserved, new SourceRange(data.LastRange.Offset - 2, 1));
        fields.Raw("ATC_delta_count", count, data.LastRange);

        var limit = Math.Min(count, context.Limits.MaxDataLines);
        if (count > limit)
        {
            fields.Warning(
                DiagnosticCodes.LimitRecords,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"ClipInfo declares {count} ATC delta entries; only the first {limit} are read."),
                data.CurrentRange);
        }

        for (var index = 0; index < limit; index++)
        {
            context.ThrowIfCancellationRequested();
            if (!data.TryUInt32BE(out var delta))
            {
                Truncated(fields, data, $"ATC_delta[{index}].delta");
                return;
            }

            var fileId = new byte[5];
            var fileCode = new byte[4];
            if (!data.TryReadBytes(fileId) || !data.TryReadBytes(fileCode) || !data.TryByte(out _))
            {
                Truncated(fields, data, $"ATC_delta[{index}]");
                return;
            }

            var key = string.Create(CultureInfo.InvariantCulture, $"ATC_delta[{index}]");
            fields.Raw($"{key}.delta", delta, new SourceRange(data.LastRange.Offset - 14, 4));
            fields.Raw($"{key}.file_id", BluRayFormatting.FormatIdentifier(fileId), new SourceRange(data.LastRange.Offset - 10, 5));
            fields.Raw($"{key}.file_code", BluRayFormatting.FormatIdentifier(fileCode), new SourceRange(data.LastRange.Offset - 5, 4));
        }
    }

    private static void ParseFonts(ParseContext context, FieldList fields, BigEndianReader data)
    {
        if (!data.TryByte(out var reserved) || !data.TryByte(out var count))
        {
            Truncated(fields, data, "font count");
            return;
        }

        fields.Raw("reserved_fonts", reserved, new SourceRange(data.LastRange.Offset - 2, 1));
        fields.Raw("number_of_fonts", count, data.LastRange);

        var limit = Math.Min(count, context.Limits.MaxDataLines);
        for (var index = 0; index < limit; index++)
        {
            context.ThrowIfCancellationRequested();
            var fileId = new byte[5];
            if (!data.TryReadBytes(fileId) || !data.TryByte(out _))
            {
                Truncated(fields, data, $"font[{index}]");
                return;
            }

            fields.Raw(
                string.Create(CultureInfo.InvariantCulture, $"font[{index}].file_id"),
                BluRayFormatting.FormatIdentifier(fileId),
                new SourceRange(data.LastRange.Offset - 6, 5));
        }
    }

    // ---- sections ---------------------------------------------------------------------------

    private static NodeParseResult ParseSequenceInfo(ParseContext context, FormatNode node)
    {
        var fields = context.CreateFieldList();
        var data = new BigEndianReader(context.Source, node.Range.Offset, node.Range.Length);

        if (!data.TryUInt32BE(out var length))
        {
            Truncated(fields, data, "length");
            return Result(node, fields, "SequenceInfo");
        }

        fields.Raw("length", length, data.LastRange);

        if (!data.TryByte(out var reserved) || !data.TryByte(out var atcCount))
        {
            Truncated(fields, data, "SequenceInfo header");
            return Result(node, fields, "SequenceInfo");
        }

        fields.Raw("reserved", reserved, new SourceRange(data.LastRange.Offset - 2, 1));
        fields.Raw("number_of_ATC_sequences", atcCount, data.LastRange);

        var atcLimit = Math.Min(atcCount, context.Limits.MaxDataLines);
        if (atcCount > atcLimit)
        {
            fields.Warning(DiagnosticCodes.LimitRecords, LimitMessage("ATC sequences", atcCount, atcLimit), data.CurrentRange);
        }

        for (var atc = 0; atc < atcLimit; atc++)
        {
            context.ThrowIfCancellationRequested();
            if (!data.TryUInt32BE(out var spnAtcStart)
                || !data.TryByte(out var stcCount)
                || !data.TryByte(out var offsetStcId))
            {
                Truncated(fields, data, $"ATC_sequence[{atc}]");
                return Result(node, fields, "SequenceInfo");
            }

            var atcKey = string.Create(CultureInfo.InvariantCulture, $"ATC_sequence[{atc}]");
            fields.Raw($"{atcKey}.SPN_ATC_start", spnAtcStart, new SourceRange(data.LastRange.Offset - 6, 4));
            fields.Raw($"{atcKey}.number_of_STC_sequences", stcCount, new SourceRange(data.LastRange.Offset - 2, 1));
            fields.Raw($"{atcKey}.offset_STC_id", offsetStcId, data.LastRange);

            var stcLimit = Math.Min(stcCount, context.Limits.MaxDataLines);
            if (stcCount > stcLimit)
            {
                fields.Warning(DiagnosticCodes.LimitRecords, LimitMessage("STC sequences", stcCount, stcLimit), data.CurrentRange);
            }

            for (var stc = 0; stc < stcLimit; stc++)
            {
                context.ThrowIfCancellationRequested();
                if (!data.TryUInt16BE(out var pcrPid)
                    || !data.TryUInt32BE(out var spnStcStart)
                    || !data.TryUInt32BE(out var startTime)
                    || !data.TryUInt32BE(out var endTime))
                {
                    Truncated(fields, data, $"{atcKey}.STC_sequence[{stc}]");
                    return Result(node, fields, "SequenceInfo");
                }

                var stcKey = string.Create(CultureInfo.InvariantCulture, $"{atcKey}.STC_sequence[{stc}]");
                fields.Raw($"{stcKey}.PCR_PID", pcrPid, new SourceRange(data.LastRange.Offset - 14, 2));
                fields.Raw($"{stcKey}.SPN_STC_start", spnStcStart, new SourceRange(data.LastRange.Offset - 12, 4));
                fields.Raw($"{stcKey}.presentation_start_time", startTime, new SourceRange(data.LastRange.Offset - 8, 4));
                fields.Derived($"<{stcKey}.presentation_start_seconds>", BluRayFormatting.FormatTicks(startTime));
                fields.Raw($"{stcKey}.presentation_end_time", endTime, data.LastRange);
                fields.Derived($"<{stcKey}.presentation_end_seconds>", BluRayFormatting.FormatTicks(endTime));
            }
        }

        Remaining(fields, data);
        return Result(node, fields, "SequenceInfo");
    }

    private static NodeParseResult ParseProgramInfo(ParseContext context, FormatNode node)
    {
        var fields = context.CreateFieldList();
        var data = new BigEndianReader(context.Source, node.Range.Offset, node.Range.Length);

        if (!data.TryUInt32BE(out var length))
        {
            Truncated(fields, data, "length");
            return Result(node, fields, "ProgramInfo");
        }

        fields.Raw("length", length, data.LastRange);

        if (!data.TryByte(out var reserved) || !data.TryByte(out var programCount))
        {
            Truncated(fields, data, "ProgramInfo header");
            return Result(node, fields, "ProgramInfo");
        }

        fields.Raw("reserved", reserved, new SourceRange(data.LastRange.Offset - 2, 1));
        fields.Raw("number_of_programs", programCount, data.LastRange);

        var programLimit = Math.Min(programCount, context.Limits.MaxDataLines);
        if (programCount > programLimit)
        {
            fields.Warning(DiagnosticCodes.LimitRecords, LimitMessage("programs", programCount, programLimit), data.CurrentRange);
        }

        for (var program = 0; program < programLimit; program++)
        {
            context.ThrowIfCancellationRequested();
            if (!data.TryUInt32BE(out var spnStart)
                || !data.TryUInt16BE(out var programMapPid)
                || !data.TryByte(out var streamCount)
                || !data.TryByte(out var groupCount))
            {
                Truncated(fields, data, $"program[{program}]");
                return Result(node, fields, "ProgramInfo");
            }

            var programKey = string.Create(CultureInfo.InvariantCulture, $"program[{program}]");
            fields.Raw($"{programKey}.SPN_program_sequence_start", spnStart, new SourceRange(data.LastRange.Offset - 8, 4));
            fields.Raw($"{programKey}.program_map_PID", programMapPid, new SourceRange(data.LastRange.Offset - 4, 2));
            fields.Raw($"{programKey}.number_of_streams", streamCount, new SourceRange(data.LastRange.Offset - 2, 1));
            fields.Raw($"{programKey}.number_of_groups", groupCount, data.LastRange);

            var streamLimit = Math.Min(streamCount, context.Limits.MaxDataLines);
            for (var stream = 0; stream < streamLimit; stream++)
            {
                context.ThrowIfCancellationRequested();
                if (!data.TryUInt16BE(out var pid) || !data.TryByte(out var attributeLength))
                {
                    Truncated(fields, data, $"{programKey}.stream[{stream}]");
                    return Result(node, fields, "ProgramInfo");
                }

                var streamKey = string.Create(CultureInfo.InvariantCulture, $"{programKey}.stream[{stream}]");
                fields.Raw($"{streamKey}.PID", pid, new SourceRange(data.LastRange.Offset - 3, 2));
                fields.Raw($"{streamKey}.attribute_length", attributeLength, data.LastRange);

                if (attributeLength > data.Remaining)
                {
                    fields.Warning(
                        DiagnosticCodes.TruncatedPayload,
                        string.Create(
                            CultureInfo.InvariantCulture,
                            $"{streamKey} declares {attributeLength} attribute byte(s) but only {data.Remaining} remain."),
                        data.CurrentRange);
                    return Result(node, fields, "ProgramInfo");
                }

                // The attribute block holds coding type plus format and closes with a 12-byte ISRC.
                var attribute = new BigEndianReader(context.Source, data.Position, attributeLength);
                ParseProgramStreamAttribute(fields, streamKey, attribute);
                var isrc = new byte[12];
                if (attribute.TryReadBytes(isrc))
                {
                    fields.Raw($"{streamKey}.ISRC", BluRayFormatting.FormatIdentifier(isrc), attribute.LastRange);
                }

                if (attribute.Remaining > 0)
                {
                    fields.Derived($"<{streamKey}.UnparsedLength>", attribute.Remaining, attribute.CurrentRange);
                }

                data.Skip(attributeLength);
            }
        }

        Remaining(fields, data);
        return Result(node, fields, "ProgramInfo");
    }

    private static void ParseProgramStreamAttribute(FieldList fields, string key, BigEndianReader attribute)
    {
        if (!attribute.TryByte(out var codingType))
        {
            return;
        }

        fields.Raw($"{key}.coding_type", BluRayFormatting.FormatCodingType(codingType), attribute.LastRange);

        if (codingType is 0x01 or 0x02 or 0x1B or 0x20 or 0x24 or 0xEA)
        {
            if (attribute.TryByte(out var video))
            {
                fields.Raw($"{key}.video_format", BluRayFormatting.FormatVideoFormat(video >> 4), new SourceRange(attribute.LastRange.Offset, 1));
                fields.Raw($"{key}.frame_rate", BluRayFormatting.FormatFrameRate(video & 0x0F), new SourceRange(attribute.LastRange.Offset, 1));
            }

            if (attribute.TryByte(out var aspect))
            {
                fields.Raw($"{key}.aspect_ratio", BluRayFormatting.FormatAspectRatio(aspect >> 4), new SourceRange(attribute.LastRange.Offset, 1));
                fields.Raw($"{key}.oc_flag", ((aspect >> 1) & 1).ToString(CultureInfo.InvariantCulture), new SourceRange(attribute.LastRange.Offset, 1));
            }

            return;
        }

        if (codingType is 0x90 or 0x91 or 0xA0)
        {
            ReadLanguage(fields, attribute, key + ".language");
            return;
        }

        if (codingType == 0x92)
        {
            if (attribute.TryByte(out var charCode))
            {
                fields.Raw($"{key}.character_code", charCode, attribute.LastRange);
            }

            ReadLanguage(fields, attribute, key + ".language");
            return;
        }

        if (!attribute.TryByte(out var audio))
        {
            return;
        }

        fields.Raw($"{key}.audio_format", BluRayFormatting.FormatAudioFormat(audio >> 4), new SourceRange(attribute.LastRange.Offset, 1));
        fields.Raw($"{key}.audio_rate", BluRayFormatting.FormatAudioRate(audio & 0x0F), new SourceRange(attribute.LastRange.Offset, 1));
        ReadLanguage(fields, attribute, key + ".language");
    }

    // ---- CPI (EP map) -----------------------------------------------------------------------

    /// <summary>
    /// CPI: <c>u32</c> length, a 16-bit word holding 12 reserved bits and the 4-bit CPI_type, then the
    /// EP map header (reserved byte, stream count) and one entry per stream. Entry offsets are
    /// relative to the CPI length field. Each entry's EP map starts with a <c>u32</c> offset to its
    /// fine table, followed by the coarse table and then the fine table.
    /// </summary>
    private static NodeParseResult ParseCpi(ParseContext context, FormatNode node)
    {
        var fields = context.CreateFieldList();
        var section = node.Range;
        var data = new BigEndianReader(context.Source, section.Offset, section.Length);

        if (!data.TryUInt32BE(out var length))
        {
            Truncated(fields, data, "length");
            return Result(node, fields, "CPI");
        }

        fields.Raw("length", length, data.LastRange);

        if (!data.TryUInt16BE(out var typeWord))
        {
            Truncated(fields, data, "CPI_type");
            return Result(node, fields, "CPI");
        }

        fields.Raw("CPI_type", (typeWord & 0x0F).ToString(CultureInfo.InvariantCulture), data.LastRange);

        // EP-map offsets are relative to the byte right after the CPI_type word, not the section start.
        var epMapBase = section.Offset + 6;
        if (!data.TryByte(out var reserved) || !data.TryByte(out var streamCount))
        {
            Truncated(fields, data, "EP_map header");
            return Result(node, fields, "CPI");
        }

        fields.Raw("EP_map.reserved", reserved, new SourceRange(data.LastRange.Offset - 2, 1));
        fields.Raw("EP_map.number_of_stream_PID", streamCount, data.LastRange);

        var entries = new List<EpMapHeader>(streamCount);
        var limit = Math.Min(streamCount, context.Limits.MaxDataLines);
        if (streamCount > limit)
        {
            fields.Warning(DiagnosticCodes.LimitRecords, LimitMessage("EP map entries", streamCount, limit), data.CurrentRange);
        }

        for (var index = 0; index < limit; index++)
        {
            context.ThrowIfCancellationRequested();
            var entryOffset = data.Position;
            if (!data.TryUInt16BE(out var pid)
                || !data.TryUInt16BE(out var typeAndCoarse)
                || !data.TryUInt16BE(out var fineHigh)
                || !data.TryUInt16BE(out var fineLow)
                || !data.TryUInt32BE(out var epMapStart))
            {
                Truncated(fields, data, $"EP_map.entry[{index}]");
                return Result(node, fields, "CPI");
            }

            // Second word: 10 reserved bits, 4-bit EP_stream_type, 16-bit coarse count. Third and
            // fourth words: 2 reserved bits then the 18-bit fine count.
            var epStreamType = (typeAndCoarse >> 12) & 0xF;
            var coarseCount = typeAndCoarse & 0x0FFF;
            var fineCount = ((fineHigh & 0x3) << 16) | fineLow;
            entries.Add(new EpMapHeader(pid, epStreamType, coarseCount, fineCount, epMapStart));

            var key = string.Create(CultureInfo.InvariantCulture, $"EP_map.entry[{index}]");
            fields.Raw($"{key}.PID", pid, new SourceRange(entryOffset, 2));
            fields.Raw($"{key}.EP_stream_type", epStreamType.ToString(CultureInfo.InvariantCulture), new SourceRange(entryOffset + 2, 2));
            fields.Raw($"{key}.number_of_EP_coarse", coarseCount, new SourceRange(entryOffset + 2, 2));
            fields.Raw($"{key}.number_of_EP_fine", fineCount, new SourceRange(entryOffset + 4, 4));
            fields.Raw($"{key}.EP_map_start", epMapStart, new SourceRange(entryOffset + 8, 4));
        }

        foreach (var (entry, index) in entries.Select((value, position) => (value, position)))
        {
            ParseEpMap(context, fields, section, epMapBase, entry, index);
        }

        Remaining(fields, data);
        return Result(node, fields, "CPI");
    }

    private static void ParseEpMap(
        ParseContext context,
        FieldList fields,
        SourceRange section,
        long epMapBase,
        EpMapHeader entry,
        int index)
    {
        var key = string.Create(CultureInfo.InvariantCulture, $"EP_map.entry[{index}]");
        var start = epMapBase + entry.EpMapStart;
        if (start < section.Offset || start + 4 > section.End)
        {
            fields.Warning(
                DiagnosticCodes.InvalidLength,
                string.Create(CultureInfo.InvariantCulture, $"{key} points outside the CPI section."),
                section);
            return;
        }

        var data = new BigEndianReader(context.Source, start, section.End - start);
        if (!data.TryUInt32BE(out var fineTableStart))
        {
            return;
        }

        fields.Raw($"{key}.fine_table_start", fineTableStart, data.LastRange);

        var coarseStart = data.Position;
        var coarseFits = (int)Math.Min(int.MaxValue, Math.Max(0, (section.End - coarseStart) / BluRayConstants.CoarseEntryLength));
        var coarseCount = Math.Min(Math.Min(entry.CoarseCount, coarseFits), context.Limits.MaxDataLines);
        if (entry.CoarseCount > coarseFits)
        {
            fields.Warning(
                DiagnosticCodes.TruncatedPayload,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"{key} declares {entry.CoarseCount} coarse EP entries but only {coarseFits} fit in the section."),
                section);
        }

        // Coarse entry: 18-bit fine reference, 14-bit PTS and a 32-bit SPN, packed in 8 bytes.
        var coarseCursor = new BigEndianBitCursor(context.Source, coarseStart, coarseCount * BluRayConstants.CoarseEntryLength);
        for (var coarse = 0; coarse < coarseCount; coarse++)
        {
            context.ThrowIfCancellationRequested();
            var coarseKey = string.Create(CultureInfo.InvariantCulture, $"{key}.EP_coarse[{coarse}]");
            var entryStart = coarseStart + (coarse * BluRayConstants.CoarseEntryLength);
            var reference = coarseCursor.ReadBits(18);
            var pts = coarseCursor.ReadBits(14);
            var spn = coarseCursor.ReadBits(32);
            fields.Raw($"{coarseKey}.ref_ep_fine_id", reference, new SourceRange(entryStart, 3));
            fields.Raw($"{coarseKey}.PTS_EP_coarse", pts, new SourceRange(entryStart, 2));
            fields.Raw($"{coarseKey}.SPN_EP_coarse", spn, new SourceRange(entryStart + 4, 4));
        }

        var fineStart = start + fineTableStart;
        if (fineStart < section.Offset || fineStart >= section.End)
        {
            fields.Warning(
                DiagnosticCodes.InvalidLength,
                string.Create(CultureInfo.InvariantCulture, $"{key}.fine_table_start points outside the CPI section."),
                section);
            return;
        }

        var fineFits = (int)Math.Min(int.MaxValue, Math.Max(0, (section.End - fineStart) / BluRayConstants.FineEntryLength));
        var fineCount = Math.Min(Math.Min(entry.FineCount, fineFits), context.Limits.MaxDataLines);
        if (entry.FineCount > fineFits)
        {
            fields.Warning(
                DiagnosticCodes.TruncatedPayload,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"{key} declares {entry.FineCount} fine EP entries but only {fineFits} fit in the section."),
                section);
        }

        // Fine entry: angle-change flag, 3-bit end offset, 11-bit PTS and 17-bit SPN, packed in 4 bytes.
        var fineCursor = new BigEndianBitCursor(context.Source, fineStart, fineCount * BluRayConstants.FineEntryLength);
        for (var fine = 0; fine < fineCount; fine++)
        {
            context.ThrowIfCancellationRequested();
            var fineKey = string.Create(CultureInfo.InvariantCulture, $"{key}.EP_fine[{fine}]");
            var entryStart = fineStart + (fine * BluRayConstants.FineEntryLength);
            var angleChange = fineCursor.ReadBits(1);
            var endOffset = fineCursor.ReadBits(3);
            var pts = fineCursor.ReadBits(11);
            var spn = fineCursor.ReadBits(17);
            fields.Raw($"{fineKey}.is_angle_change_point", angleChange.ToString(CultureInfo.InvariantCulture), new SourceRange(entryStart, 1));
            fields.Raw($"{fineKey}.I_end_position_offset", endOffset, new SourceRange(entryStart, 1));
            fields.Raw($"{fineKey}.PTS_EP_fine", pts, new SourceRange(entryStart + 1, 1));
            fields.Raw($"{fineKey}.SPN_EP_fine", spn, new SourceRange(entryStart + 1, 2));
        }
    }

    // ---- ClipMark ---------------------------------------------------------------------------

    private static NodeParseResult ParseMarks(ParseContext context, FormatNode node)
    {
        var fields = context.CreateFieldList();
        var data = new BigEndianReader(context.Source, node.Range.Offset, node.Range.Length);

        if (!data.TryUInt32BE(out var length))
        {
            Truncated(fields, data, "length");
            return Result(node, fields, "ClipMark");
        }

        fields.Raw("length", length, data.LastRange);

        // ClipMark is optional; a zero-length section is normal and simply has no marks.
        if (length < 2)
        {
            fields.Derived("<PayloadLength>", length, new SourceRange(node.Range.Offset + 4, length));
            return Result(node, fields, "ClipMark");
        }

        if (!data.TryUInt16BE(out var count))
        {
            Truncated(fields, data, "number_of_marks");
            return Result(node, fields, "ClipMark");
        }

        fields.Raw("number_of_marks", count, data.LastRange);

        var fits = (int)Math.Min(int.MaxValue, Math.Max(0, data.Remaining / BluRayConstants.MarkLength));
        var shown = Math.Min(Math.Min(count, fits), context.Limits.MaxDataLines);
        if (count > fits)
        {
            fields.Warning(
                DiagnosticCodes.TruncatedPayload,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"{count} mark(s) are declared but only {fits} fit in the section."),
                data.CurrentRange);
        }

        for (var index = 0; index < shown; index++)
        {
            context.ThrowIfCancellationRequested();
            if (!BluRayReader.TryReadMark(context.Source, data.Position, out var mark))
            {
                Truncated(fields, data, $"mark[{index}]");
                return Result(node, fields, "ClipMark");
            }

            var key = string.Create(CultureInfo.InvariantCulture, $"mark[{index}]");
            var start = data.Position;
            fields.Raw($"{key}.reserved", mark.Reserved, new SourceRange(start, 1));
            fields.Raw($"{key}.mark_type", BluRayFormatting.FormatMarkType(mark.MarkType), new SourceRange(start + 1, 1));
            fields.Raw($"{key}.ref_to_PlayItem_id", mark.RefToPlayItemId, new SourceRange(start + 2, 2));
            fields.Raw($"{key}.mark_time_stamp", mark.MarkTimeStamp, new SourceRange(start + 4, 4));
            fields.Derived($"<{key}.mark_time_seconds>", BluRayFormatting.FormatTicks(mark.MarkTimeStamp));
            fields.Raw($"{key}.entry_ES_PID", mark.EntryEsPid, new SourceRange(start + 8, 2));
            fields.Raw($"{key}.duration", mark.Duration, new SourceRange(start + 10, 4));
            data.Skip(BluRayConstants.MarkLength);
        }

        Remaining(fields, data);
        return Result(node, fields, "ClipMark");
    }

    // ---- helpers ----------------------------------------------------------------------------

    private static void ReadLanguage(FieldList fields, BigEndianReader data, string key)
    {
        var language = new byte[3];
        if (!data.TryReadBytes(language))
        {
            return;
        }

        fields.Raw(key, BluRayFormatting.FormatLanguage(language), data.LastRange);
    }

    private static byte[] ReadAt(ParseContext context, SourceRange range)
    {
        var bytes = new byte[range.Length];
        return SourceRead.ReadAtMost(context.Source, range.Offset, bytes) == bytes.Length ? bytes : [];
    }

    private static string LimitMessage(string what, int declared, int shown) =>
        string.Create(
            CultureInfo.InvariantCulture,
            $"{declared} {what} are declared; only the first {shown} are read.");

    private static void Truncated(FieldList fields, BigEndianReader data, string key)
    {
        fields.Warning(
            DiagnosticCodes.TruncatedPayload,
            string.Create(CultureInfo.InvariantCulture, $"Field '{key}' is truncated."),
            data.CurrentRange);
        data.SkipRemaining();
    }

    private static void Remaining(FieldList fields, BigEndianReader data)
    {
        if (data.Remaining > 0)
        {
            fields.Derived("<UnparsedLength>", data.Remaining, data.CurrentRange);
            data.SkipRemaining();
        }
    }

    private static NodeParseResult Placeholder(FormatNode node)
    {
        var fields = new FieldList(int.MaxValue);
        fields.Derived("<Length>", node.Range.Length, node.Range);
        return Result(node, fields);
    }

    private static NodeParseResult Result(FormatNode node, FieldList fields, string? title = null) =>
        new(
            title ?? node.Name,
            node.Range,
            node.Range,
            fields.ToImmutable(),
            [.. fields.Diagnostics]);

    private readonly record struct EpMapHeader(
        ushort Pid,
        int StreamType,
        int CoarseCount,
        int FineCount,
        long EpMapStart);
}

/// <summary>MSB-first bit cursor over a bounded range of the source.</summary>
internal sealed class BigEndianBitCursor
{
    private readonly IRandomAccessSource _source;
    private readonly long _offset;
    private readonly long _end;
    private long _bit;

    public BigEndianBitCursor(IRandomAccessSource source, long offset, long length)
    {
        ArgumentNullException.ThrowIfNull(source);
        _source = source;
        _offset = offset;
        _end = offset + Math.Max(0, length);
    }

    /// <summary>Reads <paramref name="count"/> bits; missing bytes read as zero, which the caller reports.</summary>
    public int ReadBits(int count)
    {
        var value = 0;
        Span<byte> raw = stackalloc byte[1];
        for (var index = 0; index < count; index++)
        {
            var position = _offset + (_bit >> 3);
            if (position >= _end || SourceRead.ReadAtMost(_source, position, raw) < 1)
            {
                _bit += count - index;
                return value;
            }

            value = (value << 1) | ((raw[0] >> (7 - (int)(_bit & 7))) & 1);
            _bit++;
        }

        return value;
    }
}
