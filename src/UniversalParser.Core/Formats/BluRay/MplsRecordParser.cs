using System.Globalization;
using UniversalParser.Core.Binary;
using UniversalParser.Core.Formats.Embedded;
using UniversalParser.Core.Model;
using UniversalParser.Core.Parsing;

namespace UniversalParser.Core.Formats.BluRay;

/// <summary>
/// Field-level readers for the variable-length MPLS records: PlayItem (with its multi-angle block and
/// STN table), SubPath (with SubPlayItems) and the mark table. Each reader starts at the record body
/// and stops at the record end, so a truncated or extended record never bleeds into its neighbour.
/// </summary>
internal static class MplsRecordParser
{
    // ---- PlayItem ---------------------------------------------------------------------------

    public static NodeParseResult ParsePlayItem(ParseContext context, FormatNode node)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(node);

        var fields = context.CreateFieldList();
        var body = node.PayloadRange ?? node.Range;
        var data = new BigEndianReader(context.Source, body.Offset, body.Length);
        var title = string.Create(CultureInfo.InvariantCulture, $"PlayItem '{node.Name}'");

        if (!TryClipIdentity(fields, data, string.Empty, "Clip_Information_file_name", "Clip_codec_identifier"))
        {
            return Result(node, fields, title);
        }

        if (!data.TryUInt16BE(out var flags))
        {
            Truncated(fields, data, "flags");
            return Result(node, fields, title);
        }

        // 11 reserved bits, is_multi_angle, then the 4-bit connection_condition.
        var isMultiAngle = (flags & 0x10) != 0;
        var connection = flags & 0x0F;
        fields.Raw(
            "flags",
            string.Create(CultureInfo.InvariantCulture, $"0x{flags:X4} (is_multi_angle={(isMultiAngle ? 1 : 0)}, connection_condition={connection})"),
            data.LastRange);
        if (connection is not (1 or 5 or 6))
        {
            fields.Warning(
                DiagnosticCodes.SchemaMismatch,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"connection_condition {connection} is not defined by the BDA (1, 5 or 6)."),
                data.LastRange);
        }

        if (!data.TryByte(out var stcId)
            || !data.TryUInt32BE(out var inTime)
            || !data.TryUInt32BE(out var outTime))
        {
            Truncated(fields, data, "ref_to_STC_id, IN_time or OUT_time");
            return Result(node, fields, title);
        }

        fields.Raw("ref_to_STC_id", stcId, new SourceRange(data.LastRange.Offset - 9, 1));
        fields.Raw("IN_time", inTime, new SourceRange(data.LastRange.Offset - 8, 4));
        fields.Derived("<IN_time_seconds>", BluRayFormatting.FormatTicks(inTime));
        fields.Raw("OUT_time", outTime, data.LastRange);
        fields.Derived("<OUT_time_seconds>", BluRayFormatting.FormatTicks(outTime));
        if (outTime < inTime)
        {
            fields.Warning(DiagnosticCodes.SchemaMismatch, "OUT_time is smaller than IN_time.", data.LastRange);
        }

        Span<byte> uo = stackalloc byte[8];
        if (!data.TryReadBytes(uo))
        {
            Truncated(fields, data, "UO_mask");
            return Result(node, fields, title);
        }

        fields.Raw("UO_mask", BluRayFormatting.FormatUserOperationMask(uo), data.LastRange);

        if (!data.TryByte(out var randomAccess)
            || !data.TryByte(out var stillMode))
        {
            Truncated(fields, data, "random_access_flag or still_mode");
            return Result(node, fields, title);
        }

        fields.Raw("random_access_flag", (randomAccess & 1).ToString(CultureInfo.InvariantCulture), new SourceRange(data.LastRange.Offset - 1, 1));
        fields.Raw("still_mode", BluRayFormatting.FormatStillMode(stillMode), data.LastRange);

        // still_time is only meaningful for still_mode 1; the two bytes exist either way.
        if (data.TryUInt16BE(out var stillTime))
        {
            if (stillMode == 1)
            {
                fields.Raw("still_time", stillTime, data.LastRange);
            }
            else
            {
                fields.Raw("reserved_still_time", "0x0000", data.LastRange);
            }
        }

        var angleCount = 1;
        if (isMultiAngle)
        {
            if (!data.TryByte(out var angles))
            {
                Truncated(fields, data, "number_of_angles");
                return Result(node, fields, title);
            }

            angleCount = Math.Max(angleCount, angles);
            fields.Raw("number_of_angles", angles, data.LastRange);
            if (angles == 0)
            {
                fields.Warning(DiagnosticCodes.InvalidLength, "is_multi_angle is set but number_of_angles is 0.", data.LastRange);
            }

            if (!data.TryByte(out var angleFlags))
            {
                Truncated(fields, data, "angle flags");
                return Result(node, fields, title);
            }

            fields.Raw(
                "angle_flags",
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"0x{angleFlags:X2} (is_different_audio={(angleFlags >> 1) & 1}, is_seamless_angle={angleFlags & 1})"),
                data.LastRange);
        }

        for (var angle = 1; angle < angleCount; angle++)
        {
            context.ThrowIfCancellationRequested();
            if (!TryClipIdentity(
                    fields,
                    data,
                    $"angle[{angle}].",
                    $"angle[{angle}].Clip_Information_file_name",
                    $"angle[{angle}].Clip_codec_identifier"))
            {
                return Result(node, fields, title);
            }

            if (!data.TryByte(out var angleStc))
            {
                Truncated(fields, data, $"angle[{angle}].ref_to_STC_id");
                return Result(node, fields, title);
            }

            fields.Raw($"angle[{angle}].ref_to_STC_id", angleStc, data.LastRange);
        }

        ParseStnTable(context, fields, data);

        Remaining(fields, data);
        return Result(node, fields, title);
    }

    // ---- STN table --------------------------------------------------------------------------

    /// <summary>
    /// STN_table: <c>u16</c> length, 2 reserved bytes, eight <c>u8</c> stream counts, 4 reserved
    /// bytes, then that many stream entries. Each entry is a one-byte-length PID record followed by a
    /// one-byte-length attribute record; secondary audio/video add reference lists.
    /// </summary>
    private static void ParseStnTable(ParseContext context, FieldList fields, BigEndianReader data)
    {
        var lengthOffset = data.Position;
        if (!data.TryUInt16BE(out var length))
        {
            Truncated(fields, data, "STN_table length");
            return;
        }

        fields.Raw("STN_table.length", length, data.LastRange);
        if (length > data.Remaining)
        {
            fields.Warning(
                DiagnosticCodes.TruncatedPayload,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"STN_table declares {length} byte(s) but only {data.Remaining} remain in the record."),
                new SourceRange(lengthOffset, 2));
            data.SkipRemaining();
            return;
        }

        // A bounded view over exactly the declared table keeps a bad count inside the table.
        var table = new BigEndianReader(context.Source, data.Position, length);
        data.Skip(length);

        if (!table.TryReadBytes(stackalloc byte[2]))
        {
            Truncated(fields, table, "STN_table reserved bytes");
            return;
        }

        var countOffset = table.Position;
        Span<byte> counts = stackalloc byte[8];
        if (!table.TryReadBytes(counts))
        {
            Truncated(fields, table, "STN_table stream counts");
            return;
        }

        var total = 0;
        for (var index = 0; index < counts.Length; index++)
        {
            fields.Raw($"STN_table.{StreamGroupKey(index)}", counts[index], new SourceRange(countOffset + index, 1));
            total += counts[index];
        }

        if (!table.TryReadBytes(stackalloc byte[4]))
        {
            Truncated(fields, table, "STN_table second reserved field");
            return;
        }

        var shown = Math.Min(total, context.Limits.MaxDataLines);
        if (total > shown)
        {
            fields.Warning(
                DiagnosticCodes.LimitRecords,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"STN_table declares {total} stream entries; only the first {shown} are read."),
                table.CurrentRange);
        }

        var entry = 0;
        for (var group = 0; group < counts.Length; group++)
        {
            for (var item = 0; item < counts[group] && entry < shown; item++, entry++)
            {
                context.ThrowIfCancellationRequested();
                var key = string.Create(CultureInfo.InvariantCulture, $"{StreamEntryKey(group)}[{item}]");
                if (!TryStreamEntry(context, fields, table, key))
                {
                    return;
                }

                // Secondary audio and video carry reference lists after their stream records.
                if (group == 4 && !TryReferenceList(fields, table, key + ".primary_audio_ref"))
                {
                    return;
                }

                if (group == 5)
                {
                    if (!TryReferenceList(fields, table, key + ".secondary_audio_ref"))
                    {
                        return;
                    }

                    if (!TryReferenceList(fields, table, key + ".pip_pg_ref"))
                    {
                        return;
                    }
                }
            }
        }

        if (table.Remaining > 0)
        {
            fields.Derived("<STN_table_UnparsedLength>", table.Remaining, table.CurrentRange);
            table.SkipRemaining();
        }
    }

    /// <summary>One stream entry: a sized PID record followed by a sized attribute record.</summary>
    private static bool TryStreamEntry(
        ParseContext context,
        FieldList fields,
        BigEndianReader table,
        string key)
    {
        if (!TrySizedBlock(context, table, 1, out var record, out var truncated) || truncated)
        {
            if (truncated)
            {
                fields.Warning(DiagnosticCodes.TruncatedPayload, $"Stream record of '{key}' is truncated.", table.CurrentRange);
            }

            return false;
        }

        if (!record.TryByte(out var streamType))
        {
            return false;
        }

        fields.Raw($"{key}.stream_type", BluRayFormatting.FormatStreamType(streamType), record.LastRange);
        switch (streamType)
        {
            case 1:
                if (record.TryUInt16BE(out var pid))
                {
                    fields.Raw($"{key}.PID", pid, record.LastRange);
                }

                break;
            case 2:
                if (record.TryByte(out var subPath) && record.TryByte(out var subClip) && record.TryUInt16BE(out var pid2))
                {
                    fields.Raw($"{key}.sub_path_id", subPath, new SourceRange(record.LastRange.Offset - 4, 1));
                    fields.Raw($"{key}.sub_clip_id", subClip, new SourceRange(record.LastRange.Offset - 3, 1));
                    fields.Raw($"{key}.PID", pid2, record.LastRange);
                }

                break;
            case 3:
            case 4:
                if (record.TryByte(out var subPath3) && record.TryUInt16BE(out var pid3))
                {
                    fields.Raw($"{key}.sub_path_id", subPath3, new SourceRange(record.LastRange.Offset - 3, 1));
                    fields.Raw($"{key}.PID", pid3, record.LastRange);
                }

                break;
        }

        if (!TrySizedBlock(context, table, 1, out var attribute, out var attributeTruncated) || attributeTruncated)
        {
            if (attributeTruncated)
            {
                fields.Warning(DiagnosticCodes.TruncatedPayload, $"Attribute record of '{key}' is truncated.", table.CurrentRange);
            }

            return false;
        }

        ParseStreamAttribute(fields, key, attribute);
        return true;
    }

    private static void ParseStreamAttribute(FieldList fields, string key, BigEndianReader attribute)
    {
        if (!attribute.TryByte(out var codingType))
        {
            return;
        }

        fields.Raw($"{key}.coding_type", BluRayFormatting.FormatCodingType(codingType), attribute.LastRange);

        // PG, IG carry only a language; TextST carries a character code plus a language.
        if (codingType is 0x90 or 0x91)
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

        // Video: video_format/frame_rate, then aspect/reserved/oc and 17 reserved bits.
        if (codingType is 0x01 or 0x02 or 0x1B or 0x20 or 0x24 or 0xEA)
        {
            if (attribute.TryByte(out var video))
            {
                fields.Raw($"{key}.video_format", BluRayFormatting.FormatVideoFormat(video >> 4), new SourceRange(attribute.LastRange.Offset, 1));
                fields.Raw($"{key}.frame_rate", BluRayFormatting.FormatFrameRate(video & 0x0F), new SourceRange(attribute.LastRange.Offset, 1));
            }

            return;
        }

        // Audio: audio_format/audio_rate plus a three-letter language.
        if (!attribute.TryByte(out var audio))
        {
            return;
        }

        fields.Raw($"{key}.audio_format", BluRayFormatting.FormatAudioFormat(audio >> 4), new SourceRange(attribute.LastRange.Offset, 1));
        fields.Raw($"{key}.audio_rate", BluRayFormatting.FormatAudioRate(audio & 0x0F), new SourceRange(attribute.LastRange.Offset, 1));

        ReadLanguage(fields, attribute, key + ".language");
    }

    /// <summary>Reads the three-byte language code and reports it, empty when the field is absent.</summary>
    private static void ReadLanguage(FieldList fields, BigEndianReader data, string key)
    {
        Span<byte> language = stackalloc byte[3];
        if (!data.TryReadBytes(language))
        {
            return;
        }

        fields.Raw(key, BluRayFormatting.FormatLanguage(language), data.LastRange);
    }

    /// <summary>Counted list of one-byte references; an odd count is followed by one alignment byte.</summary>
    private static bool TryReferenceList(FieldList fields, BigEndianReader table, string key)
    {
        if (!table.TryByte(out var count))
        {
            fields.Warning(DiagnosticCodes.TruncatedPayload, $"'{key}.count' is truncated.", table.CurrentRange);
            return false;
        }

        fields.Raw($"{key}.count", count, table.LastRange);
        for (var index = 0; index < count; index++)
        {
            if (!table.TryByte(out var value))
            {
                fields.Warning(DiagnosticCodes.TruncatedPayload, $"'{key}[{index}]' is truncated.", table.CurrentRange);
                return false;
            }

            fields.Raw($"{key}[{index}]", value, table.LastRange);
        }

        if ((count & 1) != 0)
        {
            if (table.TryByte(out var alignment))
            {
                fields.Raw($"{key}.alignment", alignment, table.LastRange);
            }
        }

        return true;
    }

    /// <summary>Entry prefix used for the stream records of one STN group.</summary>
    private static string StreamEntryKey(int index) => index switch
    {
        0 => "primary_video_streams",
        1 => "primary_audio_streams",
        2 => "PG_streams",
        3 => "IG_streams",
        4 => "secondary_audio_streams",
        5 => "secondary_video_streams",
        6 => "PIP_PG_streams",
        7 => "Dolby_Vision_streams",
        _ => "streams",
    };

    private static string StreamGroupKey(int index) => index switch
    {
        0 => "number_of_primary_video_streams",
        1 => "number_of_primary_audio_streams",
        2 => "number_of_PG_streams",
        3 => "number_of_IG_streams",
        4 => "number_of_secondary_audio_streams",
        5 => "number_of_secondary_video_streams",
        6 => "number_of_PIP_PG_streams",
        7 => "number_of_Dolby_Vision_streams",
        _ => "number_of_streams",
    };

    // ---- SubPath ----------------------------------------------------------------------------

    public static NodeParseResult ParseSubPath(ParseContext context, FormatNode node)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(node);

        var fields = context.CreateFieldList();
        var body = node.PayloadRange ?? node.Range;
        var data = new BigEndianReader(context.Source, body.Offset, body.Length);
        var title = string.Create(CultureInfo.InvariantCulture, $"SubPath '{node.Name}'");

        if (!data.TryByte(out var reserved)
            || !data.TryByte(out var type)
            || !data.TryUInt16BE(out var repeatFlags)
            || !data.TryByte(out var reserved2)
            || !data.TryByte(out var subItemCount))
        {
            Truncated(fields, data, "SubPath header");
            return Result(node, fields, title);
        }

        fields.Raw("reserved", reserved, new SourceRange(data.LastRange.Offset - 6, 1));
        fields.Raw("sub_path_type", BluRayFormatting.FormatSubPathType(type), new SourceRange(data.LastRange.Offset - 5, 1));
        fields.Raw("is_repeat_sub_path", (repeatFlags & 1).ToString(CultureInfo.InvariantCulture), new SourceRange(data.LastRange.Offset - 3, 2));
        fields.Raw("reserved2", reserved2, new SourceRange(data.LastRange.Offset - 1, 1));
        fields.Raw("number_of_SubPlayItems", subItemCount, data.LastRange);

        var limit = Math.Min(subItemCount, context.Limits.MaxDataLines);
        if (subItemCount > limit)
        {
            fields.Warning(
                DiagnosticCodes.LimitRecords,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"SubPath declares {subItemCount} SubPlayItem(s); only the first {limit} are read."),
                data.CurrentRange);
        }

        for (var index = 0; index < limit; index++)
        {
            context.ThrowIfCancellationRequested();
            if (!BluRayReader.TryReadSizedRecord(
                    context.Source,
                    data.Position,
                    data.Position + data.Remaining,
                    2,
                    out var itemBody,
                    out var itemLength,
                    out var next,
                    out var itemTruncated)
                || itemTruncated)
            {
                Truncated(fields, data, $"SubPlayItem[{index}]");
                return Result(node, fields, title);
            }

            ParseSubPlayItem(context, fields, string.Create(CultureInfo.InvariantCulture, $"SubPlayItem[{index}]"), itemBody, itemLength);
            data.Skip(next - data.Position);
        }

        Remaining(fields, data);
        return Result(node, fields, title);
    }

    private static void ParseSubPlayItem(
        ParseContext context,
        FieldList fields,
        string key,
        long body,
        long length)
    {
        _ = context;
        var data = new BigEndianReader(context.Source, body, length);
        if (!TryClipIdentity(
                fields,
                data,
                key + ".",
                key + ".Clip_Information_file_name",
                key + ".Clip_codec_identifier"))
        {
            return;
        }

        // is_multi_clip, then three reserved bytes, then ref_to_STC_id.
        if (!data.TryByte(out var multiClip)
            || !data.TryReadBytes(stackalloc byte[3])
            || !data.TryByte(out var stcId))
        {
            Truncated(fields, data, key + " header");
            return;
        }

        fields.Raw($"{key}.is_multi_clip", (multiClip & 1).ToString(CultureInfo.InvariantCulture), new SourceRange(data.LastRange.Offset - 5, 1));
        fields.Raw($"{key}.ref_to_STC_id", stcId, data.LastRange);

        if (!data.TryUInt32BE(out var inTime) || !data.TryUInt32BE(out var outTime))
        {
            Truncated(fields, data, key + ".IN_time/OUT_time");
            return;
        }

        fields.Raw($"{key}.IN_time", inTime, new SourceRange(data.LastRange.Offset - 4, 4));
        fields.Derived($"<{key}.IN_time_seconds>", BluRayFormatting.FormatTicks(inTime));
        fields.Raw($"{key}.OUT_time", outTime, data.LastRange);
        fields.Derived($"<{key}.OUT_time_seconds>", BluRayFormatting.FormatTicks(outTime));

        if (!data.TryUInt16BE(out var syncPlayItem) || !data.TryUInt32BE(out var syncPts))
        {
            Truncated(fields, data, key + " sync fields");
            return;
        }

        fields.Raw($"{key}.sync_PlayItem_id", syncPlayItem, new SourceRange(data.LastRange.Offset - 6, 2));
        fields.Raw($"{key}.sync_PTS_of_PlayItem", syncPts, data.LastRange);

        Remaining(fields, data);
    }

    // ---- Marks ------------------------------------------------------------------------------

    public static NodeParseResult ParseMarks(ParseContext context, FormatNode node)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(node);

        var fields = context.CreateFieldList();
        var data = new BigEndianReader(context.Source, node.Range.Offset, node.Range.Length);
        var title = node.Name == "ClipMark" ? "ClipMark" : "PlayListMark";

        if (!data.TryUInt32BE(out var length))
        {
            Truncated(fields, data, "length");
            return Result(node, fields, title);
        }

        fields.Raw("length", length, data.LastRange);

        // A zero-length mark section is legal and simply has no marks.
        if (length < 2)
        {
            fields.Derived("<PayloadLength>", length, new SourceRange(node.Range.Offset + 4, length));
            return Result(node, fields, title);
        }

        if (!data.TryUInt16BE(out var count))
        {
            Truncated(fields, data, "number_of_marks");
            return Result(node, fields, title);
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

        if (count > context.Limits.MaxDataLines)
        {
            fields.Warning(
                DiagnosticCodes.LimitRecords,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"{count} mark(s) are declared; only the first {context.Limits.MaxDataLines} are read."),
                data.CurrentRange);
        }

        for (var index = 0; index < shown; index++)
        {
            context.ThrowIfCancellationRequested();
            if (!BluRayReader.TryReadMark(context.Source, data.Position, out var mark))
            {
                Truncated(fields, data, $"mark[{index}]");
                return Result(node, fields, title);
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
            if (mark.Duration != 0)
            {
                fields.Derived($"<{key}.duration_seconds>", BluRayFormatting.FormatTicks(mark.Duration));
            }

            data.Skip(BluRayConstants.MarkLength);
        }

        Remaining(fields, data);
        return Result(node, fields, title);
    }

    // ---- shared helpers ---------------------------------------------------------------------

    /// <summary>Reads a sized sub-block and exposes its body; <paramref name="truncated"/> means the body ran past its parent.</summary>
    private static bool TrySizedBlock(
        ParseContext context,
        BigEndianReader table,
        int lengthBytes,
        out BigEndianReader body,
        out bool truncated)
    {
        body = null!;
        truncated = false;
        if (!BluRayReader.TryReadSizedRecord(
                context.Source,
                table.Position,
                table.Position + table.Remaining,
                lengthBytes,
                out var bodyOffset,
                out var bodyLength,
                out var next,
                out truncated))
        {
            return false;
        }

        body = new BigEndianReader(context.Source, bodyOffset, bodyLength);
        table.Skip(next - table.Position);
        return true;
    }

    /// <summary>Five-digit clip name plus four-character codec identifier, optionally prefixed.</summary>
    private static bool TryClipIdentity(
        FieldList fields,
        BigEndianReader data,
        string keyPrefix,
        string nameKey,
        string codecKey)
    {
        Span<byte> name = stackalloc byte[5];
        if (!data.TryReadBytes(name))
        {
            Truncated(fields, data, nameKey);
            return false;
        }

        fields.Raw(nameKey, BluRayFormatting.FormatIdentifier(name), data.LastRange);

        Span<byte> codec = stackalloc byte[4];
        if (!data.TryReadBytes(codec))
        {
            Truncated(fields, data, codecKey);
            return false;
        }

        fields.Raw(codecKey, BluRayFormatting.FormatIdentifier(codec), data.LastRange);
        _ = keyPrefix;
        return true;
    }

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

    private static NodeParseResult Result(FormatNode node, FieldList fields, string title) =>
        new(
            title,
            node.Range,
            node.Range,
            fields.ToImmutable(),
            [.. fields.Diagnostics]);
}
