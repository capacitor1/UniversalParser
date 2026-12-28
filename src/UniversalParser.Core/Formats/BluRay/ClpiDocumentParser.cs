using System.Collections.Immutable;
using System.Globalization;
using UniversalParser.Core.Binary;
using UniversalParser.Core.Model;
using UniversalParser.Core.Parsing;

namespace UniversalParser.Core.Formats.BluRay;

/// <summary>
/// Builds the Blu-ray clip-information (<c>CLPI</c>) tree. The header and the five sections keep their
/// full byte ranges; section contents (SequenceInfo, ProgramInfo, CPI, ClipMark) are produced on
/// demand, since a large clip's EP map has thousands of entries.
/// </summary>
internal sealed class ClpiDocumentParser
{
    private readonly ParseContext _context;
    private readonly IRandomAccessSource _source;
    private readonly DiagnosticBag _diagnostics;

    public ClpiDocumentParser(ParseContext context)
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
            _diagnostics.Warning(DiagnosticCodes.TruncatedHeader, "The clip-information file is empty.", fileRange);
            return CreateRoot(fileRange, ImmutableArray<FormatNode>.Empty);
        }

        var offsets = new long[BluRayConstants.ClipInfoOffsetCount];
        if (!BluRayReader.TryReadHeader(
                _source,
                BluRayConstants.ClipInfoIndicator,
                offsets,
                BluRayConstants.ClipInfoHeaderLength,
                out _))
        {
            _diagnostics.Warning(
                DiagnosticCodes.InvalidSignature,
                "The file does not start with an HDMV type indicator and section table.",
                new SourceRange(0, Math.Min(_source.Length, BluRayConstants.ClipInfoHeaderLength)));
            return CreateRoot(fileRange, ImmutableArray<FormatNode>.Empty);
        }

        children.Add(new FormatNode(
            "Header",
            NodeKind.Leaf,
            new SourceRange(0, BluRayConstants.ClipInfoHeaderLength),
            formatId: ClpiParser.IdValue,
            stableId: "clpi:header"));

        // ClipInfo begins at offset 40, immediately after the header, and runs to SequenceInfo.
        var clipInfoLimit = offsets[0] > BluRayConstants.ClipInfoHeaderLength
            ? Math.Min(_source.Length, offsets[0])
            : _source.Length;
        AppendSection(
            BluRayConstants.ClipInfoHeaderLength,
            clipInfoLimit,
            "ClipInfo",
            "clpi:clipinfo",
            children);

        AppendSection(offsets[0], _source.Length, "SequenceInfo", "clpi:sequence", children);
        AppendSection(offsets[1], _source.Length, "ProgramInfo", "clpi:program", children);
        AppendSection(offsets[2], _source.Length, "CPI", "clpi:cpi", children);
        AppendSection(offsets[3], _source.Length, "ClipMark", "clpi:marks", children);

        if (offsets[4] != 0)
        {
            var start = Math.Min(offsets[4], _source.Length);
            children.Add(new FormatNode(
                "ExtensionData",
                NodeKind.Unparsed,
                SourceRange.FromBounds(start, _source.Length),
                SourceRange.FromBounds(start, _source.Length),
                formatId: ClpiParser.IdValue,
                stableId: "clpi:extension"));
        }

        return CreateRoot(fileRange, OrderWithGaps(children));
    }

    private void AppendSection(
        long offset,
        long limit,
        string name,
        string stableId,
        ImmutableArray<FormatNode>.Builder children)
    {
        if (offset == 0)
        {
            return;
        }

        if (!BluRayConstants.IsUsableOffset(offset, BluRayConstants.ClipInfoHeaderLength, _source.Length)
            || !BluRayReader.TryReadSection(_source, offset, limit, out var section, out var truncated))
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

        // The node covers the whole section including its u32 length; the field reader re-reads that
        // length itself, exactly like the MPLS sections.
        children.Add(new FormatNode(
            name,
            NodeKind.Leaf,
            section.Range,
            section.Range,
            formatId: ClpiParser.IdValue,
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
                    formatId: ClpiParser.IdValue));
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
                formatId: ClpiParser.IdValue));
        }

        return result.ToImmutable();
    }

    private static FormatNode CreateRoot(SourceRange range, ImmutableArray<FormatNode> children) =>
        new(
            ClpiParser.DisplayNameValue,
            NodeKind.Container,
            range,
            range,
            children,
            ClpiParser.IdValue,
            "clpi-root");
}
