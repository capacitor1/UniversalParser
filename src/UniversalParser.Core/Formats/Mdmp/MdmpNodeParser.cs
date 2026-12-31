using System.Collections.Immutable;
using System.Globalization;
using UniversalParser.Core.Binary;
using UniversalParser.Core.Formatting;
using UniversalParser.Core.Model;
using UniversalParser.Core.Parsing;

namespace UniversalParser.Core.Formats.Mdmp;

/// <summary>
/// Re-reads MiniDump headers, directory entries, stream records and common stream fields on
/// demand. Referenced memory bytes and unknown stream payloads are never decoded.
/// </summary>
internal static class MdmpNodeParser
{
    public static NodeParseResult Parse(ParseContext context, FormatNode node)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(node);

        if (node.StableId == "mdmp-root")
        {
            return ParseRoot(node);
        }

        if (node.Name.StartsWith('<'))
        {
            return ParseSynthetic(node);
        }

        if (node.StableId == "mdmp:header")
        {
            return ParseHeader(context, node);
        }

        if (node.StableId == "mdmp:directory")
        {
            return ParseDirectory(node);
        }

        if (node.StableId?.StartsWith("mdmp:dir:", StringComparison.Ordinal) == true)
        {
            return ParseDirectoryEntry(context, node);
        }

        if (node.StableId?.StartsWith("mdmp:stream:", StringComparison.Ordinal) == true)
        {
            return ParseStream(context, node);
        }

        if (node.StableId?.StartsWith("mdmp:ref:", StringComparison.Ordinal) == true)
        {
            return ParseReferencedData(context, node);
        }

        if (node.StableId?.StartsWith("mdmp:thread:", StringComparison.Ordinal) == true)
        {
            return ParseThread(context, node);
        }

        if (node.StableId?.StartsWith("mdmp:module:", StringComparison.Ordinal) == true)
        {
            return ParseModule(context, node);
        }

        if (node.StableId?.StartsWith("mdmp:memory:", StringComparison.Ordinal) == true)
        {
            return ParseMemoryRange(context, node);
        }

        if (node.StableId?.StartsWith("mdmp:memory64:", StringComparison.Ordinal) == true)
        {
            return ParseMemoryRange64(context, node);
        }

        if (node.StableId?.StartsWith("mdmp:unloaded-module:", StringComparison.Ordinal) == true)
        {
            return ParseUnloadedModule(context, node);
        }

        if (node.StableId?.StartsWith("mdmp:thread-name:", StringComparison.Ordinal) == true)
        {
            return ParseThreadName(context, node);
        }

        if (node.StableId?.StartsWith("mdmp:memory-info:", StringComparison.Ordinal) == true)
        {
            return ParseMemoryInfo(context, node);
        }

        return ParseSynthetic(node);
    }

    private static NodeParseResult ParseRoot(FormatNode node)
    {
        var fields = new FieldList(int.MaxValue);
        fields.Derived("<FileSize>", node.Range.Length, node.Range);
        var directory = node.Children.FirstOrDefault(static child => child.StableId == "mdmp:directory");
        fields.Derived(
            "<StreamCount>",
            directory is null
                ? 0
                : directory.Children.Count(static child => child.StableId?.StartsWith("mdmp:dir:", StringComparison.Ordinal) == true),
            node.Range);
        fields.Derived(
            "<ReferencedDataCount>",
            node.Children.Count(static child => child.StableId?.StartsWith("mdmp:ref:", StringComparison.Ordinal) == true),
            node.Range);
        fields.Note("Synthetic document root; select a stream directory entry, a stream or referenced data to inspect its fields.", node.Range);
        return Result(node, "Windows MiniDump (MDMP)", fields);
    }

    private static NodeParseResult ParseHeader(ParseContext context, FormatNode node)
    {
        var fields = context.CreateFieldList();
        if (node.Range.Length < MdmpRead.HeaderLength
            || !MdmpRead.TryReadHeader(context.Source, node.Range.Offset, node.Range.End, out var header))
        {
            fields.Warning(
                DiagnosticCodes.TruncatedHeader,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"The MiniDump header needs {MdmpRead.HeaderLength} bytes but only {node.Range.Length} are available."),
                node.Range);
            return Result(node, "Header 'MDMP'", fields);
        }

        var start = node.Range.Offset;
        fields.Raw("Version", string.Create(CultureInfo.InvariantCulture, $"0x{header.Version:X8}"), new SourceRange(start + 4, 4));
        fields.Raw("NumberOfStreams", header.NumberOfStreams, new SourceRange(start + 8, 4));
        fields.Raw("StreamDirectoryRva", header.StreamDirectoryRva, new SourceRange(start + 12, 4));
        fields.Raw("CheckSum", header.CheckSum, new SourceRange(start + 16, 4));
        fields.Raw("TimeDateStamp", header.TimeDateStamp, new SourceRange(start + 20, 4));
        fields.Derived(
            "<TimeDateStampUtc>",
            MdmpFormatting.FormatUnixTime(header.TimeDateStamp),
            new SourceRange(start + 20, 4));
        fields.Raw("Flags", string.Create(CultureInfo.InvariantCulture, $"0x{header.Flags:X16}"), new SourceRange(start + 24, 8));
        if ((header.Version & 0xFFFF) != MdmpFormatting.MinidumpVersion)
        {
            fields.Warning(
                DiagnosticCodes.UnsupportedVersion,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"MiniDump version 0x{header.Version:X8} is not the expected 0x{MdmpFormatting.MinidumpVersion:X4}."),
                new SourceRange(start + 4, 4));
        }

        return Result(node, "Header 'MDMP'", fields);
    }

    private static NodeParseResult ParseDirectory(FormatNode node)
    {
        var fields = new FieldList(int.MaxValue);
        fields.Derived("<DirectoryLength>", node.Range.Length, node.Range);
        fields.Derived(
            "<EntryCount>",
            node.Children.Count(static child => child.StableId?.StartsWith("mdmp:dir:", StringComparison.Ordinal) == true),
            node.Range);
        fields.Note("Select a stream directory entry to inspect its type, size and RVA.", node.Range);
        return Result(node, "StreamDirectory", fields);
    }

    private static NodeParseResult ParseDirectoryEntry(ParseContext context, FormatNode node)
    {
        var fields = context.CreateFieldList();
        var start = node.Range.Offset;
        if (!MdmpRead.TryReadDirectoryEntry(context.Source, start, node.Range.End, out var type, out var size, out var rva))
        {
            fields.Warning(DiagnosticCodes.TruncatedPayload, "The stream directory entry is truncated.", node.Range);
            return Result(node, "StreamDirectoryEntry", fields);
        }

        fields.Raw("streamType", MdmpFormatting.FormatStreamType(type), new SourceRange(start, 4));
        fields.Raw("dataSize", size, new SourceRange(start + 4, 4));
        fields.Raw("rva", rva, new SourceRange(start + 8, 4));
        return Result(node, "StreamDirectoryEntry", fields);
    }

    private static NodeParseResult ParseStream(ParseContext context, FormatNode node)
    {
        var parts = node.StableId?.Split(':');
        if (parts is not { Length: 5 }
            || !uint.TryParse(parts[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out var type))
        {
            return ParseSynthetic(node);
        }

        var title = MdmpFormatting.StreamTitle(type);
        return type switch
        {
            3 => ParseCountStream(context, node, title, "NumberOfThreads"),
            4 => ParseCountStream(context, node, title, "NumberOfModules"),
            5 => ParseCountStream(context, node, title, "NumberOfMemoryRanges"),
            24 => ParseCountStream(context, node, title, "NumberOfThreadNames"),
            9 => ParseMemory64Stream(context, node, title),
            14 => ParseUnloadedModuleStream(context, node, title),
            16 => ParseMemoryInfoStream(context, node, title),
            6 => ParseExceptionStream(context, node, title),
            7 => ParseSystemInfoStream(context, node, title),
            10 => ParseCommentStreamA(context, node, title),
            11 => ParseCommentStreamW(context, node, title),
            15 => ParseMiscInfoStream(context, node, title),
            21 => ParseSystemMemoryInfoStream(context, node, title),
            22 => ParseProcessVmCountersStream(context, node, title),
            _ => ParseGenericStream(context, node, type, title),
        };
    }

    private static NodeParseResult ParseReferencedData(ParseContext context, FormatNode node)
    {
        var fields = context.CreateFieldList();
        var parts = node.StableId?.Split(':');
        if (parts is not { Length: 6 } || parts[1] != "ref")
        {
            fields.Warning(DiagnosticCodes.SchemaMismatch, "The referenced data node identity is invalid.", node.Range);
            return Result(node, "ReferencedData", fields);
        }

        var kind = parts[2];
        fields.Derived("<PayloadLength>", node.Range.Length, node.Range);
        if (ulong.TryParse(parts[4], NumberStyles.Integer, CultureInfo.InvariantCulture, out var extra))
        {
            if (kind is "memory-data" or "memory64-data")
            {
                fields.Derived("<StartOfMemoryRange>", extra, node.Range);
            }
            else if (kind is "thread-stack" or "thread-context")
            {
                fields.Derived("<ThreadId>", extra, node.Range);
            }
        }

        return Result(node, MdmpFormatting.ReferenceTitle(kind), fields);
    }

    private static NodeParseResult ParseGenericStream(
        ParseContext context,
        FormatNode node,
        uint type,
        string title)
    {
        var fields = context.CreateFieldList();
        if (MdmpFormatting.StreamTypeName(type) is not null)
        {
            fields.Derived("<UnparsedLength>", node.Range.Length, node.Range);
        }
        else
        {
            fields.Derived("<PayloadLength>", node.Range.Length, node.Range);
            fields.Note("Unknown stream; the entire block is unparsed.", node.Range);
        }

        return Result(node, title, fields);
    }

    private static NodeParseResult ParseCountStream(ParseContext context, FormatNode node, string title, string countName)
    {
        var fields = context.CreateFieldList();
        _ = RawUInt32(context, fields, countName, node.Range.Offset, node.Range.End);
        return Result(node, title, fields);
    }

    private static NodeParseResult ParseMemory64Stream(ParseContext context, FormatNode node, string title)
    {
        var fields = context.CreateFieldList();
        _ = RawUInt64(context, fields, "NumberOfMemoryRanges", node.Range.Offset, node.Range.End);
        _ = RawUInt64(context, fields, "BaseRva", node.Range.Offset + 8, node.Range.End);
        return Result(node, title, fields);
    }

    private static NodeParseResult ParseUnloadedModuleStream(ParseContext context, FormatNode node, string title)
    {
        var fields = context.CreateFieldList();
        _ = RawUInt32(context, fields, "SizeOfHeader", node.Range.Offset, node.Range.End);
        _ = RawUInt32(context, fields, "SizeOfEntry", node.Range.Offset + 4, node.Range.End);
        _ = RawUInt32(context, fields, "NumberOfEntries", node.Range.Offset + 8, node.Range.End);
        return Result(node, title, fields);
    }

    private static NodeParseResult ParseMemoryInfoStream(ParseContext context, FormatNode node, string title)
    {
        var fields = context.CreateFieldList();
        _ = RawUInt32(context, fields, "SizeOfHeader", node.Range.Offset, node.Range.End);
        _ = RawUInt32(context, fields, "SizeOfEntry", node.Range.Offset + 4, node.Range.End);
        _ = RawUInt64(context, fields, "NumberOfEntries", node.Range.Offset + 8, node.Range.End);
        return Result(node, title, fields);
    }

    private static NodeParseResult ParseExceptionStream(ParseContext context, FormatNode node, string title)
    {
        var fields = context.CreateFieldList();
        var start = node.Range.Offset;
        var limit = node.Range.End;
        _ = RawUInt32(context, fields, "ThreadId", start, limit);
        _ = RawUInt32(context, fields, "__alignment", start + 4, limit);
        _ = RawHexUInt32(context, fields, "ExceptionCode", start + 8, limit);
        _ = RawUInt32(context, fields, "ExceptionFlags", start + 12, limit);
        _ = RawUInt64(context, fields, "ExceptionRecord", start + 16, limit);
        _ = RawUInt64(context, fields, "ExceptionAddress", start + 24, limit);
        _ = RawUInt32(context, fields, "NumberParameters", start + 32, limit);
        _ = RawUInt32(context, fields, "__unusedAlignment", start + 36, limit);
        for (var index = 0; index < 15; index++)
        {
            _ = RawUInt64(
                context,
                fields,
                string.Create(CultureInfo.InvariantCulture, $"ExceptionInformation[{index}]"),
                start + 40 + (index * 8),
                limit);
        }

        _ = RawUInt32(context, fields, "ThreadContext.DataSize", start + 160, limit);
        _ = RawUInt32(context, fields, "ThreadContext.Rva", start + 164, limit);
        return Result(node, title, fields);
    }

    private static NodeParseResult ParseSystemInfoStream(ParseContext context, FormatNode node, string title)
    {
        var fields = context.CreateFieldList();
        var start = node.Range.Offset;
        var limit = node.Range.End;
        if (RawUInt16(context, fields, "ProcessorArchitecture", start, limit, out var architecture))
        {
            fields.Derived(
                "<ProcessorArchitectureName>",
                MdmpFormatting.FormatProcessorArchitecture(architecture),
                new SourceRange(start, 2));
        }

        _ = RawUInt16(context, fields, "ProcessorLevel", start + 2, limit, out _);
        _ = RawUInt16(context, fields, "ProcessorRevision", start + 4, limit, out _);
        _ = RawByte(context, fields, "NumberOfProcessors", start + 6, limit);
        if (RawByte(context, fields, "ProductType", start + 7, limit, out var productType))
        {
            fields.Derived(
                "<ProductTypeName>",
                MdmpFormatting.FormatProductType(productType),
                new SourceRange(start + 7, 1));
        }

        _ = RawUInt32(context, fields, "MajorVersion", start + 8, limit);
        _ = RawUInt32(context, fields, "MinorVersion", start + 12, limit);
        _ = RawUInt32(context, fields, "BuildNumber", start + 16, limit);
        if (RawUInt32(context, fields, "PlatformId", start + 20, limit, out var platformId))
        {
            fields.Derived(
                "<PlatformIdName>",
                MdmpFormatting.FormatPlatformId((int)platformId),
                new SourceRange(start + 20, 4));
        }

        if (RawUInt32(context, fields, "CSDVersionRva", start + 24, limit, out var csdRva) && csdRva != 0)
        {
            AddMiniDumpString(context, fields, "<CSDVersion>", csdRva, node);
        }

        _ = RawHexUInt16(context, fields, "SuiteMask", start + 28, limit);
        _ = RawUInt16(context, fields, "Reserved2", start + 30, limit, out _);
        if (node.Range.Length >= 56)
        {
            Span<byte> cpu = stackalloc byte[24];
            if (MdmpRead.ReadAtMost(context.Source, start + 32, cpu) == cpu.Length)
            {
                fields.Raw("CpuInfo", HexFormatting.Format(cpu, cpu.Length), new SourceRange(start + 32, 24));
            }
            else
            {
                fields.Warning(DiagnosticCodes.TruncatedPayload, "SystemInfoStream CpuInfo is truncated.", node.Range);
            }
        }
        else
        {
            fields.Warning(DiagnosticCodes.TruncatedPayload, "SystemInfoStream CpuInfo is truncated.", node.Range);
        }

        return Result(node, title, fields);
    }

    private static NodeParseResult ParseCommentStreamA(ParseContext context, FormatNode node, string title)
    {
        var fields = context.CreateFieldList();
        var maxBytes = (int)Math.Min(node.Range.Length, context.Limits.MaxStringBytes);
        var buffer = new byte[maxBytes];
        var read = maxBytes > 0 ? MdmpRead.ReadAtMost(context.Source, node.Range.Offset, buffer) : 0;
        fields.Raw("Comment", TextDecoding.DisplayPredictedNullTerminated(buffer.AsSpan(0, read)), new SourceRange(node.Range.Offset, read));
        fields.Derived("<TextByteLength>", node.Range.Length, node.Range);
        if (node.Range.Length > read)
        {
            fields.Warning(
                DiagnosticCodes.LimitString,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"Comment has {node.Range.Length} byte(s); only the first {read} byte(s) are shown."),
                node.Range);
        }

        return Result(node, title, fields);
    }

    private static NodeParseResult ParseCommentStreamW(ParseContext context, FormatNode node, string title)
    {
        var fields = context.CreateFieldList();
        var maxBytes = (int)Math.Min(node.Range.Length, context.Limits.MaxStringBytes);
        maxBytes &= ~1;
        var buffer = new byte[maxBytes];
        var read = maxBytes > 0 ? MdmpRead.ReadAtMost(context.Source, node.Range.Offset, buffer) : 0;
        read &= ~1;
        fields.Raw(
            "Comment",
            TextDecoding.DisplayNullTerminated(buffer.AsSpan(0, read), TextEncodings.StrictUtf16Le, 2),
            new SourceRange(node.Range.Offset, read));
        fields.Derived("<TextByteLength>", node.Range.Length, node.Range);
        if (node.Range.Length > read)
        {
            fields.Warning(
                DiagnosticCodes.LimitString,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"Comment has {node.Range.Length} byte(s); only the first {read} byte(s) are shown."),
                node.Range);
        }

        return Result(node, title, fields);
    }

    private static NodeParseResult ParseMiscInfoStream(ParseContext context, FormatNode node, string title)
    {
        var fields = context.CreateFieldList();
        var start = node.Range.Offset;
        var limit = node.Range.End;
        var length = node.Range.Length;
        if (!RawUInt32(context, fields, "SizeOfInfo", start, limit, out var sizeOfInfo))
        {
            return Result(node, title, fields);
        }

        if (sizeOfInfo > length)
        {
            fields.Warning(
                DiagnosticCodes.TruncatedPayload,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"MiscInfoStream SizeOfInfo {sizeOfInfo} exceeds the {length}-byte stream."),
                node.Range);
        }

        var parsedEnd = 4L;
        _ = RawUInt32(context, fields, "Flags1", start + 4, limit);
        _ = RawUInt32(context, fields, "ProcessId", start + 8, limit);
        _ = RawUInt32(context, fields, "ProcessCreateTime", start + 12, limit);
        _ = RawUInt32(context, fields, "ProcessUserTime", start + 16, limit);
        _ = RawUInt32(context, fields, "ProcessKernelTime", start + 20, limit);
        parsedEnd = 24;
        if (length >= 44)
        {
            _ = RawUInt32(context, fields, "ProcessorMaxMhz", start + 24, limit);
            _ = RawUInt32(context, fields, "ProcessorCurrentMhz", start + 28, limit);
            _ = RawUInt32(context, fields, "ProcessorMhzLimit", start + 32, limit);
            _ = RawUInt32(context, fields, "ProcessorMaxIdleState", start + 36, limit);
            _ = RawUInt32(context, fields, "ProcessorCurrentIdleState", start + 40, limit);
            parsedEnd = 44;
        }

        if (length >= 60)
        {
            _ = RawUInt32(context, fields, "ProcessIntegrityLevel", start + 44, limit);
            _ = RawUInt32(context, fields, "ProcessExecuteFlags", start + 48, limit);
            _ = RawUInt32(context, fields, "ProtectedProcess", start + 52, limit);
            _ = RawUInt32(context, fields, "TimeZoneId", start + 56, limit);
            parsedEnd = 60;
            if (length >= 232)
            {
                fields.Derived("<TimeZoneLength>", 172, new SourceRange(start + 60, 172));
                parsedEnd = 232;
            }
        }

        if (length >= 752)
        {
            AddFixedUtf16String(context, fields, "BuildString", start + 232, 260, limit, node);
            parsedEnd = 752;
        }

        if (length >= 832)
        {
            AddFixedUtf16String(context, fields, "DbgBldStr", start + 752, 40, limit, node);
            parsedEnd = 832;
        }

        if (length >= 1360)
        {
            fields.Derived("<XStateDataLength>", 528, new SourceRange(start + 832, 528));
            parsedEnd = 1360;
        }

        if (length >= 1364)
        {
            _ = RawUInt32(context, fields, "ProcessCookie", start + 1360, limit);
            parsedEnd = 1364;
        }

        if (length > parsedEnd)
        {
            fields.Derived("<UnparsedLength>", length - parsedEnd, new SourceRange(start + parsedEnd, length - parsedEnd));
        }

        return Result(node, title, fields);
    }

    private static NodeParseResult ParseSystemMemoryInfoStream(ParseContext context, FormatNode node, string title)
    {
        var fields = context.CreateFieldList();
        var start = node.Range.Offset;
        var limit = node.Range.End;
        _ = RawUInt16(context, fields, "Revision", start, limit, out _);
        _ = RawHexUInt16(context, fields, "Flags", start + 2, limit);
        if (node.Range.Length < 56)
        {
            fields.Warning(DiagnosticCodes.TruncatedPayload, "SystemMemoryInfoStream BasicInfo is truncated.", node.Range);
            if (node.Range.Length > 4)
            {
                fields.Derived("<UnparsedLength>", node.Range.Length - 4, new SourceRange(start + 4, node.Range.Length - 4));
            }

            return Result(node, title, fields);
        }

        _ = RawUInt32(context, fields, "BasicInfo.TimerResolution", start + 4, limit);
        _ = RawUInt32(context, fields, "BasicInfo.PageSize", start + 8, limit);
        _ = RawUInt32(context, fields, "BasicInfo.NumberOfPhysicalPages", start + 12, limit);
        _ = RawUInt32(context, fields, "BasicInfo.LowestPhysicalPageNumber", start + 16, limit);
        _ = RawUInt32(context, fields, "BasicInfo.HighestPhysicalPageNumber", start + 20, limit);
        _ = RawUInt32(context, fields, "BasicInfo.AllocationGranularity", start + 24, limit);
        _ = RawUInt64(context, fields, "BasicInfo.MinimumUserModeAddress", start + 28, limit);
        _ = RawUInt64(context, fields, "BasicInfo.MaximumUserModeAddress", start + 36, limit);
        _ = RawUInt64(context, fields, "BasicInfo.ActiveProcessorsAffinityMask", start + 44, limit);
        _ = RawUInt32(context, fields, "BasicInfo.NumberOfProcessors", start + 52, limit);
        if (node.Range.Length > 56)
        {
            fields.Derived("<UnparsedLength>", node.Range.Length - 56, new SourceRange(start + 56, node.Range.Length - 56));
        }

        return Result(node, title, fields);
    }

    private static NodeParseResult ParseProcessVmCountersStream(ParseContext context, FormatNode node, string title)
    {
        var fields = context.CreateFieldList();
        var start = node.Range.Offset;
        var limit = node.Range.End;
        if (!RawUInt16(context, fields, "Revision", start, limit, out var revision))
        {
            return Result(node, title, fields);
        }

        if (revision < 2)
        {
            fields.Warning(
                DiagnosticCodes.UnsupportedVersion,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"ProcessVmCountersStream revision {revision} is not supported; the version 2 layout is required."),
                new SourceRange(start, 2));
            if (node.Range.Length > 2)
            {
                fields.Derived("<UnparsedLength>", node.Range.Length - 2, new SourceRange(start + 2, node.Range.Length - 2));
            }

            return Result(node, title, fields);
        }

        _ = RawHexUInt16(context, fields, "Flags", start + 2, limit);
        _ = RawUInt32(context, fields, "PageFaultCount", start + 4, limit);
        var names = new[]
        {
            "PeakWorkingSetSize", "WorkingSetSize", "QuotaPeakPagedPoolUsage", "QuotaPagedPoolUsage",
            "QuotaPeakNonPagedPoolUsage", "QuotaNonPagedPoolUsage", "PagefileUsage", "PeakPagefileUsage",
            "PeakVirtualSize", "VirtualSize", "PrivateUsage", "PrivateWorkingSetSize", "SharedCommitUsage",
            "JobSharedCommitUsage", "JobPrivateCommitUsage", "JobPeakPrivateCommitUsage", "JobPrivateCommitLimit",
            "JobTotalCommitLimit",
        };
        for (var index = 0; index < names.Length; index++)
        {
            _ = RawUInt64(context, fields, names[index], start + 8 + (index * 8), limit);
        }

        return Result(node, title, fields);
    }

    private static NodeParseResult ParseThread(ParseContext context, FormatNode node)
    {
        var start = node.Range.Offset;
        var limit = node.Range.End;
        if (!MdmpRead.TryReadUInt32(context.Source, start, limit, out var threadId))
        {
            var truncatedFields = context.CreateFieldList();
            truncatedFields.Warning(DiagnosticCodes.TruncatedPayload, "ThreadId is truncated.", node.Range);
            return Result(node, "Thread", truncatedFields);
        }

        var fields = context.CreateFieldList();
        _ = RawUInt32(context, fields, "SuspendCount", start + 4, limit);
        _ = RawUInt32(context, fields, "PriorityClass", start + 8, limit);
        _ = RawUInt32(context, fields, "Priority", start + 12, limit);
        _ = RawUInt64(context, fields, "Teb", start + 16, limit);
        _ = RawUInt64(context, fields, "Stack.StartOfMemoryRange", start + 24, limit);
        _ = RawUInt32(context, fields, "Stack.DataSize", start + 32, limit);
        _ = RawUInt32(context, fields, "Stack.Rva", start + 36, limit);
        _ = RawUInt32(context, fields, "ThreadContext.DataSize", start + 40, limit);
        _ = RawUInt32(context, fields, "ThreadContext.Rva", start + 44, limit);
        return Result(node, string.Create(CultureInfo.InvariantCulture, $"Thread '0x{threadId:X8}'"), fields);
    }

    private static NodeParseResult ParseModule(ParseContext context, FormatNode node)
    {
        var fields = context.CreateFieldList();
        var start = node.Range.Offset;
        var limit = node.Range.End;
        _ = RawUInt64(context, fields, "BaseOfImage", start, limit);
        _ = RawUInt32(context, fields, "SizeOfImage", start + 8, limit);
        _ = RawUInt32(context, fields, "CheckSum", start + 12, limit);
        _ = RawUInt32(context, fields, "TimeDateStamp", start + 16, limit);
        if (RawUInt32(context, fields, "ModuleNameRva", start + 20, limit, out var nameRva) && nameRva != 0)
        {
            AddMiniDumpString(context, fields, "<ModuleName>", nameRva, node);
        }

        var versionNames = new[]
        {
            "Signature", "StrucVersion", "FileVersionMS", "FileVersionLS", "ProductVersionMS", "ProductVersionLS",
            "FileFlagsMask", "FileFlags", "FileOS", "FileType", "FileSubtype", "FileDateMS", "FileDateLS",
        };
        for (var index = 0; index < versionNames.Length; index++)
        {
            _ = RawUInt32(context, fields, $"VersionInfo.{versionNames[index]}", start + 24 + (index * 4), limit);
        }

        _ = RawUInt32(context, fields, "CvRecord.DataSize", start + 76, limit);
        _ = RawUInt32(context, fields, "CvRecord.Rva", start + 80, limit);
        _ = RawUInt32(context, fields, "MiscRecord.DataSize", start + 84, limit);
        _ = RawUInt32(context, fields, "MiscRecord.Rva", start + 88, limit);
        _ = RawUInt64(context, fields, "Reserved0", start + 92, limit);
        _ = RawUInt64(context, fields, "Reserved1", start + 100, limit);
        return Result(node, "Module", fields);
    }

    private static NodeParseResult ParseMemoryRange(ParseContext context, FormatNode node)
    {
        var fields = context.CreateFieldList();
        var start = node.Range.Offset;
        var limit = node.Range.End;
        _ = RawUInt64(context, fields, "StartOfMemoryRange", start, limit);
        _ = RawUInt32(context, fields, "DataSize", start + 8, limit);
        _ = RawUInt32(context, fields, "Rva", start + 12, limit);
        return Result(node, "MemoryRange", fields);
    }

    private static NodeParseResult ParseMemoryRange64(ParseContext context, FormatNode node)
    {
        var fields = context.CreateFieldList();
        var start = node.Range.Offset;
        var limit = node.Range.End;
        _ = RawUInt64(context, fields, "StartOfMemoryRange", start, limit);
        _ = RawUInt64(context, fields, "DataSize", start + 8, limit);
        var parts = node.StableId?.Split(':');
        if (parts is { Length: 5 }
            && ulong.TryParse(parts[4], NumberStyles.Integer, CultureInfo.InvariantCulture, out var dataRva))
        {
            fields.Derived("<DataRva>", dataRva, node.Range);
        }

        return Result(node, "MemoryRange64", fields);
    }

    private static NodeParseResult ParseUnloadedModule(ParseContext context, FormatNode node)
    {
        var fields = context.CreateFieldList();
        var start = node.Range.Offset;
        var limit = node.Range.End;
        _ = RawUInt64(context, fields, "BaseOfImage", start, limit);
        _ = RawUInt32(context, fields, "SizeOfImage", start + 8, limit);
        _ = RawUInt32(context, fields, "CheckSum", start + 12, limit);
        _ = RawUInt32(context, fields, "TimeDateStamp", start + 16, limit);
        if (RawUInt32(context, fields, "ModuleNameRva", start + 20, limit, out var nameRva) && nameRva != 0)
        {
            AddMiniDumpString(context, fields, "<ModuleName>", nameRva, node);
        }

        return Result(node, "UnloadedModule", fields);
    }

    private static NodeParseResult ParseThreadName(ParseContext context, FormatNode node)
    {
        var start = node.Range.Offset;
        var limit = node.Range.End;
        if (!MdmpRead.TryReadUInt32(context.Source, start, limit, out var threadId))
        {
            var truncatedFields = context.CreateFieldList();
            truncatedFields.Warning(DiagnosticCodes.TruncatedPayload, "ThreadId is truncated.", node.Range);
            return Result(node, "ThreadName", truncatedFields);
        }

        var fields = context.CreateFieldList();
        if (RawUInt64(context, fields, "RvaOfThreadName", start + 4, limit, out var nameRva) && nameRva != 0)
        {
            AddMiniDumpString(context, fields, "<Name>", nameRva, node);
        }

        return Result(node, string.Create(CultureInfo.InvariantCulture, $"ThreadName '0x{threadId:X8}'"), fields);
    }

    private static NodeParseResult ParseMemoryInfo(ParseContext context, FormatNode node)
    {
        var fields = context.CreateFieldList();
        var start = node.Range.Offset;
        var limit = node.Range.End;
        _ = RawUInt64(context, fields, "BaseAddress", start, limit);
        _ = RawUInt64(context, fields, "AllocationBase", start + 8, limit);
        _ = RawUInt32(context, fields, "AllocationProtect", start + 16, limit);
        _ = RawUInt32(context, fields, "__alignment1", start + 20, limit);
        _ = RawUInt64(context, fields, "RegionSize", start + 24, limit);
        _ = RawUInt32(context, fields, "State", start + 32, limit);
        _ = RawUInt32(context, fields, "Protect", start + 36, limit);
        _ = RawUInt32(context, fields, "Type", start + 40, limit);
        _ = RawUInt32(context, fields, "__alignment2", start + 44, limit);
        return Result(node, "MemoryInfo", fields);
    }

    private static void AddMiniDumpString(
        ParseContext context,
        FieldList fields,
        string key,
        ulong rva,
        FormatNode node)
    {
        var offset = rva > (ulong)long.MaxValue ? long.MaxValue : (long)rva;
        if (offset <= 0 || offset > context.Source.Length - 4)
        {
            fields.Warning(
                DiagnosticCodes.InvalidLength,
                string.Create(CultureInfo.InvariantCulture, $"{key} RVA 0x{rva:X} lies outside the file."),
                node.Range);
            return;
        }

        if (!MdmpRead.TryReadUInt32(context.Source, offset, context.Source.Length, out var byteLength))
        {
            fields.Warning(DiagnosticCodes.TruncatedPayload, $"{key} length could not be read.", node.Range);
            return;
        }

        var available = context.Source.Length - (offset + 4);
        long effectiveLength = Math.Min(byteLength, available);
        if (effectiveLength < byteLength)
        {
            fields.Warning(
                DiagnosticCodes.TruncatedPayload,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"{key} declares {byteLength} byte(s) but only {available} are available."),
                node.Range);
        }

        var limited = effectiveLength > context.Limits.MaxStringBytes;
        if (limited)
        {
            effectiveLength = context.Limits.MaxStringBytes;
            fields.Warning(
                DiagnosticCodes.LimitString,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"{key} exceeds MaxStringBytes ({context.Limits.MaxStringBytes} bytes); only the prefix is shown."),
                node.Range);
        }

        if ((effectiveLength & 1) != 0)
        {
            fields.Warning(DiagnosticCodes.InvalidLength, $"{key} has an odd UTF-16 byte length.", node.Range);
            effectiveLength--;
        }

        if (effectiveLength <= 0)
        {
            fields.Derived(key, string.Empty, new SourceRange(offset + 4, 0));
            return;
        }

        var bytes = new byte[(int)effectiveLength];
        var read = MdmpRead.ReadAtMost(context.Source, offset + 4, bytes);
        if (read < bytes.Length)
        {
            fields.Warning(DiagnosticCodes.TruncatedPayload, $"{key} bytes are truncated.", node.Range);
            bytes = bytes[..read];
            read &= ~1;
            bytes = bytes[..read];
        }

        fields.Derived(
            key,
            TextDecoding.Display(bytes, TextEncodings.StrictUtf16Le),
            new SourceRange(offset + 4, bytes.Length));
    }

    private static void AddFixedUtf16String(
        ParseContext context,
        FieldList fields,
        string key,
        long offset,
        int characterCount,
        long limit,
        FormatNode node)
    {
        long maxBytes = Math.Min((long)characterCount * 2, limit - offset);
        if (maxBytes <= 0)
        {
            fields.Warning(DiagnosticCodes.TruncatedPayload, $"{key} is truncated.", node.Range);
            return;
        }

        if (maxBytes > context.Limits.MaxStringBytes)
        {
            fields.Warning(
                DiagnosticCodes.LimitString,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"{key} exceeds MaxStringBytes ({context.Limits.MaxStringBytes} bytes); only the prefix is shown."),
                node.Range);
            maxBytes = context.Limits.MaxStringBytes & ~1;
        }

        maxBytes &= ~1L;
        var bytes = new byte[(int)maxBytes];
        var read = MdmpRead.ReadAtMost(context.Source, offset, bytes);
        if (read < bytes.Length)
        {
            fields.Warning(DiagnosticCodes.TruncatedPayload, $"{key} bytes are truncated.", node.Range);
            bytes = bytes[..(read & ~1)];
        }

        fields.Raw(
            key,
            TextDecoding.DisplayNullTerminated(bytes, TextEncodings.StrictUtf16Le, 2),
            new SourceRange(offset, bytes.Length));
    }

    private static bool RawByte(ParseContext context, FieldList fields, string key, long offset, long limit) =>
        RawByte(context, fields, key, offset, limit, out _);

    private static bool RawByte(
        ParseContext context,
        FieldList fields,
        string key,
        long offset,
        long limit,
        out byte value)
    {
        if (!MdmpRead.TryReadByte(context.Source, offset, limit, out value))
        {
            fields.Warning(
                DiagnosticCodes.TruncatedPayload,
                string.Create(CultureInfo.InvariantCulture, $"'{key}' is truncated."),
                new SourceRange(offset, Math.Max(0, limit - offset)));
            return false;
        }

        fields.Raw(key, value, new SourceRange(offset, 1));
        return true;
    }

    private static bool RawUInt16(
        ParseContext context,
        FieldList fields,
        string key,
        long offset,
        long limit,
        out ushort value)
    {
        if (!MdmpRead.TryReadUInt16(context.Source, offset, limit, out value))
        {
            fields.Warning(
                DiagnosticCodes.TruncatedPayload,
                string.Create(CultureInfo.InvariantCulture, $"'{key}' is truncated."),
                new SourceRange(offset, Math.Max(0, limit - offset)));
            return false;
        }

        fields.Raw(key, value, new SourceRange(offset, 2));
        return true;
    }

    private static bool RawUInt32(
        ParseContext context,
        FieldList fields,
        string key,
        long offset,
        long limit,
        out uint value)
    {
        if (!MdmpRead.TryReadUInt32(context.Source, offset, limit, out value))
        {
            fields.Warning(
                DiagnosticCodes.TruncatedPayload,
                string.Create(CultureInfo.InvariantCulture, $"'{key}' is truncated."),
                new SourceRange(offset, Math.Max(0, limit - offset)));
            return false;
        }

        fields.Raw(key, value, new SourceRange(offset, 4));
        return true;
    }

    private static bool RawUInt32(ParseContext context, FieldList fields, string key, long offset, long limit) =>
        RawUInt32(context, fields, key, offset, limit, out _);

    private static bool RawHexUInt32(ParseContext context, FieldList fields, string key, long offset, long limit)
    {
        if (!MdmpRead.TryReadUInt32(context.Source, offset, limit, out var value))
        {
            fields.Warning(
                DiagnosticCodes.TruncatedPayload,
                string.Create(CultureInfo.InvariantCulture, $"'{key}' is truncated."),
                new SourceRange(offset, Math.Max(0, limit - offset)));
            return false;
        }

        fields.Raw(key, string.Create(CultureInfo.InvariantCulture, $"0x{value:X8}"), new SourceRange(offset, 4));
        return true;
    }

    private static bool RawHexUInt16(ParseContext context, FieldList fields, string key, long offset, long limit)
    {
        if (!MdmpRead.TryReadUInt16(context.Source, offset, limit, out var value))
        {
            fields.Warning(
                DiagnosticCodes.TruncatedPayload,
                string.Create(CultureInfo.InvariantCulture, $"'{key}' is truncated."),
                new SourceRange(offset, Math.Max(0, limit - offset)));
            return false;
        }

        fields.Raw(key, string.Create(CultureInfo.InvariantCulture, $"0x{value:X4}"), new SourceRange(offset, 2));
        return true;
    }

    private static bool RawUInt64(
        ParseContext context,
        FieldList fields,
        string key,
        long offset,
        long limit,
        out ulong value)
    {
        if (!MdmpRead.TryReadUInt64(context.Source, offset, limit, out value))
        {
            fields.Warning(
                DiagnosticCodes.TruncatedPayload,
                string.Create(CultureInfo.InvariantCulture, $"'{key}' is truncated."),
                new SourceRange(offset, Math.Max(0, limit - offset)));
            return false;
        }

        fields.Raw(key, value, new SourceRange(offset, 8));
        return true;
    }

    private static bool RawUInt64(ParseContext context, FieldList fields, string key, long offset, long limit) =>
        RawUInt64(context, fields, key, offset, limit, out _);

    private static NodeParseResult ParseSynthetic(FormatNode node)
    {
        var fields = new FieldList(int.MaxValue);
        fields.Derived("<Length>", node.Range.Length, node.Range);
        fields.Note("This synthetic range is not a parsed MiniDump structure.", node.Range);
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
