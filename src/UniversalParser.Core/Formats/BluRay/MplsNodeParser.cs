using System.Buffers.Binary;
using System.Globalization;
using UniversalParser.Core.Binary;
using UniversalParser.Core.Formats.Embedded;
using UniversalParser.Core.Model;
using UniversalParser.Core.Parsing;

namespace UniversalParser.Core.Formats.BluRay;

/// <summary>
/// Re-reads one MPLS node on demand: the header, AppInfoPlayList, the PlayList header, one PlayItem,
/// one SubPath, or the PlayListMark table. Every read is bounded by the node's own range.
/// </summary>
internal static class MplsNodeParser
{
    public static NodeParseResult Parse(ParseContext context, FormatNode node)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(node);

        var id = node.StableId ?? string.Empty;
        if (id == "mpls-root")
        {
            return ParseRoot(node);
        }

        if (id == "mpls:header")
        {
            return ParseHeader(context, node);
        }

        if (id == "mpls:appinfo")
        {
            return ParseAppInfo(context, node);
        }

        if (id.StartsWith("mpls:playlistheader:", StringComparison.Ordinal))
        {
            return ParsePlayListHeader(context, node);
        }

        if (id.StartsWith("mpls:playitem:", StringComparison.Ordinal))
        {
            return MplsRecordParser.ParsePlayItem(context, node);
        }

        if (id.StartsWith("mpls:subpath:", StringComparison.Ordinal))
        {
            return MplsRecordParser.ParseSubPath(context, node);
        }

        if (id == "mpls:marks" || id.StartsWith("mpls:marks:", StringComparison.Ordinal))
        {
            return MplsRecordParser.ParseMarks(context, node);
        }

        return Placeholder(node);
    }

    private static NodeParseResult ParseRoot(FormatNode node)
    {
        var fields = new FieldList(int.MaxValue);
        fields.Derived("<FileSize>", node.Range.Length, node.Range);
        foreach (var child in node.Children)
        {
            if (child.StableId?.StartsWith("mpls:playlist:", StringComparison.Ordinal) == true)
            {
                fields.Derived(
                    "<PlayItemCount>",
                    child.Children.Count(static item => item.Name.StartsWith("PlayItem[", StringComparison.Ordinal)),
                    child.Range);
                fields.Derived(
                    "<SubPathCount>",
                    child.Children.Count(static item => item.Name.StartsWith("SubPath[", StringComparison.Ordinal)),
                    child.Range);
            }
        }

        return Result(node, fields, "PlayList");
    }

    private static NodeParseResult ParseHeader(ParseContext context, FormatNode node)
    {
        var fields = context.CreateFieldList();
        Span<byte> raw = stackalloc byte[BluRayConstants.PlayListHeaderLength];
        if (SourceRead.ReadAtMost(context.Source, 0, raw) < raw.Length)
        {
            fields.Warning(DiagnosticCodes.TruncatedHeader, "The MPLS header is truncated.", node.Range);
            return Result(node, fields, "Header 'MPLS'");
        }

        fields.Raw("type_indicator", BluRayFormatting.FormatIdentifier(raw[..4]), new SourceRange(0, 4));
        fields.Raw("version_number", BluRayFormatting.FormatVersion(raw[4..8]), new SourceRange(4, 4));
        fields.Raw("PlayList_start", BinaryPrimitives.ReadUInt32BigEndian(raw[8..]), new SourceRange(8, 4));
        fields.Raw("PlayListMark_start", BinaryPrimitives.ReadUInt32BigEndian(raw[12..]), new SourceRange(12, 4));
        fields.Raw("ExtensionData_start", BinaryPrimitives.ReadUInt32BigEndian(raw[16..]), new SourceRange(16, 4));
        fields.Raw("reserved", HexFormatting.Format(raw[20..40], 20), new SourceRange(20, 20));
        return Result(node, fields, "Header 'MPLS'");
    }

    private static NodeParseResult ParseAppInfo(ParseContext context, FormatNode node)
    {
        var fields = context.CreateFieldList();
        var data = new BigEndianReader(context.Source, node.Range.Offset, node.Range.Length);

        if (!data.TryUInt32BE(out var length))
        {
            fields.Warning(DiagnosticCodes.TruncatedPayload, "The AppInfoPlayList length is missing.", node.Range);
            return Result(node, fields, "AppInfoPlayList");
        }

        fields.Raw("length", length, data.LastRange);

        if (!data.TryByte(out var reserved) || !data.TryByte(out var playbackType))
        {
            fields.Warning(DiagnosticCodes.TruncatedPayload, "The AppInfoPlayList header is truncated.", node.Range);
            return Result(node, fields, "AppInfoPlayList");
        }

        fields.Raw("reserved", reserved, new SourceRange(data.LastRange.Offset - 2, 1));
        fields.Raw("playback_type", BluRayFormatting.FormatPlaybackType(playbackType), data.LastRange);

        // playback_count exists only for random (2) and shuffle (3) playback; otherwise the two bytes
        // are reserved and carry no meaning.
        if (playbackType is 2 or 3)
        {
            if (data.TryUInt16BE(out var playbackCount))
            {
                fields.Raw("playback_count", playbackCount, data.LastRange);
            }
        }
        else if (data.TryReadBytes(stackalloc byte[2]))
        {
            fields.Raw("reserved_playback_count", "0x0000", data.LastRange);
        }

        Span<byte> uo = stackalloc byte[8];
        if (data.TryReadBytes(uo))
        {
            fields.Raw("UO_mask", BluRayFormatting.FormatUserOperationMask(uo), data.LastRange);
        }

        if (data.TryByte(out var flags))
        {
            fields.Raw("flags", DescribeAppInfoFlags(flags), data.LastRange);
        }

        if (data.TryByte(out var reserved2))
        {
            fields.Raw("reserved2", reserved2, data.LastRange);
        }

        Remaining(fields, data);
        return Result(node, fields, "AppInfoPlayList");
    }

    private static string DescribeAppInfoFlags(byte flags)
    {
        var parts = new List<string>(5);
        if ((flags & 0x80) != 0)
        {
            parts.Add("random access not permitted");
        }

        if ((flags & 0x40) != 0)
        {
            parts.Add("audio mix allowed");
        }

        if ((flags & 0x20) != 0)
        {
            parts.Add("lossless bypass allowed");
        }

        if ((flags & 0x10) != 0)
        {
            parts.Add("MVC base view R");
        }

        if ((flags & 0x08) != 0)
        {
            parts.Add("SDR conversion notification");
        }

        var detail = parts.Count == 0 ? "none" : string.Join(" | ", parts);
        return string.Create(CultureInfo.InvariantCulture, $"0x{flags:X2} ({detail})");
    }

    private static NodeParseResult ParsePlayListHeader(ParseContext context, FormatNode node)
    {
        var fields = context.CreateFieldList();
        var data = new BigEndianReader(context.Source, node.Range.Offset, node.Range.Length);
        if (!data.TryUInt16BE(out var reserved)
            || !data.TryUInt16BE(out var items)
            || !data.TryUInt16BE(out var subPaths))
        {
            fields.Warning(DiagnosticCodes.TruncatedPayload, "The PlayList header is truncated.", node.Range);
            return Result(node, fields, "PlayList header");
        }

        fields.Raw("reserved", reserved, new SourceRange(node.Range.Offset, 2));
        fields.Raw("number_of_PlayItems", items, new SourceRange(node.Range.Offset + 2, 2));
        fields.Raw("number_of_SubPaths", subPaths, new SourceRange(node.Range.Offset + 4, 2));
        return Result(node, fields, "PlayList header");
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
}
