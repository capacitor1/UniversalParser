using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Globalization;
using UniversalParser.Core.Binary;
using UniversalParser.Core.Model;
using UniversalParser.Core.Parsing;

namespace UniversalParser.Core.Formats.BluRay;

/// <summary>
/// Builds the Blu-ray playlist (<c>MPLS</c>) tree. Only section headers, PlayItem/SubPath framing
/// and the mark table are read while building, so a playlist with thousands of items costs one
/// header read per record; field contents are produced on demand when a node is selected.
/// </summary>
/// <remarks>
/// Every record carries its own length (<c>u16</c> for PlayItem and SubPlayItem, <c>u32</c> for
/// SubPath and the sections), so the walk advances by declared lengths rather than inferring sizes
/// from field counts. Unknown trailing fields inside a record therefore stay inside it and show up
/// as <c>&lt;UnparsedLength&gt;</c> when that record is selected.
/// </remarks>
internal sealed class MplsDocumentParser
{
    private readonly ParseContext _context;
    private readonly IRandomAccessSource _source;
    private readonly DiagnosticBag _diagnostics;

    public MplsDocumentParser(ParseContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        _context = context;
        _source = context.Source;
        _diagnostics = context.Diagnostics;
    }

    public FormatNode Parse()
    {
        var fileRange = new SourceRange(0, _source.Length);
        var children = ImmutableArray.CreateBuilder<FormatNode>();

        if (_source.Length == 0)
        {
            _diagnostics.Warning(DiagnosticCodes.TruncatedHeader, "The playlist is empty.", fileRange);
            return CreateRoot(fileRange, ImmutableArray<FormatNode>.Empty);
        }

        var offsets = new long[BluRayConstants.PlayListOffsetCount];
        if (!BluRayReader.TryReadHeader(
                _source,
                BluRayConstants.PlayListIndicator,
                offsets,
                BluRayConstants.PlayListHeaderLength,
                out _))
        {
            _diagnostics.Warning(
                DiagnosticCodes.InvalidSignature,
                "The file does not start with an MPLS type indicator and section table.",
                new SourceRange(0, Math.Min(_source.Length, BluRayConstants.PlayListHeaderLength)));
            return CreateRoot(fileRange, ImmutableArray<FormatNode>.Empty);
        }

        children.Add(new FormatNode(
            "Header",
            NodeKind.Leaf,
            new SourceRange(0, BluRayConstants.PlayListHeaderLength),
            formatId: MplsParser.IdValue,
            stableId: "mpls:header"));

        // AppInfoPlayList fills the space between the fixed header and PlayList().
        var playListOffset = offsets[0];
        var appInfoEnd = playListOffset > BluRayConstants.PlayListHeaderLength
            ? Math.Min(_source.Length, playListOffset)
            : _source.Length;
        if (appInfoEnd > BluRayConstants.PlayListHeaderLength)
        {
            children.Add(new FormatNode(
                "AppInfoPlayList",
                NodeKind.Leaf,
                new SourceRange(BluRayConstants.PlayListHeaderLength, appInfoEnd - BluRayConstants.PlayListHeaderLength),
                formatId: MplsParser.IdValue,
                stableId: "mpls:appinfo"));
        }

        AppendPlayList(offsets[0], children);
        AppendSection(offsets[1], "PlayListMark", "mpls:marks", children);

        if (offsets[2] != 0)
        {
            var start = Math.Min(offsets[2], _source.Length);
            children.Add(new FormatNode(
                "ExtensionData",
                NodeKind.Unparsed,
                SourceRange.FromBounds(start, _source.Length),
                SourceRange.FromBounds(start, _source.Length),
                formatId: MplsParser.IdValue,
                stableId: "mpls:extension"));
        }

        return CreateRoot(fileRange, OrderWithGaps(children));
    }

    private void AppendPlayList(long offset, ImmutableArray<FormatNode>.Builder children)
    {
        if (offset == 0)
        {
            return;
        }

        if (!BluRayConstants.IsUsableOffset(offset, BluRayConstants.PlayListHeaderLength, _source.Length)
            || !BluRayReader.TryReadSection(_source, offset, _source.Length, out var section, out var truncated))
        {
            _diagnostics.Warning(
                DiagnosticCodes.InvalidLength,
                string.Create(CultureInfo.InvariantCulture, $"The PlayList start address {offset} is not readable."),
                new SourceRange(4, 4));
            return;
        }

        if (truncated)
        {
            _diagnostics.Warning(
                DiagnosticCodes.TruncatedPayload,
                "The PlayList section extends beyond the end of the file; its range is clamped.",
                section.Range);
        }

        var body = ImmutableArray.CreateBuilder<FormatNode>();
        var position = section.BodyOffset;

        // The four bytes of the section length belong to no record; show them so the container has
        // no invisible hole before its first child.
        if (section.BodyOffset > section.Offset)
        {
            body.Add(new FormatNode(
                "<padding>",
                NodeKind.Padding,
                new SourceRange(section.Offset, section.BodyOffset - section.Offset),
                formatId: MplsParser.IdValue));
        }

        // PlayList body: 2 reserved bytes, u16 play item count, u16 sub-path count.
        if (section.End - position < 6)
        {
            _diagnostics.Warning(
                DiagnosticCodes.TruncatedPayload,
                "The PlayList section is too short to hold its counts.",
                section.BodyRange);
            children.Add(new FormatNode(
                "PlayList",
                NodeKind.Unparsed,
                section.Range,
                section.Range,
                formatId: MplsParser.IdValue,
                stableId: string.Create(CultureInfo.InvariantCulture, $"mpls:playlist:{offset}")));
            return;
        }

        Span<byte> counts = stackalloc byte[6];
        SourceRead.ReadAtMost(_source, position, counts);
        var itemCount = BinaryPrimitives.ReadUInt16BigEndian(counts[2..]);
        var subPathCount = BinaryPrimitives.ReadUInt16BigEndian(counts[4..]);

        // The reserved bytes and both counts belong to no record; one explicit node keeps the
        // container free of invisible holes.
        body.Add(new FormatNode(
            "PlayListHeader",
            NodeKind.Leaf,
            new SourceRange(position, 6),
            formatId: MplsParser.IdValue,
            stableId: string.Create(CultureInfo.InvariantCulture, $"mpls:playlistheader:{position}")));
        position += 6;

        AppendSizedRecords("PlayItem", "mpls:playitem:", itemCount, 2, section, body, ref position);
        AppendSizedRecords("SubPath", "mpls:subpath:", subPathCount, 4, section, body, ref position);

        if (position < section.End)
        {
            body.Add(new FormatNode(
                "<unparsed data>",
                NodeKind.Unparsed,
                SourceRange.FromBounds(position, section.End),
                formatId: MplsParser.IdValue));
        }

        children.Add(new FormatNode(
            "PlayList",
            NodeKind.Container,
            section.Range,
            section.Range,
            body.ToImmutable(),
            MplsParser.IdValue,
            string.Create(CultureInfo.InvariantCulture, $"mpls:playlist:{offset}")));
    }

    /// <summary>
    /// Appends <paramref name="count"/> records whose body length prefix is
    /// <paramref name="lengthBytes"/> wide (2 for PlayItem and SubPlayItem, 4 for SubPath).
    /// </summary>
    private void AppendSizedRecords(
        string name,
        string stableIdPrefix,
        int count,
        int lengthBytes,
        BluRaySection section,
        ImmutableArray<FormatNode>.Builder body,
        ref long position)
    {
        var limit = Math.Min(count, _context.Limits.MaxDataLines);
        if (count > limit)
        {
            _diagnostics.Warning(
                DiagnosticCodes.LimitRecords,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"The playlist declares {count} {name} record(s); only the first {limit} are read."),
                section.BodyRange);
        }

        for (var index = 0; index < limit; index++)
        {
            _context.ThrowIfCancellationRequested();
            _context.ReportProgress("MPLS", position, _source.Length);

            if (!BluRayReader.TryReadSizedRecord(
                    _source,
                    position,
                    section.End,
                    lengthBytes,
                    out var bodyOffset,
                    out var bodyLength,
                    out var next,
                    out var recordTruncated))
            {
                _diagnostics.Warning(
                    DiagnosticCodes.TruncatedPayload,
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"{name} {index} is truncated; the remaining records are unparsed."),
                    SourceRange.FromBounds(position, section.End));
                body.Add(new FormatNode(
                    "<unparsed data>",
                    NodeKind.Unparsed,
                    SourceRange.FromBounds(position, section.End),
                    formatId: MplsParser.IdValue));
                position = section.End;
                return;
            }

            if (recordTruncated)
            {
                _diagnostics.Warning(
                    DiagnosticCodes.TruncatedPayload,
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"{name} {index} declares {bodyLength} byte(s) but the PlayList section ends first."),
                    SourceRange.FromBounds(position, section.End));
            }

            body.Add(new FormatNode(
                string.Create(CultureInfo.InvariantCulture, $"{name}[{index}]"),
                NodeKind.Leaf,
                SourceRange.FromBounds(position, next),
                new SourceRange(bodyOffset, bodyLength),
                formatId: MplsParser.IdValue,
                stableId: string.Create(CultureInfo.InvariantCulture, $"{stableIdPrefix}{position}")));
            position = next;
            if (recordTruncated)
            {
                return;
            }
        }
    }

    private void AppendSection(
        long offset,
        string name,
        string stableId,
        ImmutableArray<FormatNode>.Builder children)
    {
        if (offset == 0)
        {
            return;
        }

        if (!BluRayConstants.IsUsableOffset(offset, BluRayConstants.PlayListHeaderLength, _source.Length)
            || !BluRayReader.TryReadSection(_source, offset, _source.Length, out var section, out var truncated))
        {
            _diagnostics.Warning(
                DiagnosticCodes.InvalidLength,
                string.Create(CultureInfo.InvariantCulture, $"The {name} start address {offset} is not readable."),
                new SourceRange(0, 0));
            return;
        }

        if (truncated)
        {
            _diagnostics.Warning(
                DiagnosticCodes.TruncatedPayload,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"The {name} section extends beyond the end of the file; its range is clamped."),
                section.Range);
        }

        children.Add(new FormatNode(
            name,
            NodeKind.Leaf,
            section.Range,
            section.Range,
            formatId: MplsParser.IdValue,
            stableId: stableId));
    }

    /// <summary>
    /// Orders the parsed nodes by offset and fills every uncovered range with an explicit padding
    /// node so the root never hides a hole between two sections.
    /// </summary>
    private ImmutableArray<FormatNode> OrderWithGaps(ImmutableArray<FormatNode>.Builder children)
    {
        var ordered = children.ToImmutable().OrderBy(static node => node.Range.Offset).ToImmutableArray();
        var result = ImmutableArray.CreateBuilder<FormatNode>(ordered.Length + 2);
        var cursor = 0L;
        foreach (var node in ordered)
        {
            if (node.Range.Offset > cursor)
            {
                result.Add(new FormatNode(
                    "<padding>",
                    NodeKind.Padding,
                    SourceRange.FromBounds(cursor, node.Range.Offset),
                    formatId: MplsParser.IdValue));
            }

            result.Add(node);
            cursor = Math.Max(cursor, node.Range.End);
        }

        if (cursor < _source.Length)
        {
            result.Add(new FormatNode(
                "<padding>",
                NodeKind.Padding,
                SourceRange.FromBounds(cursor, _source.Length),
                formatId: MplsParser.IdValue));
        }

        return result.ToImmutable();
    }

    private static FormatNode CreateRoot(SourceRange range, ImmutableArray<FormatNode> children) =>
        new(
            MplsParser.DisplayNameValue,
            NodeKind.Container,
            range,
            range,
            children,
            MplsParser.IdValue,
            "mpls-root");
}
