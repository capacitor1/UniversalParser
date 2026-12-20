using System.Buffers.Binary;
using System.Collections.Frozen;
using System.Globalization;
using UniversalParser.Core.Binary;
using UniversalParser.Core.Formatting;

namespace UniversalParser.Core.Formats.Pe;

/// <summary>
/// One IMAGE_SECTION_HEADER. Values are the declared header fields; range clamping happens in the
/// tree builder so the fields always show what the file states.
/// </summary>
internal sealed record PeSectionHeader(
    int Index,
    long HeaderOffset,
    string Name,
    uint VirtualSize,
    uint VirtualAddress,
    uint SizeOfRawData,
    uint PointerToRawData,
    uint PointerToRelocations,
    uint PointerToLinenumbers,
    ushort NumberOfRelocations,
    ushort NumberOfLinenumbers,
    uint Characteristics)
{
    /// <summary>
    /// Extent used for RVA lookups. The loader maps the larger of the two sizes, so a section whose
    /// virtual size exceeds its raw size still resolves addresses inside the mapped image.
    /// </summary>
    public long VirtualExtent => Math.Max(VirtualSize, SizeOfRawData);
}

/// <summary>One IMAGE_DATA_DIRECTORY entry, resolved as far as the format allows.</summary>
internal readonly record struct PeDataDirectory(
    int Index,
    long EntryOffset,
    uint VirtualAddress,
    uint Size)
{
    /// <summary>
    /// The certificate table stores a file offset; every other directory stores an RVA. That is a
    /// property of the specification, not a cross-field guess.
    /// </summary>
    public bool IsFileOffset => PeConstants.IsFileOffsetDirectory(Index);

    public string Name => PeConstants.DirectoryNodeName(Index);
}

/// <summary>
/// Header layout of one PE image, read once and shared by the tree builder and the per-node parser.
/// Every offset is derived from <c>e_lfanew</c> and <c>SizeOfOptionalHeader</c>, and every length is
/// clamped to the file.
/// </summary>
internal sealed class PeLayout
{
    public long FileLength { get; init; }

    /// <summary>True when the file starts with the DOS <c>MZ</c> signature.</summary>
    public bool HasDosSignature { get; init; }

    /// <summary>True when a full IMAGE_DOS_HEADER (0x40 bytes) is readable.</summary>
    public bool HasDosHeader { get; init; }

    /// <summary>True when <c>e_lfanew</c> points at <c>PE\0\0</c> inside the file.</summary>
    public bool HasPeSignature { get; init; }

    public uint ELfanew { get; init; }

    /// <summary>
    /// The two-character header at <c>e_lfanew</c> when it is one of the legacy executable headers
    /// (<c>NE</c>/<c>LE</c>/<c>LX</c>) instead of <c>PE\0\0</c>. Pure DOS images leave this empty.
    /// Only the signature is reported; the 16-bit structure itself is not parsed.
    /// </summary>
    public string LegacySignature { get; init; } = string.Empty;

    public long SignatureOffset { get; init; }
    public long CoffOffset { get; init; }

    public ushort Machine { get; init; }
    public ushort NumberOfSections { get; init; }
    public uint TimeDateStamp { get; init; }
    public uint PointerToSymbolTable { get; init; }
    public uint NumberOfSymbols { get; init; }
    public ushort SizeOfOptionalHeader { get; init; }
    public ushort Characteristics { get; init; }

    public long OptionalOffset { get; init; }
    public ushort OptionalMagic { get; init; }

    /// <summary>Fixed part of the optional header: 0x60 for PE32, 0x70 for PE32+.</summary>
    public int OptionalFixedLength { get; init; }

    /// <summary>End of the declared optional header, clamped to the file.</summary>
    public long OptionalEnd { get; init; }

    public long DirectoryStart { get; init; }
    public int DirectoryCount { get; init; }
    public uint NumberOfRvaAndSizes { get; init; }

    public long SectionTableStart { get; init; }

    public uint AddressOfEntryPoint { get; init; }
    public ulong ImageBase { get; init; }
    public uint SectionAlignment { get; init; }
    public uint FileAlignment { get; init; }
    public uint SizeOfImage { get; init; }
    public uint SizeOfHeaders { get; init; }
    public uint CheckSum { get; init; }
    public ushort Subsystem { get; init; }
    public ushort DllCharacteristics { get; init; }

    public IReadOnlyList<PeSectionHeader> Sections { get; init; } = [];
    public IReadOnlyList<PeDataDirectory> Directories { get; init; } = [];

    /// <summary>True when the optional header magic is one the loader accepts for an image.</summary>
    public bool HasKnownOptionalMagic =>
        OptionalMagic is PeConstants.OptionalMagicPe32 or PeConstants.OptionalMagicPe32Plus;

    /// <summary>
    /// Maps an RVA to a file offset. An address that falls in no section, or in a section's virtual
    /// tail with no backing file bytes, returns false: the caller then shows the RVA alone, because
    /// an unmappable address is not a structural error.
    /// </summary>
    public bool TryRvaToOffset(uint rva, out long offset)
    {
        offset = 0;
        if (rva == 0)
        {
            return false;
        }

        // The header region is mapped one-to-one from the file start.
        if (rva < SizeOfHeaders && rva < FileLength)
        {
            offset = rva;
            return true;
        }

        foreach (var section in Sections)
        {
            if (rva < section.VirtualAddress)
            {
                continue;
            }

            var delta = (long)rva - section.VirtualAddress;
            if (delta >= section.VirtualExtent)
            {
                continue;
            }

            if (delta >= section.SizeOfRawData)
            {
                // Inside the zero-filled tail of the section: no file bytes back this address.
                return false;
            }

            var candidate = (long)section.PointerToRawData + delta;
            if (candidate < 0 || candidate >= FileLength)
            {
                return false;
            }

            offset = candidate;
            return true;
        }

        return false;
    }
}

/// <summary>Reads the PE header chain without throwing on malformed input.</summary>
internal static class PeLayoutReader
{
    public static PeLayout Read(IRandomAccessSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        var length = source.Length;

        Span<byte> dos = stackalloc byte[PeConstants.DosHeaderLength];
        var read = SourceRead.ReadAtMost(source, 0, dos);
        if (read < 2 || BinaryPrimitives.ReadUInt16LittleEndian(dos) != PeConstants.DosSignature)
        {
            return new PeLayout { FileLength = length };
        }

        if (read < PeConstants.DosHeaderLength)
        {
            // A partial DOS header proves the signature but not the header layout.
            return new PeLayout { FileLength = length, HasDosSignature = true };
        }

        var lfanew = BinaryPrimitives.ReadUInt32LittleEndian(dos[PeConstants.ELfanewOffset..]);
        var signatureOffset = (long)lfanew;

        // The signature must sit after the DOS header and inside the file; anything else is a DOS
        // executable (or a corrupt field), which the caller handles as a degraded image. A legacy
        // 16-bit header is recognised only so the note can name it; its layout is not parsed.
        if (signatureOffset < PeConstants.DosHeaderLength
            || signatureOffset > length - 4
            || !IsPeSignature(source, signatureOffset))
        {
            return new PeLayout
            {
                FileLength = length,
                HasDosSignature = true,
                HasDosHeader = true,
                ELfanew = lfanew,
                LegacySignature = signatureOffset >= PeConstants.DosHeaderLength
                    && signatureOffset <= length - 2
                    ? PeLegacyHeader.Read(source, signatureOffset)
                    : string.Empty,
            };
        }

        var coffOffset = signatureOffset + 4;
        if (coffOffset > length - PeConstants.CoffHeaderLength)
        {
            return new PeLayout
            {
                FileLength = length,
                HasDosSignature = true,
                HasDosHeader = true,
                HasPeSignature = true,
                ELfanew = lfanew,
                SignatureOffset = signatureOffset,
                CoffOffset = coffOffset,
            };
        }

        Span<byte> coff = stackalloc byte[PeConstants.CoffHeaderLength];
        _ = SourceRead.ReadAtMost(source, coffOffset, coff);

        var machine = BinaryPrimitives.ReadUInt16LittleEndian(coff);
        var sectionCount = BinaryPrimitives.ReadUInt16LittleEndian(coff[2..]);
        var optionalSize = BinaryPrimitives.ReadUInt16LittleEndian(coff[16..]);

        var optionalOffset = coffOffset + PeConstants.CoffHeaderLength;
        var optionalEnd = Math.Min(length, optionalOffset + optionalSize);

        // The optional header is read as one block including its directory array. 0x70 bytes is the
        // documented PE32+ fixed size; the 16 directory entries follow it, and reading them relative
        // to the same buffer keeps every directory offset honest. A shorter declared size simply
        // leaves the tail unreachable.
        Span<byte> optional = stackalloc byte[PeConstants.OptionalHeaderMaxLength];
        var optionalRead = optionalSize == 0 ? 0 : SourceRead.ReadAtMost(source, optionalOffset, optional);
        optionalRead = Math.Min(optionalRead, optionalSize);
        var optionalSpan = optional[..optionalRead];

        var magic = TryField(optionalSpan, 0, 2, out var magicRaw)
            ? BinaryPrimitives.ReadUInt16LittleEndian(magicRaw)
            : (ushort)0;

        var fixedLength = magic switch
        {
            PeConstants.OptionalMagicPe32 => PeConstants.OptionalHeader32Length,
            PeConstants.OptionalMagicPe32Plus => PeConstants.OptionalHeader64Length,
            _ => 0,
        };

        // The directory array starts after the fixed part and only extends as far as the declared
        // optional-header size. Reading past it would invent bytes the loader never sees.
        var directoryStart = optionalOffset + fixedLength;
        var directoryRoom = Math.Max(0, optionalEnd - directoryStart);
        var numberOfRvaAndSizes = fixedLength != 0
            && TryField(optionalSpan, fixedLength - 4, 4, out var countRaw)
                ? BinaryPrimitives.ReadUInt32LittleEndian(countRaw)
                : 0u;

        var directories = new List<PeDataDirectory>();
        if (fixedLength != 0 && directoryRoom >= PeConstants.DataDirectoryEntryLength)
        {
            var room = directoryRoom / PeConstants.DataDirectoryEntryLength;
            var count = (int)Math.Min(Math.Min(numberOfRvaAndSizes, (uint)room), 16);
            for (var index = 0; index < count; index++)
            {
                var relative = fixedLength + (index * PeConstants.DataDirectoryEntryLength);
                if (!TryField(optionalSpan, relative, PeConstants.DataDirectoryEntryLength, out var entry))
                {
                    break;
                }

                directories.Add(new PeDataDirectory(
                    index,
                    optionalOffset + relative,
                    BinaryPrimitives.ReadUInt32LittleEndian(entry),
                    BinaryPrimitives.ReadUInt32LittleEndian(entry[4..])));
            }
        }

        // The section table follows the declared optional header. When SizeOfOptionalHeader is
        // smaller than the structure it claims to hold, the fixed part still wins so the table is
        // not read at a shifted offset.
        var sectionTableStart = Math.Min(Math.Max(optionalEnd, optionalOffset + fixedLength), length);
        var is32Bit = magic != PeConstants.OptionalMagicPe32Plus;

        return new PeLayout
        {
            FileLength = length,
            HasDosSignature = true,
            HasDosHeader = true,
            HasPeSignature = true,
            ELfanew = lfanew,
            SignatureOffset = signatureOffset,
            CoffOffset = coffOffset,
            Machine = machine,
            NumberOfSections = sectionCount,
            TimeDateStamp = BinaryPrimitives.ReadUInt32LittleEndian(coff[4..]),
            PointerToSymbolTable = BinaryPrimitives.ReadUInt32LittleEndian(coff[8..]),
            NumberOfSymbols = BinaryPrimitives.ReadUInt32LittleEndian(coff[12..]),
            SizeOfOptionalHeader = optionalSize,
            Characteristics = BinaryPrimitives.ReadUInt16LittleEndian(coff[18..]),
            OptionalOffset = optionalOffset,
            OptionalMagic = magic,
            OptionalFixedLength = fixedLength,
            OptionalEnd = optionalEnd,
            DirectoryStart = directoryStart,
            DirectoryCount = directories.Count,
            NumberOfRvaAndSizes = numberOfRvaAndSizes,
            SectionTableStart = sectionTableStart,
            AddressOfEntryPoint = ReadUInt32(optionalSpan, 0x10),
            ImageBase = is32Bit ? ReadUInt32(optionalSpan, 0x1C) : ReadUInt64(optionalSpan, 0x18),
            SectionAlignment = ReadUInt32(optionalSpan, 0x20),
            FileAlignment = ReadUInt32(optionalSpan, 0x24),
            SizeOfImage = ReadUInt32(optionalSpan, 0x38),
            SizeOfHeaders = ReadUInt32(optionalSpan, 0x3C),
            CheckSum = ReadUInt32(optionalSpan, 0x40),
            Subsystem = (ushort)ReadUInt16(optionalSpan, 0x44),
            DllCharacteristics = ReadUInt16(optionalSpan, 0x46),
            Sections = ReadSectionHeaders(source, sectionTableStart, sectionCount),
            Directories = directories,
        };
    }

    internal static bool TryField(
        ReadOnlySpan<byte> buffer,
        int offset,
        int size,
        out ReadOnlySpan<byte> value)
    {
        if (offset < 0 || size < 0 || offset > buffer.Length - size)
        {
            value = default;
            return false;
        }

        value = buffer.Slice(offset, size);
        return true;
    }

    internal static uint ReadUInt32(ReadOnlySpan<byte> buffer, int offset) =>
        TryField(buffer, offset, 4, out var raw) ? BinaryPrimitives.ReadUInt32LittleEndian(raw) : 0;

    internal static ushort ReadUInt16(ReadOnlySpan<byte> buffer, int offset) =>
        TryField(buffer, offset, 2, out var raw) ? BinaryPrimitives.ReadUInt16LittleEndian(raw) : (ushort)0;

    private static ulong ReadUInt64(ReadOnlySpan<byte> buffer, int offset) =>
        TryField(buffer, offset, 8, out var raw) ? BinaryPrimitives.ReadUInt64LittleEndian(raw) : 0;

    private static IReadOnlyList<PeSectionHeader> ReadSectionHeaders(
        IRandomAccessSource source,
        long tableStart,
        ushort declared)
    {
        if (tableStart < 0 || tableStart > source.Length)
        {
            return [];
        }

        // Reading stops at whichever runs out first: the declared count or the bytes that are there.
        // That is a truncated file, never a display cap.
        var room = (source.Length - tableStart) / PeConstants.SectionHeaderLength;
        var count = (int)Math.Min(declared, room);
        if (count == 0)
        {
            return [];
        }

        var sections = new List<PeSectionHeader>(count);
        Span<byte> buffer = stackalloc byte[PeConstants.SectionHeaderLength];
        for (var index = 0; index < count; index++)
        {
            var offset = tableStart + (index * PeConstants.SectionHeaderLength);
            if (SourceRead.ReadAtMost(source, offset, buffer) < buffer.Length)
            {
                break;
            }

            sections.Add(new PeSectionHeader(
                index,
                offset,
                PeFormatting.FormatSectionName(buffer[..8]),
                BinaryPrimitives.ReadUInt32LittleEndian(buffer[8..]),
                BinaryPrimitives.ReadUInt32LittleEndian(buffer[12..]),
                BinaryPrimitives.ReadUInt32LittleEndian(buffer[16..]),
                BinaryPrimitives.ReadUInt32LittleEndian(buffer[20..]),
                BinaryPrimitives.ReadUInt32LittleEndian(buffer[24..]),
                BinaryPrimitives.ReadUInt32LittleEndian(buffer[28..]),
                BinaryPrimitives.ReadUInt16LittleEndian(buffer[32..]),
                BinaryPrimitives.ReadUInt16LittleEndian(buffer[34..]),
                BinaryPrimitives.ReadUInt32LittleEndian(buffer[36..])));
        }

        return sections;
    }

    private static bool IsPeSignature(IRandomAccessSource source, long offset)
    {
        Span<byte> signature = stackalloc byte[4];
        return SourceRead.ReadAtMost(source, offset, signature) == 4
            && signature[0] == (byte)'P'
            && signature[1] == (byte)'E'
            && signature[2] == 0
            && signature[3] == 0;
    }
}

/// <summary>
/// Recognises the 16-bit executable headers that a DOS image can point at instead of <c>PE\0\0</c>.
/// Only the two-character signature is read: the NE/LE/LX structure itself is out of scope, so it
/// stays opaque bytes marked with the header name.
/// </summary>
internal static class PeLegacyHeader
{
    public static string Read(IRandomAccessSource source, long offset)
    {
        Span<byte> signature = stackalloc byte[2];
        if (SourceRead.ReadAtMost(source, offset, signature) < 2)
        {
            return string.Empty;
        }

        return signature[0] switch
        {
            (byte)'N' when signature[1] == (byte)'E' => "NE",
            (byte)'L' when signature[1] == (byte)'E' => "LE",
            (byte)'L' when signature[1] == (byte)'X' => "LX",
            _ => string.Empty,
        };
    }

    public static string DisplayName(string signature) => signature switch
    {
        "NE" => "New Executable (16-bit)",
        "LE" => "Linear Executable",
        "LX" => "Linear Executable (OS/2)",
        _ => string.Empty,
    };
}

/// <summary>Display helpers shared by the PE tree builder and node parser.</summary>
internal static class PeFormatting
{    /// <summary>
     /// Section names are eight bytes of ASCII padded with NUL. The terminator is dropped; a name that
     /// fills all eight bytes has none. Non-printable bytes become <c>.</c> so the tree stays readable.
     /// </summary>
    public static string FormatSectionName(ReadOnlySpan<byte> raw)
    {
        var end = raw.IndexOf((byte)0);
        var slice = end < 0 ? raw : raw[..end];
        if (slice.IsEmpty)
        {
            return "<unnamed>";
        }

        var copy = slice.ToArray();
        return string.Create(copy.Length, copy, static (destination, bytes) =>
        {
            for (var index = 0; index < bytes.Length; index++)
            {
                var value = bytes[index];
                destination[index] = value is >= 0x20 and <= 0x7E ? (char)value : '.';
            }
        });
    }

    /// <summary>UTC timestamp at second precision; the PE field is seconds since the Unix epoch.</summary>
    public static string FormatUnixTime(uint seconds)
    {
        // The field is unsigned, so values past 2106 still format instead of throwing.
        var value = DateTimeOffset.FromUnixTimeSeconds(seconds);
        return value.ToString("yyyy-MM-dd HH:mm:ss 'UTC'", CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Resource language identifier: the raw LCID, its primary-language word, and the documented
    /// language tag when the value is one Microsoft lists (Language Identifier Constants and
    /// Strings). Unknown identifiers keep the raw value, which is always the authoritative one.
    /// </summary>
    public static string FormatLanguage(uint id)
    {
        // The raw LCID stays first: it is the only authoritative value. The tag is the documented
        // name for that constant, shown inline like every other decoded enum.
        var low = id & 0xFFFF;
        return LanguageTags.TryGetValue(low, out var tag)
            ? string.Create(CultureInfo.InvariantCulture, $"{low} (LCID 0x{low:X4} {tag})")
            : string.Create(CultureInfo.InvariantCulture, $"{low} (LCID 0x{low:X4})");
    }

    /// <summary>
    /// Language identifiers that appear in real resource sections, from the Windows Language
    /// Identifier Constants. The list is deliberately short: an unlisted LCID keeps its raw value.
    /// </summary>
    private static readonly FrozenDictionary<uint, string> LanguageTags = new Dictionary<uint, string>
    {
        [0x0000] = "Language Neutral",
        [0x0401] = "Arabic (Saudi Arabia)",
        [0x0404] = "Chinese (Traditional)",
        [0x0405] = "Czech",
        [0x0406] = "Danish",
        [0x0407] = "German (Germany)",
        [0x0408] = "Greek",
        [0x0409] = "English (United States)",
        [0x040A] = "Spanish (Traditional Sort)",
        [0x040B] = "Finnish",
        [0x040C] = "French (France)",
        [0x040D] = "Hebrew",
        [0x040E] = "Hungarian",
        [0x040F] = "Icelandic",
        [0x0410] = "Italian (Italy)",
        [0x0411] = "Japanese",
        [0x0412] = "Korean",
        [0x0413] = "Dutch (Netherlands)",
        [0x0414] = "Norwegian (Bokmal)",
        [0x0415] = "Polish",
        [0x0416] = "Portuguese (Brazil)",
        [0x0418] = "Romanian",
        [0x0419] = "Russian",
        [0x041A] = "Croatian",
        [0x041B] = "Slovak",
        [0x041D] = "Swedish",
        [0x041E] = "Thai",
        [0x041F] = "Turkish",
        [0x0421] = "Indonesian",
        [0x0422] = "Ukrainian",
        [0x0424] = "Slovenian",
        [0x0425] = "Estonian",
        [0x0426] = "Latvian",
        [0x0427] = "Lithuanian",
        [0x0429] = "Persian",
        [0x042A] = "Vietnamese",
        [0x042D] = "Basque",
        [0x042F] = "Macedonian",
        [0x0436] = "Afrikaans",
        [0x0438] = "Faroese",
        [0x0439] = "Hindi",
        [0x043E] = "Malay (Malaysia)",
        [0x0441] = "Swahili",
        [0x0444] = "Tatar",
        [0x0445] = "Bengali (India)",
        [0x0446] = "Punjabi",
        [0x0447] = "Gujarati",
        [0x0449] = "Tamil",
        [0x044A] = "Telugu",
        [0x044B] = "Kannada",
        [0x044E] = "Marathi",
        [0x0450] = "Mongolian (Cyrillic)",
        [0x0456] = "Galician",
        [0x0457] = "Konkani",
        [0x045A] = "Syriac",
        [0x0461] = "Nepali",
        [0x0465] = "Divehi",
        [0x0804] = "Chinese (Simplified)",
        [0x0807] = "German (Switzerland)",
        [0x0809] = "English (United Kingdom)",
        [0x080A] = "Spanish (Mexico)",
        [0x080C] = "French (Belgium)",
        [0x0810] = "Italian (Switzerland)",
        [0x0813] = "Dutch (Belgium)",
        [0x0814] = "Norwegian (Nynorsk)",
        [0x0816] = "Portuguese (Portugal)",
        [0x0C04] = "Chinese (Hong Kong SAR)",
        [0x0C07] = "German (Austria)",
        [0x0C09] = "English (Australia)",
        [0x0C0A] = "Spanish (Modern Sort)",
        [0x0C0C] = "French (Canada)",
        [0x1004] = "Chinese (Singapore)",
        [0x1007] = "German (Luxembourg)",
        [0x1009] = "English (Canada)",
        [0x100C] = "French (Switzerland)",
        [0x1404] = "Chinese (Macao SAR)",
        [0x1407] = "German (Liechtenstein)",
        [0x1409] = "English (New Zealand)",
        [0x140C] = "French (Luxembourg)",
        [0x1809] = "English (Ireland)",
        [0x2009] = "English (Jamaica)",
        [0x2809] = "English (Belize)",
        [0x2C09] = "English (Trinidad and Tobago)",
        [0x3009] = "English (Zimbabwe)",
        [0x3409] = "English (Philippines)",
        [0x4009] = "English (India)",
        [0x4409] = "English (Malaysia)",
        [0x4809] = "English (Singapore)",
    }.ToFrozenDictionary();

    /// <summary>Indirect resource string: a WORD length followed by that many UTF-16LE units.</summary>
    public static string ReadResourceString(
        IRandomAccessSource source,
        long offset,
        long limit,
        int maxStringBytes,
        out bool readable,
        out long byteLength)
    {
        readable = false;
        byteLength = 0;
        if (offset < 0 || offset > limit - 2)
        {
            return string.Empty;
        }

        Span<byte> lengthBytes = stackalloc byte[2];
        if (SourceRead.ReadAtMost(source, offset, lengthBytes) < 2)
        {
            return string.Empty;
        }

        var characters = BinaryPrimitives.ReadUInt16LittleEndian(lengthBytes);
        var declared = (long)characters * 2;
        var available = Math.Min(declared, limit - (offset + 2));
        byteLength = available;

        // The parse limit bounds one string read; the declared length is still reported above.
        var take = (int)Math.Min(available, Math.Max(2, maxStringBytes));
        take -= take % 2;
        if (take <= 0)
        {
            readable = true;
            return string.Empty;
        }

        var buffer = new byte[take];
        if (SourceRead.ReadAtMost(source, offset + 2, buffer) < take)
        {
            return string.Empty;
        }

        readable = true;
        return TextDecoding.Display(buffer, TextEncodings.StrictUtf16Le);
    }
}
