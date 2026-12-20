using System.Collections.Frozen;
using System.Globalization;

namespace UniversalParser.Core.Formats.Pe;

/// <summary>
/// PE/COFF constants from the Microsoft PE format specification (WINNT.H). Flag names mirror the
/// header identifiers without the <c>IMAGE_*</c> prefix so a displayed value stays comparable to a
/// native dump; the raw numeric value is always shown first.
/// </summary>
internal static class PeConstants
{
    public const int DosHeaderLength = 0x40;
    public const int CoffHeaderLength = 0x14;
    public const int SectionHeaderLength = 0x28;
    public const int OptionalHeader32Length = 0x60;
    public const int OptionalHeader64Length = 0x70;

    /// <summary>
    /// Fixed optional header plus the maximum documented directory array (16 entries). The header
    /// and its directory table are read as one block so the array offsets stay relative to the header.
    /// </summary>
    public const int OptionalHeaderMaxLength = OptionalHeader64Length + (16 * DataDirectoryEntryLength);
    public const int DataDirectoryEntryLength = 0x08;
    public const int ResourceDirectoryLength = 0x10;
    public const int ResourceDirectoryEntryLength = 0x08;
    public const int ResourceDataEntryLength = 0x10;

    /// <summary>Offset of <c>e_lfanew</c> inside IMAGE_DOS_HEADER.</summary>
    public const int ELfanewOffset = 0x3C;

    public const ushort DosSignature = 0x5A4D; // "MZ" in file order
    public const ushort OptionalMagicPe32 = 0x010B;
    public const ushort OptionalMagicPe32Plus = 0x020B;
    public const ushort OptionalMagicRom = 0x0107;

    public const int DirectoryExport = 0;
    public const int DirectoryImport = 1;
    public const int DirectoryResource = 2;
    public const int DirectoryException = 3;
    public const int DirectoryCertificate = 4;
    public const int DirectoryBaseRelocation = 5;
    public const int DirectoryDebug = 6;
    public const int DirectoryArchitecture = 7;
    public const int DirectoryGlobalPtr = 8;
    public const int DirectoryTls = 9;
    public const int DirectoryLoadConfig = 10;
    public const int DirectoryBoundImport = 11;
    public const int DirectoryImportAddress = 12;
    public const int DirectoryDelayImport = 13;
    public const int DirectoryClrRuntime = 14;
    public const int DirectoryReserved = 15;

    private static readonly FrozenDictionary<int, string> DirectoryNames = new Dictionary<int, string>
    {
        [DirectoryExport] = "ExportTable",
        [DirectoryImport] = "ImportTable",
        [DirectoryResource] = "ResourceTable",
        [DirectoryException] = "ExceptionTable",
        [DirectoryCertificate] = "CertificateTable",
        [DirectoryBaseRelocation] = "BaseRelocationTable",
        [DirectoryDebug] = "Debug",
        [DirectoryArchitecture] = "Architecture",
        [DirectoryGlobalPtr] = "GlobalPtr",
        [DirectoryTls] = "TlsTable",
        [DirectoryLoadConfig] = "LoadConfigTable",
        [DirectoryBoundImport] = "BoundImport",
        [DirectoryImportAddress] = "ImportAddressTable",
        [DirectoryDelayImport] = "DelayImportDescriptor",
        [DirectoryClrRuntime] = "ClrRuntimeHeader",
        [DirectoryReserved] = "Reserved",
    }.ToFrozenDictionary();

    private static readonly FrozenDictionary<ushort, string> MachineNames = new Dictionary<ushort, string>
    {
        [0x0000] = "UNKNOWN",
        [0x014C] = "I386",
        [0x0162] = "R3000",
        [0x0166] = "R4000",
        [0x0168] = "R10000",
        [0x0169] = "WCEMIPSV2",
        [0x0184] = "ALPHA",
        [0x01A2] = "SH3",
        [0x01A3] = "SH3DSP",
        [0x01A4] = "SH3E",
        [0x01A6] = "SH4",
        [0x01A8] = "SH5",
        [0x01C0] = "ARM",
        [0x01C2] = "THUMB",
        [0x01C4] = "ARMNT",
        [0x01D3] = "AM33",
        [0x01F0] = "POWERPC",
        [0x01F1] = "POWERPCFP",
        [0x0200] = "IA64",
        [0x0266] = "MIPS16",
        [0x0284] = "ALPHA64",
        [0x0366] = "MIPSFPU",
        [0x0466] = "MIPSFPU16",
        [0x0520] = "TRICORE",
        [0x0CEF] = "CEF",
        [0x0EBC] = "EBC",
        [0x5032] = "RISCV32",
        [0x5064] = "RISCV64",
        [0x5128] = "RISCV128",
        [0x6232] = "LOONGARCH32",
        [0x6264] = "LOONGARCH64",
        [0x8664] = "AMD64",
        [0x9041] = "M32R",
        [0xAA64] = "ARM64",
        [0xA641] = "ARM64EC",
        [0xA64E] = "ARM64X",
    }.ToFrozenDictionary();

    private static readonly FrozenDictionary<ushort, string> SubsystemNames = new Dictionary<ushort, string>
    {
        [0] = "Unknown",
        [1] = "Native",
        [2] = "Windows GUI",
        [3] = "Windows CUI",
        [4] = "OS/2 CUI",
        [5] = "OS/2 GUI",
        [6] = "Posix CUI",
        [7] = "Native Windows",
        [8] = "Windows CE GUI",
        [9] = "EFI application",
        [10] = "EFI boot service driver",
        [11] = "EFI runtime driver",
        [12] = "EFI ROM",
        [13] = "Xbox",
        [14] = "Windows boot application",
        [16] = "Windows system",
    }.ToFrozenDictionary();

    private static readonly (uint Mask, string Name)[] FileCharacteristics =
    [
        (0x0001, "RELOCS_STRIPPED"),
        (0x0002, "EXECUTABLE_IMAGE"),
        (0x0004, "LINE_NUMS_STRIPPED"),
        (0x0008, "LOCAL_SYMS_STRIPPED"),
        (0x0010, "AGGRESSIVE_WS_TRIM"),
        (0x0020, "LARGE_ADDRESS_AWARE"),
        (0x0080, "BYTES_REVERSED_LO"),
        (0x0100, "32BIT_MACHINE"),
        (0x0200, "DEBUG_STRIPPED"),
        (0x0400, "REMOVABLE_RUN_FROM_SWAP"),
        (0x0800, "NET_RUN_FROM_SWAP"),
        (0x1000, "SYSTEM"),
        (0x2000, "DLL"),
        (0x4000, "UP_SYSTEM_ONLY"),
        (0x8000, "BYTES_REVERSED_HI"),
    ];

    private static readonly (uint Mask, string Name)[] DllCharacteristics =
    [
        (0x0020, "HIGH_ENTROPY_VA"),
        (0x0040, "DYNAMIC_BASE"),
        (0x0080, "FORCE_INTEGRITY"),
        (0x0100, "NX_COMPAT"),
        (0x0200, "NO_ISOLATION"),
        (0x0400, "NO_SEH"),
        (0x0800, "NO_BIND"),
        (0x1000, "APPCONTAINER"),
        (0x2000, "WDM_DRIVER"),
        (0x4000, "GUARD_CF"),
        (0x8000, "TERMINAL_SERVER_AWARE"),
    ];

    private static readonly (uint Mask, string Name)[] SectionCharacteristics =
    [
        (0x00000008, "TYPE_NO_PAD"),
        (0x00000020, "CNT_CODE"),
        (0x00000040, "CNT_INITIALIZED_DATA"),
        (0x00000080, "CNT_UNINITIALIZED_DATA"),
        (0x00000100, "LNK_OTHER"),
        (0x00000200, "LNK_INFO"),
        (0x00000800, "LNK_REMOVE"),
        (0x00001000, "LNK_COMDAT"),
        (0x00008000, "GPREL"),
        (0x00020000, "MEM_PURGEABLE"),
        (0x00040000, "MEM_LOCKED"),
        (0x00080000, "MEM_PRELOAD"),
        (0x01000000, "LNK_NRELOC_OVFL"),
        (0x02000000, "MEM_DISCARDABLE"),
        (0x04000000, "MEM_NOT_CACHED"),
        (0x08000000, "MEM_NOT_PAGED"),
        (0x10000000, "MEM_SHARED"),
        (0x20000000, "MEM_EXECUTE"),
        (0x40000000, "MEM_READ"),
        (0x80000000, "MEM_WRITE"),
    ];

    /// <summary>Resource type identifiers from WINNT.H, used for the RT_* display names.</summary>
    private static readonly FrozenDictionary<uint, string> ResourceTypeNames = new Dictionary<uint, string>
    {
        [1] = "RT_CURSOR",
        [2] = "RT_BITMAP",
        [3] = "RT_ICON",
        [4] = "RT_MENU",
        [5] = "RT_DIALOG",
        [6] = "RT_STRING",
        [7] = "RT_FONTDIR",
        [8] = "RT_FONT",
        [9] = "RT_ACCELERATOR",
        [10] = "RT_RCDATA",
        [11] = "RT_MESSAGETABLE",
        [12] = "RT_GROUP_CURSOR",
        [14] = "RT_GROUP_ICON",
        [16] = "RT_VERSION",
        [17] = "RT_DLGINCLUDE",
        [19] = "RT_PLUGPLAY",
        [20] = "RT_VXD",
        [21] = "RT_ANICURSOR",
        [22] = "RT_ANIICON",
        [23] = "RT_HTML",
        [24] = "RT_MANIFEST",
    }.ToFrozenDictionary();

    public static string DirectoryNodeName(int index) =>
        DirectoryNames.TryGetValue(index, out var name)
            ? name
            : string.Create(CultureInfo.InvariantCulture, $"Directory[{index}]");

    /// <summary>
    /// Only the certificate table stores a file offset in <c>VirtualAddress</c>; every other
    /// directory stores an RVA. This is a property of the specification, not a cross-field guess.
    /// </summary>
    public static bool IsFileOffsetDirectory(int index) => index == DirectoryCertificate;

    public static string FormatMachine(ushort machine) =>
        MachineNames.TryGetValue(machine, out var name) ? name : "unknown";

    public static string FormatSubsystem(ushort subsystem) =>
        SubsystemNames.TryGetValue(subsystem, out var name) ? name : "unknown";

    public static string ResourceTypeName(uint id) =>
        ResourceTypeNames.TryGetValue(id, out var name) ? name : string.Create(CultureInfo.InvariantCulture, $"RT_{id}");

    public static string FormatFileCharacteristics(ushort value) => FormatFlags(value, FileCharacteristics);

    public static string FormatDllCharacteristics(ushort value) => FormatFlags(value, DllCharacteristics);

    public static string FormatSectionCharacteristics(uint value)
    {
        var names = MatchFlags(value, SectionCharacteristics);
        var alignment = value & 0x00F00000;
        if (alignment != 0)
        {
            names.Add(alignment switch
            {
                0x00100000 => "ALIGN_1BYTES",
                0x00200000 => "ALIGN_2BYTES",
                0x00300000 => "ALIGN_4BYTES",
                0x00400000 => "ALIGN_8BYTES",
                0x00500000 => "ALIGN_16BYTES",
                0x00600000 => "ALIGN_32BYTES",
                0x00700000 => "ALIGN_64BYTES",
                0x00800000 => "ALIGN_128BYTES",
                0x00900000 => "ALIGN_256BYTES",
                0x00A00000 => "ALIGN_512BYTES",
                0x00B00000 => "ALIGN_1024BYTES",
                0x00C00000 => "ALIGN_2048BYTES",
                0x00D00000 => "ALIGN_4096BYTES",
                0x00E00000 => "ALIGN_8192BYTES",
                _ => "ALIGN_RESERVED",
            });
        }

        return Compose(value, 8, names);
    }

    private static string FormatFlags(uint value, (uint Mask, string Name)[] flags) =>
        Compose(value, 4, MatchFlags(value, flags));

    private static List<string> MatchFlags(uint value, (uint Mask, string Name)[] flags)
    {
        var names = new List<string>();
        foreach (var (mask, name) in flags)
        {
            if ((value & mask) == mask)
            {
                names.Add(name);
            }
        }

        return names;
    }

    private static string Compose(uint value, int digits, List<string> names)
    {
        var raw = value.ToString($"X{digits}", CultureInfo.InvariantCulture);
        switch (names.Count)
        {
            case 0:
                return string.Create(CultureInfo.InvariantCulture, $"0x{raw}");
            case 1:
                return string.Create(CultureInfo.InvariantCulture, $"0x{raw} ({names[0]})");
            default:
                return string.Create(CultureInfo.InvariantCulture, $"0x{raw} ({string.Join(" | ", names)})");
        }
    }
}
