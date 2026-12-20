using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Globalization;
using UniversalParser.Core.Binary;
using UniversalParser.Core.Model;
using UniversalParser.Core.Parsing;

namespace UniversalParser.Core.Formats.Pe;

/// <summary>
/// Builds the physical structure of a resource section. The tree of a resource section is not a set
/// of nested byte ranges: a directory entry points forward at an arbitrary offset, so directories,
/// name strings and data entries are emitted flat in file order and every remaining byte stays an
/// explicit <c>&lt;unparsed data&gt;</c> gap. Resource contents are never decoded.
/// </summary>
internal static class PeResources
{
    public const string DirectoryPrefix = "pe:rsrc:dir:";
    public const string DataEntryPrefix = "pe:rsrc:data:";
    public const string StringPrefix = "pe:rsrc:str:";

    /// <summary>
    /// Returns the resource children of one section, or an empty array when the directory cannot be
    /// read. The caller keeps the section opaque in that case.
    /// </summary>
    public static ImmutableArray<FormatNode> Build(
        ParseContext context,
        PeLayout layout,
        PeSectionHeader section,
        SourceRange sectionRange)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(layout);
        ArgumentNullException.ThrowIfNull(section);

        if (!TryGetBase(layout, section, sectionRange, out var baseOffset))
        {
            return ImmutableArray<FormatNode>.Empty;
        }

        var blocks = new List<Block>();
        var directories = new HashSet<uint>();
        var strings = new HashSet<uint>();
        var dataEntries = new HashSet<uint>();
        var queue = new Queue<Pending>();
        queue.Enqueue(new Pending(0, 0, []));

        var entriesRead = 0;
        var limitHit = false;

        // Buffers live outside the loop: a stackalloc inside an unbounded loop would grow the frame
        // with every iteration.
        Span<byte> header = stackalloc byte[PeConstants.ResourceDirectoryLength];
        Span<byte> entry = stackalloc byte[PeConstants.ResourceDirectoryEntryLength];
        Span<byte> dataEntry = stackalloc byte[PeConstants.ResourceDataEntryLength];

        while (queue.Count > 0 && !limitHit)
        {
            context.ThrowIfCancellationRequested();
            var pending = queue.Dequeue();
            var relative = pending.Relative;
            if (!directories.Add(relative))
            {
                // A directory reachable twice is shared, not a second structure.
                continue;
            }

            var directoryOffset = baseOffset + relative;
            if (relative > sectionRange.Length)
            {
                continue;
            }

            if (directoryOffset > sectionRange.End - PeConstants.ResourceDirectoryLength)
            {
                continue;
            }

            if (SourceRead.ReadAtMost(context.Source, directoryOffset, header) < header.Length)
            {
                continue;
            }

            var namedCount = BinaryPrimitives.ReadUInt16LittleEndian(header[12..]);
            var idCount = BinaryPrimitives.ReadUInt16LittleEndian(header[14..]);

            // The declared entry count can exceed the bytes that are present; clamp to what fits so
            // the walk cannot leave the section. That is a truncated file, not a display cap.
            var declared = (long)namedCount + idCount;
            var room = (sectionRange.End - (directoryOffset + PeConstants.ResourceDirectoryLength))
                / PeConstants.ResourceDirectoryEntryLength;
            var count = (int)Math.Min(declared, Math.Max(0, room));
            var directoryEnd = directoryOffset
                + PeConstants.ResourceDirectoryLength
                + (count * PeConstants.ResourceDirectoryEntryLength);

            blocks.Add(new Block(
                directoryOffset,
                directoryEnd,
                new FormatNode(
                    "ResourceDirectory",
                    NodeKind.Leaf,
                    SourceRange.FromBounds(directoryOffset, directoryEnd),
                    formatId: PeParser.IdValue,
                    stableId: string.Create(CultureInfo.InvariantCulture, $"{DirectoryPrefix}{relative}"))));

            var entriesOffset = directoryOffset + PeConstants.ResourceDirectoryLength;
            for (var index = 0; index < count; index++)
            {
                if (entriesRead >= context.Limits.MaxDataLines)
                {
                    context.Diagnostics.Warning(
                        DiagnosticCodes.LimitRecords,
                        "The record limit was reached; remaining resource entries are omitted.",
                        new SourceRange(entriesOffset, sectionRange.End - entriesOffset));
                    limitHit = true;
                    break;
                }

                entriesRead++;
                var entryOffset = entriesOffset + (index * PeConstants.ResourceDirectoryEntryLength);
                if (entryOffset > sectionRange.End - PeConstants.ResourceDirectoryEntryLength)
                {
                    break;
                }

                if (SourceRead.ReadAtMost(context.Source, entryOffset, entry) < entry.Length)
                {
                    break;
                }

                var nameValue = BinaryPrimitives.ReadUInt32LittleEndian(entry);
                var dataValue = BinaryPrimitives.ReadUInt32LittleEndian(entry[4..]);
                var name = ResolveName(context, sectionRange, baseOffset, nameValue, blocks, strings);

                if ((dataValue & 0x8000_0000) != 0)
                {
                    queue.Enqueue(new Pending(dataValue & 0x7FFF_FFFF, pending.Level + 1, [.. pending.Path, name]));
                    continue;
                }

                if (!dataEntries.Add(dataValue))
                {
                    continue;
                }

                var dataOffset = baseOffset + dataValue;
                if (dataOffset > sectionRange.End - PeConstants.ResourceDataEntryLength)
                {
                    continue;
                }

                if (SourceRead.ReadAtMost(context.Source, dataOffset, dataEntry) < dataEntry.Length)
                {
                    continue;
                }

                blocks.Add(new Block(
                    dataOffset,
                    dataOffset + PeConstants.ResourceDataEntryLength,
                    new FormatNode(
                        FormatEntryName(pending.Path, name),
                        NodeKind.Leaf,
                        new SourceRange(dataOffset, PeConstants.ResourceDataEntryLength),
                        formatId: PeParser.IdValue,
                        stableId: string.Create(CultureInfo.InvariantCulture, $"{DataEntryPrefix}{dataValue}"))));
            }
        }

        return Compose(sectionRange, blocks);
    }

    /// <summary>
    /// Locates the resource directory inside its section. The directory RVA normally maps through the
    /// section table; when it does not (a file with an unusable section table), the section-relative
    /// zero position is used, which is where a resource-only section starts its tree in practice.
    /// </summary>
    public static bool TryGetBase(PeLayout layout, PeSectionHeader section, SourceRange sectionRange, out long baseOffset)
    {
        baseOffset = 0;
        if (!PeDocumentParser.IsResourceSection(layout, section))
        {
            return false;
        }

        var directory = layout.Directories.First(
            static entry => entry.Index == PeConstants.DirectoryResource);
        if (!layout.TryRvaToOffset(directory.VirtualAddress, out var mapped))
        {
            mapped = sectionRange.Offset;
        }

        if (mapped < sectionRange.Offset || mapped >= sectionRange.End)
        {
            return false;
        }

        baseOffset = mapped;
        return true;
    }

    private static string ResolveName(
        ParseContext context,
        SourceRange sectionRange,
        long baseOffset,
        uint nameValue,
        List<Block> blocks,
        HashSet<uint> seenStrings)
    {
        if ((nameValue & 0x8000_0000) == 0)
        {
            // A raw ordinal, kept as-is in the tree name. The data-entry node labels the third level
            // as an LCID, where the decoded tag belongs.
            return nameValue.ToString(CultureInfo.InvariantCulture);
        }

        var relative = nameValue & 0x7FFF_FFFF;
        var offset = baseOffset + relative;
        if (offset > sectionRange.End - 2)
        {
            return string.Create(CultureInfo.InvariantCulture, $"#{relative}");
        }

        var text = PeFormatting.ReadResourceString(
            context.Source,
            offset,
            sectionRange.End,
            context.Limits.MaxStringBytes,
            out _,
            out var byteLength);

        var end = Math.Min(sectionRange.End, offset + 2 + byteLength);
        if (seenStrings.Add(relative) && end > offset)
        {
            blocks.Add(new Block(
                offset,
                end,
                new FormatNode(
                    "ResourceString",
                    NodeKind.Leaf,
                    SourceRange.FromBounds(offset, end),
                    formatId: PeParser.IdValue,
                    stableId: string.Create(CultureInfo.InvariantCulture, $"{StringPrefix}{relative}"))));
        }

        return string.IsNullOrEmpty(text) ? string.Create(CultureInfo.InvariantCulture, $"#{relative}") : text;
    }

    /// <summary>Joins the resource path, mapping the first element to its RT_* name.</summary>
    private static string FormatEntryName(ImmutableArray<string> path, string name)
    {
        var parts = new List<string>(path.Length + 1);
        for (var index = 0; index < path.Length; index++)
        {
            var value = path[index];
            parts.Add(index == 0
                && uint.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var type)
                    ? PeConstants.ResourceTypeName(type)
                    : value);
        }

        parts.Add(name);
        return string.Join('/', parts);
    }

    /// <summary>Sorts blocks by offset, drops overlaps, and fills every remaining gap explicitly.</summary>
    private static ImmutableArray<FormatNode> Compose(SourceRange sectionRange, List<Block> blocks)
    {
        if (blocks.Count == 0)
        {
            return ImmutableArray<FormatNode>.Empty;
        }

        blocks.Sort(static (left, right) =>
        {
            var byStart = left.Start.CompareTo(right.Start);
            return byStart != 0 ? byStart : right.End.CompareTo(left.End);
        });

        var children = ImmutableArray.CreateBuilder<FormatNode>();
        var cursor = sectionRange.Offset;
        foreach (var block in blocks)
        {
            if (block.Start < cursor)
            {
                // Overlapping structures are not valid; the first claim wins so ranges stay disjoint.
                continue;
            }

            if (block.Start > cursor)
            {
                children.Add(Gap(cursor, block.Start));
            }

            children.Add(block.Node);
            cursor = block.End;
        }

        if (cursor < sectionRange.End)
        {
            children.Add(Gap(cursor, sectionRange.End));
        }

        return children.ToImmutable();
    }

    private static FormatNode Gap(long start, long end) =>
        new(
            "<unparsed data>",
            NodeKind.Unparsed,
            SourceRange.FromBounds(start, end),
            formatId: PeParser.IdValue);

    private readonly record struct Pending(uint Relative, int Level, ImmutableArray<string> Path);

    private readonly record struct Block(long Start, long End, FormatNode Node);
}
