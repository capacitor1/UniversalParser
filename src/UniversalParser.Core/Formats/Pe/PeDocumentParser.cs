using System.Collections.Immutable;
using System.Globalization;
using UniversalParser.Core.Binary;
using UniversalParser.Core.Model;
using UniversalParser.Core.Parsing;

namespace UniversalParser.Core.Formats.Pe;

/// <summary>
/// Builds the PE tree: the DOS header and stub, the PE signature, COFF and optional headers, the
/// data-directory table, the section table, and one node per section's file bytes. Section contents
/// are never decoded. The resource section keeps a navigable structure node because the format
/// defines a directory there, but every resource payload stays opaque. Every byte of the file is
/// covered by exactly one node.
/// </summary>
internal sealed class PeDocumentParser
{
    internal const string RootStableIdPrefix = "pe-root|";

    private readonly ParseContext _context;
    private readonly IRandomAccessSource _source;
    private readonly DiagnosticBag _diagnostics;
    private readonly PeLayout _layout;

    public PeDocumentParser(ParseContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        _context = context;
        _source = context.Source;
        _diagnostics = context.Diagnostics;
        _layout = PeLayoutReader.Read(_source);
    }

    public FormatNode Parse()
    {
        var fileRange = new SourceRange(0, _source.Length);
        if (!_layout.HasDosSignature)
        {
            // The probe only reports this parser for an MZ signature, so a missing one means the file
            // changed under us; report it rather than inventing a tree.
            _diagnostics.Error(
                DiagnosticCodes.InvalidSignature,
                "The file does not start with the DOS 'MZ' signature.",
                new SourceRange(0, Math.Min(_source.Length, 2)));
            return Root(fileRange, ImmutableArray.Create(Unparsed(0, _source.Length)), PeParser.DisplayNameValue);
        }

        if (!_layout.HasPeSignature)
        {
            return ParseDosExecutable(fileRange);
        }

        var children = ImmutableArray.CreateBuilder<FormatNode>();
        var cursor = 0L;

        Add(children, ref cursor, 0, Math.Min(_source.Length, PeConstants.DosHeaderLength), "DosHeader", NodeKind.Leaf, "pe:dos", null);

        // The DOS stub fills the bytes between the header and the PE signature. A Rich header can live
        // inside it, but its layout is undocumented, so the whole stub stays opaque.
        Add(children, ref cursor, cursor, _layout.SignatureOffset, "DosStub", NodeKind.Unparsed, "pe:stub", null);

        Add(children, ref cursor, _layout.SignatureOffset, _layout.SignatureOffset + 4, "Signature", NodeKind.Leaf, "pe:signature", null);
        Add(children, ref cursor, _layout.CoffOffset, _layout.CoffOffset + PeConstants.CoffHeaderLength, "CoffHeader", NodeKind.Leaf, "pe:coff", null);

        if (_layout.OptionalFixedLength != 0)
        {
            // The fixed part and the directory array are separate nodes so each directory entry owns
            // its own range; per the specification the array is part of the optional header. A file
            // cut inside the fixed part leaves the node shorter than the magic claims.
            var optionalEnd = Math.Min(_source.Length, _layout.DirectoryStart);
            Add(children, ref cursor, _layout.OptionalOffset, optionalEnd, "OptionalHeader", NodeKind.Leaf, "pe:optional", null);
        }
        else
        {
            var optionalEnd = Math.Min(_source.Length, _layout.OptionalOffset + _layout.SizeOfOptionalHeader);
            Add(children, ref cursor, _layout.OptionalOffset, optionalEnd, "OptionalHeader", NodeKind.Unparsed, "pe:optional", null);
        }

        foreach (var directory in _layout.Directories)
        {
            Add(
                children,
                ref cursor,
                directory.EntryOffset,
                directory.EntryOffset + PeConstants.DataDirectoryEntryLength,
                directory.Name,
                NodeKind.Leaf,
                string.Create(CultureInfo.InvariantCulture, $"pe:dir:{directory.Index}"),
                null);
        }

        for (var index = 0; index < _layout.Sections.Count; index++)
        {
            var section = _layout.Sections[index];
            Add(
                children,
                ref cursor,
                section.HeaderOffset,
                section.HeaderOffset + PeConstants.SectionHeaderLength,
                "SectionHeader",
                NodeKind.Leaf,
                string.Create(CultureInfo.InvariantCulture, $"pe:section-header:{index}"),
                null);
        }

        // Anything still unclaimed between the last header node and the section data stays visible:
        // a larger SizeOfOptionalHeader than NumberOfRvaAndSizes accounts for leaves unused bytes.
        var headerEnd = Math.Min(
            _source.Length,
            _layout.SectionTableStart + ((long)_layout.Sections.Count * PeConstants.SectionHeaderLength));
        Add(children, ref cursor, cursor, headerEnd, "<padding>", NodeKind.Padding, "pe:header-padding", null);

        AddSectionData(children, ref cursor);
        AddOverlay(children, ref cursor);

        return Root(fileRange, children.ToImmutable(), BuildTitle());
    }

    /// <summary>
    /// A file with <c>MZ</c> but no <c>PE\0\0</c> is a DOS executable (pure MZ or NE/LE). Only the
    /// DOS header is structural; everything after it is one opaque range.
    /// </summary>
    private FormatNode ParseDosExecutable(SourceRange fileRange)
    {
        var children = ImmutableArray.CreateBuilder<FormatNode>();
        children.Add(new FormatNode(
            "DosHeader",
            NodeKind.Leaf,
            new SourceRange(0, Math.Min(_source.Length, PeConstants.DosHeaderLength)),
            formatId: PeParser.IdValue,
            stableId: "pe:dos"));

        if (_source.Length > PeConstants.DosHeaderLength)
        {
            children.Add(Unparsed(PeConstants.DosHeaderLength, _source.Length));
        }

        _diagnostics.Note(
            DiagnosticCodes.UnparsedPayload,
            _layout.HasDosHeader
                ? string.Create(
                    CultureInfo.InvariantCulture,
                    $"e_lfanew ({_layout.ELfanew}) does not point at a 'PE\\0\\0' signature; this is a DOS executable, so only the DOS header is structured.")
                : "The DOS header is truncated; only the signature is available.",
            new SourceRange(0, Math.Min(_source.Length, PeConstants.DosHeaderLength)));

        var title = _layout.LegacySignature.Length == 0
            ? "MZ (DOS executable)"
            : string.Create(
                CultureInfo.InvariantCulture,
                $"MZ ({PeLegacyHeader.DisplayName(_layout.LegacySignature)} header)");

        return Root(fileRange, children.ToImmutable(), title);
    }

    /// <summary>
    /// Adds one node per section's file bytes in file order, with explicit padding between them.
    /// Sections are placed by <c>PointerToRawData</c>, not by table order, because the table order is
    /// only a hint for the loader.
    /// </summary>
    private void AddSectionData(ImmutableArray<FormatNode>.Builder children, ref long cursor)
    {
        var ordered = _layout.Sections
            .Where(static section => section.SizeOfRawData > 0)
            .OrderBy(static section => section.PointerToRawData)
            .ToImmutableArray();

        foreach (var section in ordered)
        {
            _context.ThrowIfCancellationRequested();
            _context.ReportProgress("PE", cursor, _source.Length);

            if (section.PointerToRawData >= _source.Length)
            {
                // The declared data lies past the end of the file: there is nothing to show.
                continue;
            }

            // A section claiming bytes inside the header area cannot be placed without overlapping the
            // header nodes, so its start is clipped to the first unclaimed byte.
            var start = Math.Max(cursor, (long)section.PointerToRawData);
            var declaredEnd = (long)section.PointerToRawData + section.SizeOfRawData;
            var end = Math.Min(declaredEnd, _source.Length);
            if (end <= start)
            {
                continue;
            }

            if (declaredEnd > _source.Length)
            {
                _diagnostics.Warning(
                    DiagnosticCodes.TruncatedPayload,
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"Section '{section.Name}' declares {section.SizeOfRawData:N0} byte(s) at 0x{section.PointerToRawData:X} but the file ends first."),
                    SourceRange.FromBounds(start, end));
            }

            var stableId = string.Create(CultureInfo.InvariantCulture, $"pe:section:{section.Index}");
            var range = SourceRange.FromBounds(start, end);
            var resourceChildren = IsResourceSection(section)
                ? PeResources.Build(_context, _layout, section, range)
                : ImmutableArray<FormatNode>.Empty;

            // The gap before a section is file-alignment padding, which is a real part of the layout
            // rather than unclaimed bytes, so it is named as padding instead of opaque data.
            if (start > cursor)
            {
                children.Add(new FormatNode(
                    "<padding>",
                    NodeKind.Padding,
                    SourceRange.FromBounds(cursor, start),
                    formatId: PeParser.IdValue,
                    stableId: string.Create(CultureInfo.InvariantCulture, $"pe:section-padding:{cursor}")));
                cursor = start;
            }

            Add(children, ref cursor, start, end, section.Name, resourceChildren, stableId);
        }
    }

    private void AddOverlay(ImmutableArray<FormatNode>.Builder children, ref long cursor)
    {
        if (cursor < _source.Length)
        {
            children.Add(Unparsed(cursor, _source.Length, "<overlay>"));
            cursor = _source.Length;
        }
    }

    private string BuildTitle()
    {
        if (_layout.Sections.Count == 0 && _layout.Directories.Count == 0 && _layout.OptionalFixedLength == 0)
        {
            return PeParser.DisplayNameValue;
        }

        var machine = PeConstants.FormatMachine(_layout.Machine);
        return string.Create(CultureInfo.InvariantCulture, $"PE ({machine})");
    }

    /// <summary>True when the section holds the bytes the resource data directory points at.</summary>
    internal static bool IsResourceSection(PeLayout layout, PeSectionHeader section)
    {
        var directory = layout.Directories.FirstOrDefault(
            static entry => entry.Index == PeConstants.DirectoryResource);
        if (directory.VirtualAddress == 0 || section.SizeOfRawData == 0)
        {
            return false;
        }

        var delta = (long)directory.VirtualAddress - section.VirtualAddress;
        return delta >= 0 && delta < section.VirtualExtent;
    }

    private bool IsResourceSection(PeSectionHeader section) => IsResourceSection(_layout, section);

    private void Add(
        ImmutableArray<FormatNode>.Builder children,
        ref long cursor,
        long start,
        long end,
        string name,
        NodeKind kind,
        string? stableId,
        ImmutableArray<FormatNode>? resourceChildren)
    {
        // A declared header can point past the end of a truncated file; the node then covers only the
        // bytes that exist, so the tree never claims a range the source cannot supply.
        end = Math.Min(end, _source.Length);
        if (end <= start)
        {
            return;
        }

        if (start > cursor)
        {
            children.Add(Gap(cursor, start));
        }
        else if (start < cursor)
        {
            // Overlapping claims are clipped; the earlier node already covers those bytes.
            start = cursor;
            if (end <= start)
            {
                return;
            }
        }

        var hasChildren = resourceChildren is { Length: > 0 };
        children.Add(new FormatNode(
            name,
            hasChildren ? NodeKind.Container : kind,
            SourceRange.FromBounds(start, end),
            hasChildren ? SourceRange.FromBounds(start, end) : null,
            hasChildren ? resourceChildren : null,
            PeParser.IdValue,
            stableId));
        cursor = end;
    }

    private void Add(
        ImmutableArray<FormatNode>.Builder children,
        ref long cursor,
        long start,
        long end,
        string name,
        ImmutableArray<FormatNode> resourceChildren,
        string? stableId) =>
        Add(children, ref cursor, start, end, name, NodeKind.Unparsed, stableId, resourceChildren);

    private static FormatNode Gap(long start, long end) => Unparsed(start, end);

    private static FormatNode Unparsed(long start, long end, string name = "<unparsed data>") =>
        new(
            name,
            NodeKind.Unparsed,
            SourceRange.FromBounds(start, end),
            formatId: PeParser.IdValue,
            stableId: string.Create(CultureInfo.InvariantCulture, $"pe:unparsed:{start}"));

    private static FormatNode Root(SourceRange range, ImmutableArray<FormatNode> children, string title) =>
        new(
            PeParser.DisplayNameValue,
            NodeKind.Container,
            range,
            range,
            children,
            PeParser.IdValue,
            FormatRootStableId(title));

    internal static string FormatRootStableId(string title) =>
        string.Create(
            CultureInfo.InvariantCulture,
            $"{RootStableIdPrefix}{Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(title))}");

    internal static string ParseRootTitle(string? stableId)
    {
        if (stableId is null || !stableId.StartsWith(RootStableIdPrefix, StringComparison.Ordinal))
        {
            return PeParser.DisplayNameValue;
        }

        try
        {
            return System.Text.Encoding.UTF8.GetString(
                Convert.FromBase64String(stableId[RootStableIdPrefix.Length..]));
        }
        catch (FormatException)
        {
            return PeParser.DisplayNameValue;
        }
    }
}
