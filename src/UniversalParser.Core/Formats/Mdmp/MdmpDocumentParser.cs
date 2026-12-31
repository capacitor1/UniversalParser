using System.Collections.Immutable;
using System.Globalization;
using UniversalParser.Core.Binary;
using UniversalParser.Core.Model;
using UniversalParser.Core.Parsing;

namespace UniversalParser.Core.Formats.Mdmp;

/// <summary>
/// Builds the MiniDump tree from the header, stream directory and common stream list headers.
/// Referenced memory bytes and unknown stream payloads remain explicit unparsed ranges.
/// </summary>
internal sealed class MdmpDocumentParser
{
    private const uint ThreadListStream = 3;
    private const uint ModuleListStream = 4;
    private const uint MemoryListStream = 5;
    private const uint Memory64ListStream = 9;
    private const uint UnloadedModuleListStream = 14;
    private const uint MemoryInfoListStream = 16;
    private const uint ThreadNamesStream = 24;

    private readonly ParseContext _context;
    private readonly IRandomAccessSource _source;
    private readonly DiagnosticBag _diagnostics;

    public MdmpDocumentParser(ParseContext context)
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
        if (_source.Length < 4)
        {
            _diagnostics.Warning(
                DiagnosticCodes.TruncatedHeader,
                "The MiniDump header is shorter than its signature.",
                fileRange);
            if (_source.Length > 0)
            {
                children.Add(new FormatNode(
                    "Header",
                    NodeKind.Leaf,
                    fileRange,
                    formatId: MdmpParser.IdValue,
                    stableId: "mdmp:header"));
            }

            return CreateRoot(fileRange, children.ToImmutable());
        }

        Span<byte> signature = stackalloc byte[4];
        _ = MdmpRead.ReadAtMost(_source, 0, signature);
        if (!signature.SequenceEqual("MDMP"u8))
        {
            _diagnostics.Warning(
                DiagnosticCodes.InvalidSignature,
                "The file does not start with the 'MDMP' signature.",
                new SourceRange(0, 4));
        }

        if (_source.Length < MdmpRead.HeaderLength
            || !MdmpRead.TryReadHeader(_source, 0, _source.Length, out var header))
        {
            var available = (int)Math.Min(MdmpRead.HeaderLength, _source.Length);
            if (available > 0)
            {
                children.Add(new FormatNode(
                    "Header",
                    NodeKind.Leaf,
                    new SourceRange(0, available),
                    formatId: MdmpParser.IdValue,
                    stableId: "mdmp:header"));
            }

            _diagnostics.Warning(
                DiagnosticCodes.TruncatedHeader,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"The MiniDump header needs {MdmpRead.HeaderLength} bytes but only {_source.Length} are available."),
                fileRange);
            return CreateRoot(fileRange, children.ToImmutable());
        }

        children.Add(new FormatNode(
            "Header",
            NodeKind.Leaf,
            new SourceRange(0, MdmpRead.HeaderLength),
            formatId: MdmpParser.IdValue,
            stableId: "mdmp:header"));
        if ((header.Version & 0xFFFF) != MdmpFormatting.MinidumpVersion)
        {
            _diagnostics.Warning(
                DiagnosticCodes.UnsupportedVersion,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"MiniDump version 0x{header.Version:X8} is not the expected 0x{MdmpFormatting.MinidumpVersion:X4}."),
                new SourceRange(4, 4));
        }

        var directoryStart = (long)header.StreamDirectoryRva;
        var directoryLength = (long)header.NumberOfStreams * MdmpRead.DirectoryEntryLength;
        if (directoryStart < MdmpRead.HeaderLength
            || directoryStart > _source.Length
            || directoryLength > _source.Length - directoryStart)
        {
            _diagnostics.Warning(
                directoryStart < MdmpRead.HeaderLength || directoryStart > _source.Length
                    ? DiagnosticCodes.InvalidLength
                    : DiagnosticCodes.TruncatedPayload,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"MiniDump stream directory (RVA {directoryStart}, {directoryLength} byte(s)) lies outside the file."),
                new SourceRange(Math.Min(directoryStart, _source.Length), 0));
            if (_source.Length > MdmpRead.HeaderLength)
            {
                AddGap(children, MdmpRead.HeaderLength, _source.Length);
            }

            return CreateRoot(fileRange, children.ToImmutable());
        }

        if (directoryStart > MdmpRead.HeaderLength)
        {
            AddGap(children, MdmpRead.HeaderLength, directoryStart);
        }

        var directoryEnd = directoryStart + directoryLength;
        var entries = new List<DirectoryEntry>();
        var directoryChildren = BuildDirectory(directoryStart, directoryEnd, header.NumberOfStreams, entries);
        var directoryRange = new SourceRange(directoryStart, directoryLength);
        children.Add(new FormatNode(
            "StreamDirectory",
            NodeKind.Container,
            directoryRange,
            directoryRange,
            directoryChildren,
            MdmpParser.IdValue,
            "mdmp:directory"));

        var streamNodes = new List<RootRegion>();
        var streams = entries
            .Where(static entry => entry.DataSize > 0 && entry.Rva > 0)
            .OrderBy(static entry => entry.Rva)
            .ThenBy(static entry => entry.Index)
            .ToList();
        var streamCursor = directoryEnd;
        foreach (var entry in streams)
        {
            _context.ThrowIfCancellationRequested();
            var rva = (long)entry.Rva;
            if (rva < streamCursor)
            {
                _diagnostics.Warning(
                    DiagnosticCodes.InvalidLength,
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"Stream {entry.Index} (type 0x{entry.Type:X8}) RVA {rva} overlaps the header, directory or a preceding stream."),
                    new SourceRange(directoryStart + ((long)entry.Index * MdmpRead.DirectoryEntryLength), MdmpRead.DirectoryEntryLength));
                continue;
            }

            if (rva > _source.Length)
            {
                _diagnostics.Warning(
                    DiagnosticCodes.InvalidLength,
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"Stream {entry.Index} (type 0x{entry.Type:X8}) RVA {rva} lies outside the file."),
                    new SourceRange(directoryStart + ((long)entry.Index * MdmpRead.DirectoryEntryLength), MdmpRead.DirectoryEntryLength));
                continue;
            }

            long size = entry.DataSize;
            var available = _source.Length - rva;
            if (size > available)
            {
                _diagnostics.Warning(
                    DiagnosticCodes.TruncatedPayload,
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"Stream {entry.Index} (type 0x{entry.Type:X8}) declares {size} byte(s) but only {available} are available."),
                    new SourceRange(rva, available));
                size = available;
            }

            var range = new SourceRange(rva, size);
            streamNodes.Add(new RootRegion(rva, size, 0, BuildStreamNode(entry.Index, entry.Type, range)));
            streamCursor = rva + size;
        }

        var memoryRegions = new List<ReferencedRegion>();
        var references = new List<ReferencedRegion>();
        CollectReferences(entries, memoryRegions, references);
        foreach (var memory in memoryRegions)
        {
            streamNodes.Add(new RootRegion(
                memory.Offset,
                memory.Length,
                1,
                BuildReferencedNode(memory)));
        }

        foreach (var reference in references)
        {
            if (memoryRegions.Any(memory =>
                reference.Offset >= memory.Offset
                && reference.Offset + reference.Length <= memory.Offset + memory.Length))
            {
                continue;
            }

            streamNodes.Add(new RootRegion(
                reference.Offset,
                reference.Length,
                2,
                BuildReferencedNode(reference)));
        }

        streamNodes.Sort(static (left, right) =>
        {
            var byOffset = left.Offset.CompareTo(right.Offset);
            if (byOffset != 0)
            {
                return byOffset;
            }

            var byPriority = left.Priority.CompareTo(right.Priority);
            return byPriority != 0 ? byPriority : left.Node.Range.Length.CompareTo(right.Node.Range.Length);
        });

        var cursor = directoryEnd;
        foreach (var region in streamNodes)
        {
            _context.ThrowIfCancellationRequested();
            if (region.Offset < cursor)
            {
                _diagnostics.Warning(
                    DiagnosticCodes.InvalidLength,
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"Referenced data at RVA {region.Offset} overlaps a preceding region."),
                    new SourceRange(region.Offset, region.Length));
                continue;
            }

            if (region.Offset > cursor)
            {
                AddGap(children, cursor, region.Offset);
            }

            children.Add(region.Node);
            cursor = region.Offset + region.Length;
        }

        if (cursor < _source.Length)
        {
            AddGap(children, cursor, _source.Length);
        }

        return CreateRoot(fileRange, children.ToImmutable());
    }

    private void CollectReferences(
        List<DirectoryEntry> entries,
        List<ReferencedRegion> memoryRegions,
        List<ReferencedRegion> references)
    {
        foreach (var entry in entries)
        {
            if (entry.DataSize == 0 || entry.Rva == 0)
            {
                continue;
            }

            var start = (long)entry.Rva;
            if (start >= _source.Length)
            {
                continue;
            }

            var limit = start + Math.Min(entry.DataSize, _source.Length - start);
            switch (entry.Type)
            {
                case ThreadListStream:
                    CollectThreadReferences(start, limit, references);
                    break;
                case ModuleListStream:
                    CollectModuleReferences(start, limit, references);
                    break;
                case MemoryListStream:
                    CollectMemoryReferences(start, limit, memoryRegions);
                    break;
                case Memory64ListStream:
                    CollectMemory64References(start, limit, memoryRegions);
                    break;
                case 6:
                    if (limit - start >= 168)
                    {
                        _ = MdmpRead.TryReadUInt32(_source, start + 160, limit, out var contextSize);
                        _ = MdmpRead.TryReadUInt32(_source, start + 164, limit, out var contextRva);
                        AddRangeReference(references, "exception-context", 0, contextRva, contextSize, 0);
                    }

                    break;
                case 7:
                    if (limit - start >= 28 && MdmpRead.TryReadUInt32(_source, start + 24, limit, out var csdRva))
                    {
                        AddStringReference(references, "system-info-csd", 0, csdRva, 0);
                    }

                    break;
                case UnloadedModuleListStream:
                    CollectUnloadedModuleReferences(start, limit, references);
                    break;
                case ThreadNamesStream:
                    CollectThreadNameReferences(start, limit, references);
                    break;
            }
        }
    }

    private void CollectThreadReferences(long start, long limit, List<ReferencedRegion> references)
    {
        if (limit - start < 4 || !MdmpRead.TryReadUInt32(_source, start, limit, out var count))
        {
            return;
        }

        var rows = (int)Math.Min(count, (long)_context.Limits.MaxDataLines);
        var maxFit = (limit - start - 4) / 48;
        if (rows > maxFit)
        {
            rows = (int)maxFit;
        }

        for (var index = 0; index < rows; index++)
        {
            var entryOffset = start + 4 + ((long)index * 48);
            if (!MdmpRead.TryReadUInt32(_source, entryOffset, limit, out var threadId)
                || !MdmpRead.TryReadUInt32(_source, entryOffset + 32, limit, out var stackSize)
                || !MdmpRead.TryReadUInt32(_source, entryOffset + 36, limit, out var stackRva)
                || !MdmpRead.TryReadUInt32(_source, entryOffset + 40, limit, out var contextSize)
                || !MdmpRead.TryReadUInt32(_source, entryOffset + 44, limit, out var contextRva))
            {
                break;
            }

            AddRangeReference(references, "thread-stack", index, stackRva, stackSize, threadId);
            AddRangeReference(references, "thread-context", index, contextRva, contextSize, threadId);
        }
    }

    private void CollectModuleReferences(long start, long limit, List<ReferencedRegion> references)
    {
        if (limit - start < 4 || !MdmpRead.TryReadUInt32(_source, start, limit, out var count))
        {
            return;
        }

        var rows = (int)Math.Min(count, (long)_context.Limits.MaxDataLines);
        var maxFit = (limit - start - 4) / 108;
        if (rows > maxFit)
        {
            rows = (int)maxFit;
        }

        for (var index = 0; index < rows; index++)
        {
            var entryOffset = start + 4 + ((long)index * 108);
            if (!MdmpRead.TryReadUInt32(_source, entryOffset + 20, limit, out var nameRva)
                || !MdmpRead.TryReadUInt32(_source, entryOffset + 76, limit, out var cvSize)
                || !MdmpRead.TryReadUInt32(_source, entryOffset + 80, limit, out var cvRva)
                || !MdmpRead.TryReadUInt32(_source, entryOffset + 84, limit, out var miscSize)
                || !MdmpRead.TryReadUInt32(_source, entryOffset + 88, limit, out var miscRva))
            {
                break;
            }

            AddStringReference(references, "module-name", index, nameRva, 0);
            AddRangeReference(references, "module-cv", index, cvRva, cvSize, 0);
            AddRangeReference(references, "module-misc", index, miscRva, miscSize, 0);
        }
    }

    private void CollectMemoryReferences(long start, long limit, List<ReferencedRegion> memoryRegions)
    {
        if (limit - start < 4 || !MdmpRead.TryReadUInt32(_source, start, limit, out var count))
        {
            return;
        }

        var rows = (int)Math.Min(count, (long)_context.Limits.MaxDataLines);
        var maxFit = (limit - start - 4) / 16;
        if (rows > maxFit)
        {
            rows = (int)maxFit;
        }

        for (var index = 0; index < rows; index++)
        {
            var entryOffset = start + 4 + ((long)index * 16);
            if (!MdmpRead.TryReadUInt64(_source, entryOffset, limit, out var startAddress)
                || !MdmpRead.TryReadUInt32(_source, entryOffset + 8, limit, out var size)
                || !MdmpRead.TryReadUInt32(_source, entryOffset + 12, limit, out var rva))
            {
                break;
            }

            AddMemoryReference(memoryRegions, "memory-data", index, rva, size, startAddress);
        }
    }

    private void CollectMemory64References(long start, long limit, List<ReferencedRegion> memoryRegions)
    {
        if (limit - start < 16
            || !MdmpRead.TryReadUInt64(_source, start, limit, out var count)
            || !MdmpRead.TryReadUInt64(_source, start + 8, limit, out var dataRva))
        {
            return;
        }

        var rows = (int)Math.Min(count, (ulong)_context.Limits.MaxDataLines);
        var maxFit = (limit - start - 16) / 16;
        if (rows > maxFit)
        {
            rows = (int)maxFit;
        }

        for (var index = 0; index < rows; index++)
        {
            var entryOffset = start + 16 + ((long)index * 16);
            if (!MdmpRead.TryReadUInt64(_source, entryOffset, limit, out var startAddress)
                || !MdmpRead.TryReadUInt64(_source, entryOffset + 8, limit, out var size))
            {
                break;
            }

            if (dataRva < (ulong)_source.Length && size > 0)
            {
                var offset = (long)dataRva;
                var length = (long)Math.Min(size, (ulong)(_source.Length - offset));
                if (length > 0)
                {
                    memoryRegions.Add(new ReferencedRegion("memory64-data", index, offset, length, startAddress));
                }
            }

            dataRva = dataRva > ulong.MaxValue - size ? ulong.MaxValue : dataRva + size;
        }
    }

    private void CollectUnloadedModuleReferences(long start, long limit, List<ReferencedRegion> references)
    {
        if (limit - start < 12
            || !MdmpRead.TryReadUInt32(_source, start, limit, out var headerSizeValue)
            || !MdmpRead.TryReadUInt32(_source, start + 4, limit, out var entrySizeValue)
            || !MdmpRead.TryReadUInt32(_source, start + 8, limit, out var count))
        {
            return;
        }

        var headerSize = headerSizeValue >= 12 ? (long)headerSizeValue : 12;
        var entrySize = entrySizeValue >= 24 ? (long)entrySizeValue : 24;
        if (headerSize > limit - start || entrySize > limit - start - headerSize)
        {
            return;
        }

        var rows = (int)Math.Min(count, (long)_context.Limits.MaxDataLines);
        var maxFit = (limit - start - headerSize) / entrySize;
        if (rows > maxFit)
        {
            rows = (int)maxFit;
        }

        for (var index = 0; index < rows; index++)
        {
            var entryOffset = start + headerSize + ((long)index * entrySize);
            if (!MdmpRead.TryReadUInt32(_source, entryOffset + 20, limit, out var nameRva))
            {
                break;
            }

            AddStringReference(references, "unloaded-module-name", index, nameRva, 0);
        }
    }

    private void CollectThreadNameReferences(long start, long limit, List<ReferencedRegion> references)
    {
        if (limit - start < 4 || !MdmpRead.TryReadUInt32(_source, start, limit, out var count))
        {
            return;
        }

        var rows = (int)Math.Min(count, (long)_context.Limits.MaxDataLines);
        var maxFit = (limit - start - 4) / 12;
        if (rows > maxFit)
        {
            rows = (int)maxFit;
        }

        for (var index = 0; index < rows; index++)
        {
            var entryOffset = start + 4 + ((long)index * 12);
            if (!MdmpRead.TryReadUInt64(_source, entryOffset + 4, limit, out var nameRva))
            {
                break;
            }

            AddStringReference(references, "thread-name-string", index, nameRva, 0);
        }
    }

    private void AddStringReference(
        List<ReferencedRegion> references,
        string kind,
        int index,
        ulong rva,
        ulong extra)
    {
        if (rva == 0)
        {
            return;
        }

        var offset = rva > (ulong)long.MaxValue ? long.MaxValue : (long)rva;
        if (offset <= 0 || offset > _source.Length - 4)
        {
            return;
        }

        if (!MdmpRead.TryReadUInt32(_source, offset, _source.Length, out var byteLength))
        {
            return;
        }

        var length = 4L + byteLength + 2;
        if (length > _source.Length - offset)
        {
            length = _source.Length - offset;
        }

        if (length > 0)
        {
            references.Add(new ReferencedRegion(kind, index, offset, length, extra));
        }
    }

    private void AddRangeReference(
        List<ReferencedRegion> references,
        string kind,
        int index,
        uint rva,
        uint size,
        ulong extra)
    {
        if (rva == 0 || size == 0)
        {
            return;
        }

        var offset = (long)rva;
        if (offset >= _source.Length)
        {
            return;
        }

        var length = Math.Min(size, _source.Length - offset);
        if (length > 0)
        {
            references.Add(new ReferencedRegion(kind, index, offset, length, extra));
        }
    }

    private void AddMemoryReference(
        List<ReferencedRegion> memoryRegions,
        string kind,
        int index,
        uint rva,
        uint size,
        ulong startAddress)
    {
        if (rva == 0 || size == 0)
        {
            return;
        }

        var offset = (long)rva;
        if (offset >= _source.Length)
        {
            return;
        }

        var length = Math.Min(size, _source.Length - offset);
        if (length > 0)
        {
            memoryRegions.Add(new ReferencedRegion(kind, index, offset, length, startAddress));
        }
    }

    private static FormatNode BuildReferencedNode(ReferencedRegion region)
    {
        var name = MdmpFormatting.ReferenceNodeName(region.Kind, region.Index);
        var stableId = string.Create(
            CultureInfo.InvariantCulture,
            $"mdmp:ref:{region.Kind}:{region.Index}:{region.Extra}:{region.Offset}");
        return new FormatNode(
            name,
            NodeKind.Leaf,
            new SourceRange(region.Offset, region.Length),
            formatId: MdmpParser.IdValue,
            stableId: stableId);
    }

    private ImmutableArray<FormatNode> BuildDirectory(
        long directoryStart,
        long directoryEnd,
        uint declaredCount,
        List<DirectoryEntry> entries)
    {
        var children = ImmutableArray.CreateBuilder<FormatNode>();
        var rows = (int)Math.Min(declaredCount, (ulong)_context.Limits.MaxDataLines);
        if (declaredCount > rows)
        {
            _diagnostics.Warning(
                DiagnosticCodes.LimitRecords,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"MiniDump declares {declaredCount} stream(s); only the first {rows} are read."),
                new SourceRange(directoryStart, 0));
        }

        for (var index = 0; index < rows; index++)
        {
            _context.ThrowIfCancellationRequested();
            var entryOffset = directoryStart + ((long)index * MdmpRead.DirectoryEntryLength);
            if (!MdmpRead.TryReadDirectoryEntry(_source, entryOffset, directoryEnd, out var type, out var size, out var rva))
            {
                _diagnostics.Warning(
                    DiagnosticCodes.TruncatedPayload,
                    string.Create(CultureInfo.InvariantCulture, $"Stream directory entry {index} is truncated."),
                    new SourceRange(entryOffset, Math.Max(0, directoryEnd - entryOffset)));
                break;
            }

            entries.Add(new DirectoryEntry(index, type, size, rva));
            children.Add(new FormatNode(
                string.Create(CultureInfo.InvariantCulture, $"StreamDirectoryEntry[{index}]"),
                NodeKind.Leaf,
                new SourceRange(entryOffset, MdmpRead.DirectoryEntryLength),
                formatId: MdmpParser.IdValue,
                stableId: string.Create(CultureInfo.InvariantCulture, $"mdmp:dir:{index}:{entryOffset}")));
        }

        var consumedEnd = directoryStart + ((long)children.Count * MdmpRead.DirectoryEntryLength);
        if (consumedEnd < directoryEnd)
        {
            AddGap(children, consumedEnd, directoryEnd);
        }

        return children.ToImmutable();
    }

    private FormatNode BuildStreamNode(int entryIndex, uint type, SourceRange range)
    {
        var name = MdmpFormatting.StreamNodeName(type);
        var stableId = string.Create(CultureInfo.InvariantCulture, $"mdmp:stream:{entryIndex}:{type}:{range.Offset}");
        if (!IsContainerStream(type))
        {
            var kind = IsKnownLeafStream(type) ? NodeKind.Leaf : NodeKind.Unparsed;
            return new FormatNode(
                name,
                kind,
                range,
                range,
                formatId: MdmpParser.IdValue,
                stableId: stableId);
        }

        var (children, payloadRange) = BuildContainerStream(type, range);
        return new FormatNode(
            name,
            NodeKind.Container,
            range,
            payloadRange,
            children,
            MdmpParser.IdValue,
            stableId);
    }

    private (ImmutableArray<FormatNode> Children, SourceRange PayloadRange) BuildContainerStream(uint type, SourceRange range)
    {
        return type switch
        {
            ThreadListStream => BuildCountedList(range, 4, 48, "Thread", "mdmp:thread", "ThreadListStream"),
            ModuleListStream => BuildCountedList(range, 4, 108, "Module", "mdmp:module", "ModuleListStream"),
            MemoryListStream => BuildCountedList(range, 4, 16, "MemoryRange", "mdmp:memory", "MemoryListStream"),
            ThreadNamesStream => BuildCountedList(range, 4, 12, "ThreadName", "mdmp:thread-name", "ThreadNamesStream"),
            Memory64ListStream => BuildMemory64List(range),
            UnloadedModuleListStream => BuildUnloadedModuleList(range),
            MemoryInfoListStream => BuildMemoryInfoList(range),
            _ => BuildUnsupportedContainer(range),
        };
    }

    private static (ImmutableArray<FormatNode> Children, SourceRange PayloadRange) BuildUnsupportedContainer(SourceRange range)
    {
        var children = ImmutableArray.CreateBuilder<FormatNode>();
        children.Add(new FormatNode("<unparsed data>", NodeKind.Unparsed, range, range));
        return (children.ToImmutable(), range);
    }

    private (ImmutableArray<FormatNode> Children, SourceRange PayloadRange) BuildCountedList(
        SourceRange range,
        int headerSize,
        int entrySize,
        string entryName,
        string stablePrefix,
        string streamName)
    {
        var children = ImmutableArray.CreateBuilder<FormatNode>();
        if (range.Length < headerSize
            || !MdmpRead.TryReadUInt32(_source, range.Offset, range.End, out var declaredCount))
        {
            _diagnostics.Warning(
                DiagnosticCodes.TruncatedPayload,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"'{streamName}' needs a {headerSize}-byte header but only {range.Length} byte(s) are available."),
                range);
            children.Add(new FormatNode("<unparsed data>", NodeKind.Unparsed, range, range));
            return (children.ToImmutable(), range);
        }

        var maxFit = (range.Length - headerSize) / entrySize;
        var rows = (int)Math.Min(declaredCount, (ulong)_context.Limits.MaxDataLines);
        if (declaredCount > rows)
        {
            _diagnostics.Warning(
                DiagnosticCodes.LimitRecords,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"'{streamName}' declares {declaredCount} entries; only the first {rows} are read."),
                new SourceRange(range.Offset, headerSize));
        }

        if (rows > maxFit)
        {
            _diagnostics.Warning(
                DiagnosticCodes.TruncatedPayload,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"'{streamName}' declares {declaredCount} entries but only {maxFit} fit in the stream."),
                range);
            rows = (int)maxFit;
        }

        for (var index = 0; index < rows; index++)
        {
            _context.ThrowIfCancellationRequested();
            var entryOffset = range.Offset + headerSize + ((long)index * entrySize);
            children.Add(new FormatNode(
                string.Create(CultureInfo.InvariantCulture, $"{entryName}[{index}]"),
                NodeKind.Leaf,
                new SourceRange(entryOffset, entrySize),
                formatId: MdmpParser.IdValue,
                stableId: string.Create(CultureInfo.InvariantCulture, $"{stablePrefix}:{index}:{entryOffset}")));
        }

        var consumedEnd = range.Offset + headerSize + ((long)rows * entrySize);
        if (consumedEnd < range.End)
        {
            if (rows >= declaredCount)
            {
                _diagnostics.Warning(
                    DiagnosticCodes.SchemaMismatch,
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"'{streamName}' has {range.End - consumedEnd} trailing byte(s) after its declared entries."),
                    new SourceRange(consumedEnd, range.End - consumedEnd));
            }

            AddGap(children, consumedEnd, range.End);
        }

        var payloadRange = new SourceRange(range.Offset + headerSize, range.Length - headerSize);
        return (children.ToImmutable(), payloadRange);
    }

    private (ImmutableArray<FormatNode> Children, SourceRange PayloadRange) BuildMemory64List(SourceRange range)
    {
        var children = ImmutableArray.CreateBuilder<FormatNode>();
        const int headerSize = 16;
        const int entrySize = 16;
        if (range.Length < headerSize
            || !MdmpRead.TryReadUInt64(_source, range.Offset, range.End, out var declaredCount)
            || !MdmpRead.TryReadUInt64(_source, range.Offset + 8, range.End, out var baseRva))
        {
            _diagnostics.Warning(
                DiagnosticCodes.TruncatedPayload,
                "Memory64ListStream needs a 16-byte header.",
                range);
            children.Add(new FormatNode("<unparsed data>", NodeKind.Unparsed, range, range));
            return (children.ToImmutable(), range);
        }

        var maxFit = (range.Length - headerSize) / entrySize;
        var rows = (int)Math.Min(declaredCount, (ulong)_context.Limits.MaxDataLines);
        if (declaredCount > (ulong)rows)
        {
            _diagnostics.Warning(
                DiagnosticCodes.LimitRecords,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"Memory64ListStream declares {declaredCount} entries; only the first {rows} are read."),
                new SourceRange(range.Offset, headerSize));
        }

        if (rows > maxFit)
        {
            _diagnostics.Warning(
                DiagnosticCodes.TruncatedPayload,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"Memory64ListStream declares {declaredCount} entries but only {maxFit} fit in the stream."),
                range);
            rows = (int)maxFit;
        }

        var dataRva = baseRva;
        for (var index = 0; index < rows; index++)
        {
            _context.ThrowIfCancellationRequested();
            var entryOffset = range.Offset + headerSize + ((long)index * entrySize);
            _ = MdmpRead.TryReadUInt64(_source, entryOffset + 8, range.End, out var dataSize);
            children.Add(new FormatNode(
                string.Create(CultureInfo.InvariantCulture, $"MemoryRange64[{index}]"),
                NodeKind.Leaf,
                new SourceRange(entryOffset, entrySize),
                formatId: MdmpParser.IdValue,
                stableId: string.Create(CultureInfo.InvariantCulture, $"mdmp:memory64:{index}:{entryOffset}:{dataRva}")));
            dataRva = dataRva > ulong.MaxValue - dataSize ? ulong.MaxValue : dataRva + dataSize;
        }

        var consumedEnd = range.Offset + headerSize + ((long)rows * entrySize);
        if (consumedEnd < range.End)
        {
            if ((ulong)rows >= declaredCount)
            {
                _diagnostics.Warning(
                    DiagnosticCodes.SchemaMismatch,
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"Memory64ListStream has {range.End - consumedEnd} trailing byte(s) after its declared entries."),
                    new SourceRange(consumedEnd, range.End - consumedEnd));
            }

            AddGap(children, consumedEnd, range.End);
        }

        return (children.ToImmutable(), new SourceRange(range.Offset + headerSize, range.Length - headerSize));
    }

    private (ImmutableArray<FormatNode> Children, SourceRange PayloadRange) BuildUnloadedModuleList(SourceRange range)
    {
        var children = ImmutableArray.CreateBuilder<FormatNode>();
        if (range.Length < 12
            || !MdmpRead.TryReadUInt32(_source, range.Offset, range.End, out var sizeOfHeader)
            || !MdmpRead.TryReadUInt32(_source, range.Offset + 4, range.End, out var sizeOfEntry)
            || !MdmpRead.TryReadUInt32(_source, range.Offset + 8, range.End, out var declaredCount))
        {
            _diagnostics.Warning(DiagnosticCodes.TruncatedPayload, "UnloadedModuleListStream needs a 12-byte header.", range);
            children.Add(new FormatNode("<unparsed data>", NodeKind.Unparsed, range, range));
            return (children.ToImmutable(), range);
        }

        var headerSize = sizeOfHeader >= 12 ? (long)sizeOfHeader : 12;
        var entrySize = sizeOfEntry >= 24 ? (long)sizeOfEntry : 24;
        if (headerSize > range.Length || entrySize > range.Length - headerSize)
        {
            _diagnostics.Warning(
                DiagnosticCodes.TruncatedPayload,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"UnloadedModuleListStream header/entry sizes ({sizeOfHeader}/{sizeOfEntry}) do not fit the stream."),
                range);
            children.Add(new FormatNode("<unparsed data>", NodeKind.Unparsed, range, range));
            return (children.ToImmutable(), range);
        }

        var maxFit = (range.Length - headerSize) / entrySize;
        var rows = (int)Math.Min(declaredCount, (ulong)_context.Limits.MaxDataLines);
        if (declaredCount > rows)
        {
            _diagnostics.Warning(
                DiagnosticCodes.LimitRecords,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"UnloadedModuleListStream declares {declaredCount} entries; only the first {rows} are read."),
                new SourceRange(range.Offset, 12));
        }

        if (rows > maxFit)
        {
            _diagnostics.Warning(
                DiagnosticCodes.TruncatedPayload,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"UnloadedModuleListStream declares {declaredCount} entries but only {maxFit} fit in the stream."),
                range);
            rows = (int)maxFit;
        }

        for (var index = 0; index < rows; index++)
        {
            _context.ThrowIfCancellationRequested();
            var entryOffset = range.Offset + headerSize + ((long)index * entrySize);
            children.Add(new FormatNode(
                string.Create(CultureInfo.InvariantCulture, $"UnloadedModule[{index}]"),
                NodeKind.Leaf,
                new SourceRange(entryOffset, entrySize),
                formatId: MdmpParser.IdValue,
                stableId: string.Create(CultureInfo.InvariantCulture, $"mdmp:unloaded-module:{index}:{entryOffset}")));
        }

        var consumedEnd = range.Offset + headerSize + ((long)rows * entrySize);
        if (consumedEnd < range.End)
        {
            if (rows >= declaredCount)
            {
                _diagnostics.Warning(
                    DiagnosticCodes.SchemaMismatch,
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"UnloadedModuleListStream has {range.End - consumedEnd} trailing byte(s) after its declared entries."),
                    new SourceRange(consumedEnd, range.End - consumedEnd));
            }

            AddGap(children, consumedEnd, range.End);
        }

        return (children.ToImmutable(), new SourceRange(range.Offset + headerSize, range.Length - headerSize));
    }

    private (ImmutableArray<FormatNode> Children, SourceRange PayloadRange) BuildMemoryInfoList(SourceRange range)
    {
        var children = ImmutableArray.CreateBuilder<FormatNode>();
        if (range.Length < 16
            || !MdmpRead.TryReadUInt32(_source, range.Offset, range.End, out var sizeOfHeader)
            || !MdmpRead.TryReadUInt32(_source, range.Offset + 4, range.End, out var sizeOfEntry)
            || !MdmpRead.TryReadUInt64(_source, range.Offset + 8, range.End, out var declaredCount))
        {
            _diagnostics.Warning(DiagnosticCodes.TruncatedPayload, "MemoryInfoListStream needs a 16-byte header.", range);
            children.Add(new FormatNode("<unparsed data>", NodeKind.Unparsed, range, range));
            return (children.ToImmutable(), range);
        }

        var headerSize = sizeOfHeader >= 16 ? (long)sizeOfHeader : 16;
        var entrySize = sizeOfEntry >= 48 ? (long)sizeOfEntry : 48;
        if (headerSize > range.Length || entrySize > range.Length - headerSize)
        {
            _diagnostics.Warning(
                DiagnosticCodes.TruncatedPayload,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"MemoryInfoListStream header/entry sizes ({sizeOfHeader}/{sizeOfEntry}) do not fit the stream."),
                range);
            children.Add(new FormatNode("<unparsed data>", NodeKind.Unparsed, range, range));
            return (children.ToImmutable(), range);
        }

        var maxFit = (range.Length - headerSize) / entrySize;
        var rows = (int)Math.Min(declaredCount, (ulong)_context.Limits.MaxDataLines);
        if (declaredCount > (ulong)rows)
        {
            _diagnostics.Warning(
                DiagnosticCodes.LimitRecords,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"MemoryInfoListStream declares {declaredCount} entries; only the first {rows} are read."),
                new SourceRange(range.Offset, 16));
        }

        if (rows > maxFit)
        {
            _diagnostics.Warning(
                DiagnosticCodes.TruncatedPayload,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"MemoryInfoListStream declares {declaredCount} entries but only {maxFit} fit in the stream."),
                range);
            rows = (int)maxFit;
        }

        for (var index = 0; index < rows; index++)
        {
            _context.ThrowIfCancellationRequested();
            var entryOffset = range.Offset + headerSize + ((long)index * entrySize);
            children.Add(new FormatNode(
                string.Create(CultureInfo.InvariantCulture, $"MemoryInfo[{index}]"),
                NodeKind.Leaf,
                new SourceRange(entryOffset, entrySize),
                formatId: MdmpParser.IdValue,
                stableId: string.Create(CultureInfo.InvariantCulture, $"mdmp:memory-info:{index}:{entryOffset}")));
        }

        var consumedEnd = range.Offset + headerSize + ((long)rows * entrySize);
        if (consumedEnd < range.End)
        {
            if ((ulong)rows >= declaredCount)
            {
                _diagnostics.Warning(
                    DiagnosticCodes.SchemaMismatch,
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"MemoryInfoListStream has {range.End - consumedEnd} trailing byte(s) after its declared entries."),
                    new SourceRange(consumedEnd, range.End - consumedEnd));
            }

            AddGap(children, consumedEnd, range.End);
        }

        return (children.ToImmutable(), new SourceRange(range.Offset + headerSize, range.Length - headerSize));
    }

    private static bool IsContainerStream(uint type) =>
        type is ThreadListStream or ModuleListStream or MemoryListStream or Memory64ListStream
            or UnloadedModuleListStream or MemoryInfoListStream or ThreadNamesStream;

    private static bool IsKnownLeafStream(uint type) =>
        type is 6 or 7 or 10 or 11 or 15 or 21 or 22;

    private void AddGap(ImmutableArray<FormatNode>.Builder children, long start, long end)
    {
        if (start >= end)
        {
            return;
        }

        var range = SourceRange.FromBounds(start, end);
        var isPadding = IsAllZero(start, end);
        children.Add(new FormatNode(
            isPadding ? "<padding>" : "<unparsed data>",
            isPadding ? NodeKind.Padding : NodeKind.Unparsed,
            range,
            range));
    }

    private bool IsAllZero(long start, long end)
    {
        Span<byte> buffer = stackalloc byte[256];
        var position = start;
        while (position < end)
        {
            _context.ThrowIfCancellationRequested();
            var count = (int)Math.Min(buffer.Length, end - position);
            var read = MdmpRead.ReadAtMost(_source, position, buffer[..count]);
            if (read <= 0)
            {
                return false;
            }

            for (var index = 0; index < read; index++)
            {
                if (buffer[index] != 0)
                {
                    return false;
                }
            }

            position += read;
        }

        return true;
    }

    private static FormatNode CreateRoot(SourceRange range, ImmutableArray<FormatNode> children) =>
        new(
            "Windows MiniDump (MDMP)",
            NodeKind.Container,
            range,
            range,
            children,
            MdmpParser.IdValue,
            "mdmp-root");

    private readonly record struct DirectoryEntry(int Index, uint Type, uint DataSize, uint Rva);

    private readonly record struct RootRegion(long Offset, long Length, int Priority, FormatNode Node);

    private readonly record struct ReferencedRegion(string Kind, int Index, long Offset, long Length, ulong Extra);
}
