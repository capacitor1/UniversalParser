using System.Buffers.Binary;
using System.Text;
using UniversalParser.Core.Binary;
using UniversalParser.Core.Model;
using UniversalParser.Core.Parsing;
using UniversalParser.Core.Validation;

namespace UniversalParser.Tests.Formats;

/// <summary>
/// Windows MiniDump (MDMP) coverage: header, stream directory, common stream records, external
/// string descriptors, unknown streams and explicit malformed ranges. Samples are built in memory.
/// </summary>
public sealed class MdmpParserTests
{
    [Fact]
    public void MdmpHeaderDirectoryThreadsModulesMemoryAndCommentParse()
    {
        var file = BuildMdmp(
        [
            new TestStream(7, allocate => BuildSystemInfo(allocate(MiniDumpString("10.0.22631")))),
            new TestStream(3, _ => BuildThreadList()),
            new TestStream(4, allocate => BuildModuleList(allocate(MiniDumpString("game.exe")))),
            new TestStream(5, allocate => BuildMemoryList(allocate(Enumerable.Repeat((byte)0xAA, 16).ToArray()))),
            new TestStream(10, _ => Encoding.ASCII.GetBytes("hello comment\0")),
            new TestStream(0x47670001, _ => [1, 2, 3, 4]),
        ],
        unusedEntries: 1);
        using var source = new MemorySource(file);
        var engine = new ParserEngine(ParserRegistry.CreateDefault());
        var document = engine.Parse(source, "sample.dmp");

        Assert.Equal("mdmp", document.Parser.Id);
        Assert.Equal("Windows MiniDump (MDMP)", document.Root.Name);
        Assert.Empty(document.Diagnostics);
        Assert.Empty(NodeTreeValidator.Validate(document.Root, source.Length, requirePayloadCoverage: true));
        Assert.Equal("Header", document.Root.Children[0].Name);
        Assert.Equal("StreamDirectory", document.Root.Children[1].Name);

        var headerResult = engine.ParseNode(source, document, document.Root.Children[0]);
        Assert.Equal("Header 'MDMP'", headerResult.Title);
        Assert.Equal("0xA05DA793", FieldValue(headerResult, "Version"));
        Assert.Equal("7", FieldValue(headerResult, "NumberOfStreams"));
        Assert.Equal("32", FieldValue(headerResult, "StreamDirectoryRva"));
        Assert.Equal("2026-12-02 14:21:11 UTC", FieldValue(headerResult, "<TimeDateStampUtc>"));
        Assert.Equal("0x0000000000200120", FieldValue(headerResult, "Flags"));

        var directory = document.Root.Children[1];
        Assert.Equal(7, directory.Children.Length);
        var firstEntry = engine.ParseNode(source, document, directory.Children[0]);
        Assert.Equal("StreamDirectoryEntry", firstEntry.Title);
        Assert.Equal("7 (SystemInfoStream)", FieldValue(firstEntry, "streamType"));
        Assert.Equal("56", FieldValue(firstEntry, "dataSize"));
        var unusedEntry = engine.ParseNode(source, document, directory.Children[^1]);
        Assert.Equal("0 (UnusedStream)", FieldValue(unusedEntry, "streamType"));
        Assert.Equal("0", FieldValue(unusedEntry, "dataSize"));
        Assert.Equal("0", FieldValue(unusedEntry, "rva"));

        var systemInfo = Assert.Single(document.Root.Children, static node => node.Name == "SystemInfoStream");
        var systemInfoResult = engine.ParseNode(source, document, systemInfo);
        Assert.Equal("SystemInfoStream '0x00000007'", systemInfoResult.Title);
        Assert.Equal("9", FieldValue(systemInfoResult, "ProcessorArchitecture"));
        Assert.Equal("9 (AMD64)", FieldValue(systemInfoResult, "<ProcessorArchitectureName>"));
        Assert.Equal("8", FieldValue(systemInfoResult, "NumberOfProcessors"));
        Assert.Equal("1 (VER_NT_WORKSTATION)", FieldValue(systemInfoResult, "<ProductTypeName>"));
        Assert.Equal("10", FieldValue(systemInfoResult, "MajorVersion"));
        Assert.Equal("22631", FieldValue(systemInfoResult, "BuildNumber"));
        Assert.Equal("2 (VER_PLATFORM_WIN32_NT)", FieldValue(systemInfoResult, "<PlatformIdName>"));
        Assert.Equal("10.0.22631", FieldValue(systemInfoResult, "<CSDVersion>"));
        Assert.Empty(systemInfoResult.Diagnostics);

        var threadStream = Assert.Single(document.Root.Children, static node => node.Name == "ThreadListStream");
        Assert.Equal("1", FieldValue(engine.ParseNode(source, document, threadStream), "NumberOfThreads"));
        var thread = engine.ParseNode(source, document, threadStream.Children[0]);
        Assert.Equal("Thread '0x00001234'", thread.Title);
        Assert.Equal("1", FieldValue(thread, "SuspendCount"));
        Assert.Equal("32", FieldValue(thread, "PriorityClass"));
        Assert.Equal("13803520", FieldValue(thread, "Teb"));
        Assert.Equal("7020", FieldValue(thread, "Stack.DataSize"));
        Assert.Equal("1147", FieldValue(thread, "ThreadContext.DataSize"));

        var moduleStream = Assert.Single(document.Root.Children, static node => node.Name == "ModuleListStream");
        Assert.Equal("1", FieldValue(engine.ParseNode(source, document, moduleStream), "NumberOfModules"));
        var module = engine.ParseNode(source, document, moduleStream.Children[0]);
        Assert.Equal("Module", module.Title);
        Assert.Equal("4980736", FieldValue(module, "BaseOfImage"));
        Assert.Equal("game.exe", FieldValue(module, "<ModuleName>"));
        Assert.Equal("4277077181", FieldValue(module, "VersionInfo.Signature"));
        Assert.Empty(module.Diagnostics);

        var memoryDataNode = Assert.Single(document.Root.Children, static node => node.Name == "MemoryData[0]");
        var memoryDataResult = engine.ParseNode(source, document, memoryDataNode);
        Assert.Equal("MemoryData", memoryDataResult.Title);
        Assert.Equal("16", FieldValue(memoryDataResult, "<PayloadLength>"));
        Assert.Equal("140668768878592", FieldValue(memoryDataResult, "<StartOfMemoryRange>"));
        var moduleNameNode = Assert.Single(document.Root.Children, static node => node.Name == "ModuleName[0]");
        var moduleNameResult = engine.ParseNode(source, document, moduleNameNode);
        Assert.Equal("ModuleName", moduleNameResult.Title);
        Assert.Equal("22", FieldValue(moduleNameResult, "<PayloadLength>"));

        var memoryStream = Assert.Single(document.Root.Children, static node => node.Name == "MemoryListStream");
        Assert.Equal("1", FieldValue(engine.ParseNode(source, document, memoryStream), "NumberOfMemoryRanges"));
        var memory = engine.ParseNode(source, document, memoryStream.Children[0]);
        Assert.Equal("MemoryRange", memory.Title);
        Assert.Equal("140668768878592", FieldValue(memory, "StartOfMemoryRange"));
        Assert.Equal("16", FieldValue(memory, "DataSize"));

        var commentStream = Assert.Single(document.Root.Children, static node => node.Name == "CommentStreamA");
        var comment = engine.ParseNode(source, document, commentStream);
        Assert.Equal("CommentStreamA '0x0000000A'", comment.Title);
        Assert.Equal("hello comment\\0", FieldValue(comment, "Comment"));
        Assert.Equal("14", FieldValue(comment, "<TextByteLength>"));

        var unknownStream = Assert.Single(document.Root.Children, static node => node.Name == "UnknownStream[0x47670001]");
        Assert.Equal(NodeKind.Unparsed, unknownStream.Kind);
        var unknownResult = engine.ParseNode(source, document, unknownStream);
        Assert.Equal("UnknownStream '0x47670001'", unknownResult.Title);
        Assert.Equal("4", FieldValue(unknownResult, "<PayloadLength>"));
        Assert.Contains(unknownResult.Diagnostics, static diagnostic => diagnostic.Code == DiagnosticCodes.UnparsedPayload);
    }

    [Fact]
    public void MdmpExceptionMiscInfoSystemMemoryAndVmCountersParse()
    {
        var file = BuildMdmp(
        [
            new TestStream(6, _ => BuildExceptionStream()),
            new TestStream(15, _ => BuildMiscInfo()),
            new TestStream(21, _ => BuildSystemMemoryInfo()),
            new TestStream(22, _ => BuildProcessVmCounters()),
        ]);
        using var source = new MemorySource(file);
        var engine = new ParserEngine(ParserRegistry.CreateDefault());
        var document = engine.Parse(source, "info.dmp");

        Assert.Empty(document.Diagnostics);
        Assert.Empty(NodeTreeValidator.Validate(document.Root, source.Length, requirePayloadCoverage: true));

        var exception = Assert.Single(document.Root.Children, static node => node.Name == "ExceptionStream");
        var exceptionResult = engine.ParseNode(source, document, exception);
        Assert.Equal("ExceptionStream '0x00000006'", exceptionResult.Title);
        Assert.Equal("4660", FieldValue(exceptionResult, "ThreadId"));
        Assert.Equal("0xC0000005", FieldValue(exceptionResult, "ExceptionCode"));
        Assert.Equal("2", FieldValue(exceptionResult, "NumberParameters"));
        Assert.Equal("57005", FieldValue(exceptionResult, "ExceptionInformation[1]"));
        Assert.Equal("1200", FieldValue(exceptionResult, "ThreadContext.DataSize"));

        var misc = Assert.Single(document.Root.Children, static node => node.Name == "MiscInfoStream");
        var miscResult = engine.ParseNode(source, document, misc);
        Assert.Equal("MiscInfoStream '0x0000000F'", miscResult.Title);
        Assert.Equal("1364", FieldValue(miscResult, "SizeOfInfo"));
        Assert.Equal("1234", FieldValue(miscResult, "ProcessId"));
        Assert.Equal("3400", FieldValue(miscResult, "ProcessorMaxMhz"));
        Assert.Equal("16384", FieldValue(miscResult, "ProcessIntegrityLevel"));
        Assert.Equal("10.0.22631\\0", FieldValue(miscResult, "BuildString"));
        Assert.Equal("dbgcore.amd64,10.0\\0", FieldValue(miscResult, "DbgBldStr"));
        Assert.Equal("528", FieldValue(miscResult, "<XStateDataLength>"));
        Assert.Equal("305419896", FieldValue(miscResult, "ProcessCookie"));
        Assert.Empty(miscResult.Diagnostics);

        var systemMemory = Assert.Single(document.Root.Children, static node => node.Name == "SystemMemoryInfoStream");
        var systemMemoryResult = engine.ParseNode(source, document, systemMemory);
        Assert.Equal("SystemMemoryInfoStream '0x00000015'", systemMemoryResult.Title);
        Assert.Equal("1", FieldValue(systemMemoryResult, "Revision"));
        Assert.Equal("0x000F", FieldValue(systemMemoryResult, "Flags"));
        Assert.Equal("156250", FieldValue(systemMemoryResult, "BasicInfo.TimerResolution"));
        Assert.Equal("4096", FieldValue(systemMemoryResult, "BasicInfo.PageSize"));
        Assert.Equal("8", FieldValue(systemMemoryResult, "BasicInfo.NumberOfProcessors"));

        var vmCounters = Assert.Single(document.Root.Children, static node => node.Name == "ProcessVmCountersStream");
        var vmResult = engine.ParseNode(source, document, vmCounters);
        Assert.Equal("ProcessVmCountersStream '0x00000016'", vmResult.Title);
        Assert.Equal("2", FieldValue(vmResult, "Revision"));
        Assert.Equal("0x000F", FieldValue(vmResult, "Flags"));
        Assert.Equal("42", FieldValue(vmResult, "PageFaultCount"));
        Assert.Equal("100", FieldValue(vmResult, "PeakWorkingSetSize"));
        Assert.Equal("117", FieldValue(vmResult, "JobTotalCommitLimit"));
    }

    [Fact]
    public void MdmpThreadNamesUnloadedModulesMemory64AndMemoryInfoParse()
    {
        var file = BuildMdmp(
        [
            new TestStream(24, allocate => BuildThreadNames(allocate(MiniDumpString("Main Thread")))),
            new TestStream(14, allocate => BuildUnloadedModules(allocate(MiniDumpString("old.dll")))),
            new TestStream(9, _ => BuildMemory64List()),
            new TestStream(16, _ => BuildMemoryInfoList()),
        ]);
        using var source = new MemorySource(file);
        var engine = new ParserEngine(ParserRegistry.CreateDefault());
        var document = engine.Parse(source, "extended.dmp");

        Assert.Empty(document.Diagnostics);
        Assert.Empty(NodeTreeValidator.Validate(document.Root, source.Length, requirePayloadCoverage: true));

        var threadNames = Assert.Single(document.Root.Children, static node => node.Name == "ThreadNamesStream");
        Assert.Equal("1", FieldValue(engine.ParseNode(source, document, threadNames), "NumberOfThreadNames"));
        var threadName = engine.ParseNode(source, document, threadNames.Children[0]);
        Assert.Equal("ThreadName '0x00001234'", threadName.Title);
        Assert.Equal("Main Thread", FieldValue(threadName, "<Name>"));

        var unloaded = Assert.Single(document.Root.Children, static node => node.Name == "UnloadedModuleListStream");
        var unloadedHeader = engine.ParseNode(source, document, unloaded);
        Assert.Equal("12", FieldValue(unloadedHeader, "SizeOfHeader"));
        Assert.Equal("24", FieldValue(unloadedHeader, "SizeOfEntry"));
        Assert.Equal("1", FieldValue(unloadedHeader, "NumberOfEntries"));
        var unloadedModule = engine.ParseNode(source, document, unloaded.Children[0]);
        Assert.Equal("UnloadedModule", unloadedModule.Title);
        Assert.Equal("old.dll", FieldValue(unloadedModule, "<ModuleName>"));

        var memory64 = Assert.Single(document.Root.Children, static node => node.Name == "Memory64ListStream");
        var memory64Header = engine.ParseNode(source, document, memory64);
        Assert.Equal("1", FieldValue(memory64Header, "NumberOfMemoryRanges"));
        Assert.Equal("20480", FieldValue(memory64Header, "BaseRva"));
        var memory64Entry = engine.ParseNode(source, document, memory64.Children[0]);
        Assert.Equal("MemoryRange64", memory64Entry.Title);
        Assert.Equal("20480", FieldValue(memory64Entry, "<DataRva>"));
        Assert.Equal("256", FieldValue(memory64Entry, "DataSize"));

        var memoryInfo = Assert.Single(document.Root.Children, static node => node.Name == "MemoryInfoListStream");
        var memoryInfoHeader = engine.ParseNode(source, document, memoryInfo);
        Assert.Equal("16", FieldValue(memoryInfoHeader, "SizeOfHeader"));
        Assert.Equal("48", FieldValue(memoryInfoHeader, "SizeOfEntry"));
        Assert.Equal("1", FieldValue(memoryInfoHeader, "NumberOfEntries"));
        var memoryInfoEntry = engine.ParseNode(source, document, memoryInfo.Children[0]);
        Assert.Equal("MemoryInfo", memoryInfoEntry.Title);
        Assert.Equal("4096", FieldValue(memoryInfoEntry, "RegionSize"));
        Assert.Equal("131072", FieldValue(memoryInfoEntry, "Type"));
    }

    [Fact]
    public void MdmpProbeAcceptsMdmpAndRejectsOthers()
    {
        var registry = ParserRegistry.CreateDefault();
        using (var source = new MemorySource(BuildMdmp([])))
        {
            var detection = registry.Detect(source, ParseLimits.Default);
            Assert.Equal("mdmp", detection.Parser.Id);
            Assert.Equal(ProbeConfidence.Strong, detection.Probe.Confidence);
        }

        using (var source = new MemorySource(Encoding.ASCII.GetBytes("MD")))
        {
            var detection = registry.Detect(source, ParseLimits.Default);
            Assert.Equal("mdmp", detection.Parser.Id);
            Assert.Equal(ProbeConfidence.Weak, detection.Probe.Confidence);
        }

        using (var source = new MemorySource(Encoding.ASCII.GetBytes("MDMP").Concat(new byte[20]).ToArray()))
        {
            var detection = registry.Detect(source, ParseLimits.Default);
            Assert.Equal("mdmp", detection.Parser.Id);
            Assert.Equal(ProbeConfidence.Weak, detection.Probe.Confidence);
        }

        var badVersion = BuildMdmp([], version: 0x00001234);
        using (var source = new MemorySource(badVersion))
        {
            var detection = registry.Detect(source, ParseLimits.Default);
            Assert.Equal("mdmp", detection.Parser.Id);
            Assert.Equal(ProbeConfidence.Weak, detection.Probe.Confidence);
        }

        var badDirectory = (byte[])BuildMdmp([]).Clone();
        BinaryPrimitives.WriteUInt32LittleEndian(badDirectory.AsSpan(12, 4), 0xFFFF);
        using (var source = new MemorySource(badDirectory))
        {
            var detection = registry.Detect(source, ParseLimits.Default);
            Assert.Equal("mdmp", detection.Parser.Id);
            Assert.Equal(ProbeConfidence.Weak, detection.Probe.Confidence);
        }

        using (var source = new MemorySource(Encoding.ASCII.GetBytes("RIFF\x04\x00\x00\x00WAVE")))
        {
            var detection = registry.Detect(source, ParseLimits.Default);
            Assert.NotEqual("mdmp", detection.Parser.Id);
        }
    }

    [Fact]
    public void MdmpTruncatedAndMalformedStructuresStayExplicit()
    {
        var engine = new ParserEngine(ParserRegistry.CreateDefault());
        using (var source = new MemorySource(Encoding.ASCII.GetBytes("MDMP").Concat(new byte[20]).ToArray()))
        {
            var document = engine.Parse(source, "short-header.dmp");
            Assert.Contains(document.Diagnostics, static diagnostic => diagnostic.Code == DiagnosticCodes.TruncatedHeader);
            Assert.Empty(NodeTreeValidator.Validate(document.Root, source.Length, requirePayloadCoverage: true));
            var header = Assert.Single(document.Root.Children);
            Assert.Equal("Header", header.Name);
            Assert.Equal(24, header.Range.Length);
            var headerResult = engine.ParseNode(source, document, header);
            Assert.Contains(headerResult.Diagnostics, static diagnostic => diagnostic.Code == DiagnosticCodes.TruncatedHeader);
        }

        var badDirectory = (byte[])BuildMdmp([new TestStream(7, _ => BuildSystemInfo(0))]).Clone();
        BinaryPrimitives.WriteUInt32LittleEndian(badDirectory.AsSpan(12, 4), 0xFFFF);
        using (var source = new MemorySource(badDirectory))
        {
            var document = engine.Parse(source, "bad-directory.dmp");
            Assert.Contains(document.Diagnostics, static diagnostic => diagnostic.Code == DiagnosticCodes.InvalidLength);
            Assert.Empty(NodeTreeValidator.Validate(document.Root, source.Length, requirePayloadCoverage: true));
            Assert.Equal(["Header", "<unparsed data>"], document.Root.Children.Select(static node => node.Name));
        }

        var truncatedStream = BuildMdmp([new TestStream(3, _ => BuildThreadList())]);
        var truncated = truncatedStream[..^8];
        using (var source = new MemorySource(truncated))
        {
            var document = engine.Parse(source, "truncated-stream.dmp");
            Assert.Contains(document.Diagnostics, static diagnostic => diagnostic.Code == DiagnosticCodes.TruncatedPayload);
            Assert.Empty(NodeTreeValidator.Validate(document.Root, source.Length, requirePayloadCoverage: true));
            var threadStream = Assert.Single(document.Root.Children, static node => node.Name == "ThreadListStream");
            Assert.True(threadStream.Range.Length < 52);
        }
    }

    private sealed record TestStream(uint Type, Func<Func<byte[], uint>, byte[]> Build);

    private static byte[] BuildMdmp(
        TestStream[] streams,
        int unusedEntries = 0,
        uint version = 0xA05DA793)
    {
        var totalEntries = streams.Length + unusedEntries;
        const int directoryStart = 32;
        var directoryEnd = directoryStart + (totalEntries * 12);
        var extra = new List<byte>();
        uint Allocate(byte[] data)
        {
            var rva = (uint)(directoryEnd + extra.Count);
            extra.AddRange(data);
            return rva;
        }

        var built = new List<(uint Type, byte[] Data)>();
        foreach (var stream in streams)
        {
            built.Add((stream.Type, stream.Build(Allocate)));
        }

        var streamStart = directoryEnd + extra.Count;
        var position = streamStart;
        var directoryEntries = new List<byte>();
        var streamData = new List<byte>();
        foreach (var stream in built)
        {
            directoryEntries.AddRange(Combine(Le32(stream.Type), Le32((uint)stream.Data.Length), Le32((uint)position)));
            streamData.AddRange(stream.Data);
            position += stream.Data.Length;
        }

        for (var index = 0; index < unusedEntries; index++)
        {
            directoryEntries.AddRange(new byte[12]);
        }

        var header = new List<byte>();
        header.AddRange("MDMP"u8.ToArray());
        header.AddRange(Le32(version));
        header.AddRange(Le32((uint)totalEntries));
        header.AddRange(Le32((uint)directoryStart));
        header.AddRange(Le32(0));
        header.AddRange(Le32(1796221271));
        header.AddRange(Le64(0x200120));
        Assert.Equal(32, header.Count);
        header.AddRange(directoryEntries);
        header.AddRange(extra);
        header.AddRange(streamData);
        return header.ToArray();
    }

    private static byte[] BuildSystemInfo(uint csdVersionRva)
    {
        var data = new byte[56];
        WriteU16(data, 0, 9);
        WriteU16(data, 2, 6);
        WriteU16(data, 4, 0x1234);
        data[6] = 8;
        data[7] = 1;
        WriteU32(data, 8, 10);
        WriteU32(data, 12, 0);
        WriteU32(data, 16, 22631);
        WriteU32(data, 20, 2);
        WriteU32(data, 24, csdVersionRva);
        WriteU16(data, 28, 0x0100);
        WriteU16(data, 30, 0);
        data[32] = 0x5A;
        return data;
    }

    private static byte[] BuildThreadList()
    {
        var data = new byte[52];
        WriteU32(data, 0, 1);
        var start = 4;
        WriteU32(data, start, 0x1234);
        WriteU32(data, start + 4, 1);
        WriteU32(data, start + 8, 0x20);
        WriteU32(data, start + 12, 0);
        WriteU64(data, start + 16, 0xD2A000);
        WriteU64(data, start + 24, 0xF00000);
        WriteU32(data, start + 32, 7020);
        WriteU32(data, start + 36, 0xF69A);
        WriteU32(data, start + 40, 1147);
        WriteU32(data, start + 44, 0xF69B);
        return data;
    }

    private static byte[] BuildModuleList(uint nameRva)
    {
        var data = new byte[112];
        WriteU32(data, 0, 1);
        var start = 4;
        WriteU64(data, start, 0x4C0000);
        WriteU32(data, start + 8, 3510272);
        WriteU32(data, start + 12, 2984264);
        WriteU32(data, start + 16, 1792616970);
        WriteU32(data, start + 20, nameRva);
        WriteU32(data, start + 24, 0xFEEF04BD);
        WriteU32(data, start + 28, 0x00010000);
        WriteU32(data, start + 32, 0x000B0000);
        WriteU32(data, start + 36, 0x00460000);
        WriteU32(data, start + 76, 16);
        WriteU32(data, start + 80, 0x2000);
        WriteU32(data, start + 84, 32);
        WriteU32(data, start + 88, 0x2100);
        return data;
    }

    private static byte[] BuildMemoryList(uint memoryRva)
    {
        var data = new byte[20];
        WriteU32(data, 0, 1);
        WriteU64(data, 4, 0x7FF000000000);
        WriteU32(data, 12, 16);
        WriteU32(data, 16, memoryRva);
        return data;
    }

    private static byte[] BuildExceptionStream()
    {
        var data = new byte[168];
        WriteU32(data, 0, 0x1234);
        WriteU32(data, 8, 0xC0000005);
        WriteU64(data, 24, 0x140001000);
        WriteU32(data, 32, 2);
        WriteU64(data, 40, 0);
        WriteU64(data, 48, 0xDEAD);
        WriteU32(data, 160, 1200);
        WriteU32(data, 164, 0x2000);
        return data;
    }

    private static byte[] BuildMiscInfo()
    {
        var data = new byte[1364];
        WriteU32(data, 0, 1364);
        WriteU32(data, 4, 0x3F7);
        WriteU32(data, 8, 1234);
        WriteU32(data, 12, 1796221270);
        WriteU32(data, 24, 3400);
        WriteU32(data, 28, 3400);
        WriteU32(data, 32, 3400);
        WriteU32(data, 36, 3);
        WriteU32(data, 40, 3);
        WriteU32(data, 44, 16384);
        WriteU32(data, 48, 58);
        WriteU32(data, 52, 0);
        WriteU32(data, 56, 0);
        WriteU16(data, 60, 0xFE20);
        WriteFixedUtf16(data, 232, 260, "10.0.22631");
        WriteFixedUtf16(data, 752, 40, "dbgcore.amd64,10.0");
        WriteU32(data, 1360, 0x12345678);
        return data;
    }

    private static byte[] BuildSystemMemoryInfo()
    {
        var data = new byte[56];
        WriteU16(data, 0, 1);
        WriteU16(data, 2, 0x000F);
        WriteU32(data, 4, 156250);
        WriteU32(data, 8, 4096);
        WriteU32(data, 12, 1000);
        WriteU32(data, 16, 0);
        WriteU32(data, 20, 999);
        WriteU32(data, 24, 65536);
        WriteU64(data, 28, 0x10000);
        WriteU64(data, 36, 0x7FFFFFFEFFFF);
        WriteU64(data, 44, 0xFF);
        WriteU32(data, 52, 8);
        return data;
    }

    private static byte[] BuildProcessVmCounters()
    {
        var data = new byte[152];
        WriteU16(data, 0, 2);
        WriteU16(data, 2, 0x000F);
        WriteU32(data, 4, 42);
        for (var index = 0; index < 18; index++)
        {
            WriteU64(data, 8 + (index * 8), (ulong)(100 + index));
        }

        return data;
    }

    private static byte[] BuildThreadNames(uint nameRva)
    {
        var data = new byte[16];
        WriteU32(data, 0, 1);
        WriteU32(data, 4, 0x1234);
        WriteU64(data, 8, nameRva);
        return data;
    }

    private static byte[] BuildUnloadedModules(uint nameRva)
    {
        var data = new byte[36];
        WriteU32(data, 0, 12);
        WriteU32(data, 4, 24);
        WriteU32(data, 8, 1);
        WriteU64(data, 12, 0x10000);
        WriteU32(data, 20, 0x2000);
        WriteU32(data, 24, 0);
        WriteU32(data, 28, 1700000000);
        WriteU32(data, 32, nameRva);
        return data;
    }

    private static byte[] BuildMemory64List()
    {
        var data = new byte[32];
        WriteU64(data, 0, 1);
        WriteU64(data, 8, 0x5000);
        WriteU64(data, 16, 0x7FF000000000);
        WriteU64(data, 24, 0x100);
        return data;
    }

    private static byte[] BuildMemoryInfoList()
    {
        var data = new byte[64];
        WriteU32(data, 0, 16);
        WriteU32(data, 4, 48);
        WriteU64(data, 8, 1);
        WriteU64(data, 16, 0x10000);
        WriteU64(data, 24, 0x10000);
        WriteU32(data, 32, 4);
        WriteU64(data, 40, 0x1000);
        WriteU32(data, 48, 0x1000);
        WriteU32(data, 52, 4);
        WriteU32(data, 56, 0x20000);
        return data;
    }

    private static byte[] MiniDumpString(string text)
    {
        var encoded = Encoding.Unicode.GetBytes(text);
        var data = new byte[4 + encoded.Length + 2];
        WriteU32(data, 0, (uint)encoded.Length);
        encoded.CopyTo(data, 4);
        return data;
    }

    private static void WriteFixedUtf16(byte[] destination, int offset, int characterCount, string text)
    {
        var encoded = Encoding.Unicode.GetBytes(text);
        var length = Math.Min(encoded.Length, (characterCount * 2) - 2);
        encoded.AsSpan(0, length).CopyTo(destination.AsSpan(offset, length));
    }

    private static void WriteU16(byte[] destination, int offset, ushort value) =>
        BinaryPrimitives.WriteUInt16LittleEndian(destination.AsSpan(offset, 2), value);

    private static void WriteU32(byte[] destination, int offset, uint value) =>
        BinaryPrimitives.WriteUInt32LittleEndian(destination.AsSpan(offset, 4), value);

    private static void WriteU64(byte[] destination, int offset, ulong value) =>
        BinaryPrimitives.WriteUInt64LittleEndian(destination.AsSpan(offset, 8), value);

    private static byte[] Combine(params byte[][] parts)
    {
        var file = new List<byte>();
        foreach (var part in parts)
        {
            file.AddRange(part);
        }

        return file.ToArray();
    }

    private static byte[] Le32(uint value)
    {
        var bytes = new byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, value);
        return bytes;
    }

    private static byte[] Le64(ulong value)
    {
        var bytes = new byte[8];
        BinaryPrimitives.WriteUInt64LittleEndian(bytes, value);
        return bytes;
    }

    private static string? FieldValue(NodeParseResult result, string key)
    {
        foreach (var field in result.Fields)
        {
            if (field.Key == key)
            {
                return field.Value;
            }
        }

        return null;
    }
}
