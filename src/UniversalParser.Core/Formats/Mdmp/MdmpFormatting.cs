using System.Collections.Frozen;
using System.Globalization;

namespace UniversalParser.Core.Formats.Mdmp;

/// <summary>Windows MiniDump stream, architecture and header display names.</summary>
internal static class MdmpFormatting
{
    public const uint MinidumpVersion = 0xA793;

    private static readonly FrozenDictionary<uint, string> StreamTypeNames = new Dictionary<uint, string>()
    {
        [0] = "UnusedStream",
        [1] = "ReservedStream0",
        [2] = "ReservedStream1",
        [3] = "ThreadListStream",
        [4] = "ModuleListStream",
        [5] = "MemoryListStream",
        [6] = "ExceptionStream",
        [7] = "SystemInfoStream",
        [8] = "ThreadExListStream",
        [9] = "Memory64ListStream",
        [10] = "CommentStreamA",
        [11] = "CommentStreamW",
        [12] = "HandleDataStream",
        [13] = "FunctionTableStream",
        [14] = "UnloadedModuleListStream",
        [15] = "MiscInfoStream",
        [16] = "MemoryInfoListStream",
        [17] = "ThreadInfoListStream",
        [18] = "HandleOperationListStream",
        [19] = "TokenStream",
        [20] = "JavaScriptDataStream",
        [21] = "SystemMemoryInfoStream",
        [22] = "ProcessVmCountersStream",
        [23] = "IptTraceStream",
        [24] = "ThreadNamesStream",
    }.ToFrozenDictionary();

    private static readonly FrozenDictionary<int, string> ProcessorArchitectures = new Dictionary<int, string>()
    {
        [0] = "Intel x86",
        [5] = "ARM",
        [6] = "IA64",
        [9] = "AMD64",
        [12] = "ARM64",
    }.ToFrozenDictionary();

    private static readonly FrozenDictionary<int, string> ProductTypes = new Dictionary<int, string>()
    {
        [1] = "VER_NT_WORKSTATION",
        [2] = "VER_NT_DOMAIN_CONTROLLER",
        [3] = "VER_NT_SERVER",
    }.ToFrozenDictionary();

    private static readonly FrozenDictionary<int, string> PlatformIds = new Dictionary<int, string>()
    {
        [0] = "VER_PLATFORM_WIN32s",
        [1] = "VER_PLATFORM_WIN32_WINDOWS",
        [2] = "VER_PLATFORM_WIN32_NT",
    }.ToFrozenDictionary();

    public static string? StreamTypeName(uint type) =>
        StreamTypeNames.TryGetValue(type, out var name) ? name : null;

    public static string FormatStreamType(uint type) =>
        StreamTypeName(type) is { } name
            ? string.Create(CultureInfo.InvariantCulture, $"{type} ({name})")
            : string.Create(CultureInfo.InvariantCulture, $"0x{type:X8}");

    public static string StreamNodeName(uint type) =>
        StreamTypeName(type) ?? string.Create(CultureInfo.InvariantCulture, $"UnknownStream[0x{type:X8}]");

    public static string StreamTitle(uint type) =>
        StreamTypeName(type) is { } name
            ? string.Create(CultureInfo.InvariantCulture, $"{name} '0x{type:X8}'")
            : string.Create(CultureInfo.InvariantCulture, $"UnknownStream '0x{type:X8}'");

    public static string FormatProcessorArchitecture(int value) =>
        ProcessorArchitectures.TryGetValue(value, out var name)
            ? string.Create(CultureInfo.InvariantCulture, $"{value} ({name})")
            : value.ToString(CultureInfo.InvariantCulture);

    public static string FormatProductType(int value) =>
        ProductTypes.TryGetValue(value, out var name)
            ? string.Create(CultureInfo.InvariantCulture, $"{value} ({name})")
            : value.ToString(CultureInfo.InvariantCulture);

    public static string FormatPlatformId(int value) =>
        PlatformIds.TryGetValue(value, out var name)
            ? string.Create(CultureInfo.InvariantCulture, $"{value} ({name})")
            : value.ToString(CultureInfo.InvariantCulture);

    public static string ReferenceNodeName(string kind, int index) => kind switch
    {
        "memory-data" => string.Create(CultureInfo.InvariantCulture, $"MemoryData[{index}]"),
        "memory64-data" => string.Create(CultureInfo.InvariantCulture, $"MemoryData64[{index}]"),
        "thread-stack" => string.Create(CultureInfo.InvariantCulture, $"ThreadStack[{index}]"),
        "thread-context" => string.Create(CultureInfo.InvariantCulture, $"ThreadContext[{index}]"),
        "module-name" => string.Create(CultureInfo.InvariantCulture, $"ModuleName[{index}]"),
        "module-cv" => string.Create(CultureInfo.InvariantCulture, $"ModuleCvRecord[{index}]"),
        "module-misc" => string.Create(CultureInfo.InvariantCulture, $"ModuleMiscRecord[{index}]"),
        "exception-context" => "ExceptionThreadContext",
        "system-info-csd" => "SystemInfoCSDVersion",
        "unloaded-module-name" => string.Create(CultureInfo.InvariantCulture, $"UnloadedModuleName[{index}]"),
        "thread-name-string" => string.Create(CultureInfo.InvariantCulture, $"ThreadNameString[{index}]"),
        _ => string.Create(CultureInfo.InvariantCulture, $"ReferencedData[{index}]"),
    };

    public static string ReferenceTitle(string kind) => kind switch
    {
        "memory-data" => "MemoryData",
        "memory64-data" => "MemoryData64",
        "thread-stack" => "ThreadStack",
        "thread-context" => "ThreadContext",
        "module-name" => "ModuleName",
        "module-cv" => "ModuleCvRecord",
        "module-misc" => "ModuleMiscRecord",
        "exception-context" => "ExceptionThreadContext",
        "system-info-csd" => "SystemInfoCSDVersion",
        "unloaded-module-name" => "UnloadedModuleName",
        "thread-name-string" => "ThreadNameString",
        _ => "ReferencedData",
    };

    public static string FormatUnixTime(uint seconds)
    {
        var value = DateTimeOffset.FromUnixTimeSeconds(seconds);
        return value.ToString("yyyy-MM-dd HH:mm:ss 'UTC'", CultureInfo.InvariantCulture);
    }
}
