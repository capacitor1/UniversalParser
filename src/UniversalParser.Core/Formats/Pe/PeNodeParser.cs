using System.Buffers.Binary;
using System.Globalization;
using UniversalParser.Core.Binary;
using UniversalParser.Core.Model;
using UniversalParser.Core.Parsing;

namespace UniversalParser.Core.Formats.Pe;

/// <summary>
/// Re-reads one PE node on demand. Every field comes straight from its documented offset in the
/// header the range covers; derived values are limited to lengths, RVA-to-file-offset conversion and
/// flag decoding, so nothing here guesses about code or data.
/// </summary>
internal static class PeNodeParser
{
    public static NodeParseResult Parse(ParseContext context, FormatNode node)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(node);

        var stableId = node.StableId ?? string.Empty;
        if (stableId == "pe:dos")
        {
            return ParseDosHeader(context, node);
        }

        if (stableId == "pe:stub")
        {
            return ParseDosStub(context, node);
        }

        if (stableId == "pe:signature")
        {
            return ParseSignature(node);
        }

        if (stableId == "pe:coff")
        {
            return ParseCoffHeader(context, node);
        }

        if (stableId == "pe:optional")
        {
            return ParseOptionalHeader(context, node);
        }

        if (TryGetIndex(stableId, "pe:dir:", out var directoryIndex))
        {
            return ParseDataDirectory(context, node, directoryIndex);
        }

        if (TryGetIndex(stableId, "pe:section-header:", out var sectionHeaderIndex))
        {
            return ParseSectionHeader(context, node, sectionHeaderIndex);
        }

        if (TryGetIndex(stableId, "pe:section:", out var sectionIndex))
        {
            return ParseSectionData(context, node, sectionIndex);
        }

        if (TryGetValue(stableId, PeResources.DirectoryPrefix, out var directoryOffset))
        {
            return ParseResourceDirectory(context, node, directoryOffset);
        }

        if (TryGetValue(stableId, PeResources.StringPrefix, out var stringOffset))
        {
            return ParseResourceString(context, node, stringOffset);
        }

        if (TryGetValue(stableId, PeResources.DataEntryPrefix, out var entryOffset))
        {
            return ParseResourceDataEntry(context, node, entryOffset);
        }

        if (IsRootStableId(stableId))
        {
            return ParseRoot(context, node);
        }

        return ParseSynthetic(context, node);
    }

    private static bool IsRootStableId(string stableId) =>
        stableId.StartsWith(PeDocumentParser.RootStableIdPrefix, StringComparison.Ordinal);

    private static NodeParseResult ParseRoot(ParseContext context, FormatNode node)
    {
        var layout = PeLayoutReader.Read(context.Source);
        var title = PeDocumentParser.ParseRootTitle(node.StableId);
        var fields = context.CreateFieldList();
        fields.Derived("<FileSize>", node.Range.Length, node.Range);

        if (!layout.HasPeSignature)
        {
            fields.Derived("<PeSignature>", "no", node.Range);
            if (layout.HasDosHeader)
            {
                fields.Derived("e_lfanew", layout.ELfanew, new SourceRange(PeConstants.ELfanewOffset, 4));
            }

            fields.Derived("<SectionCount>", 0, node.Range);
            return Result(node, fields, title);
        }

        fields.Derived("<Machine>", PeConstants.FormatMachine(layout.Machine), node.Range);
        fields.Derived("<ByteOrder>", "little-endian", node.Range);
        fields.Derived("<OptionalHeaderFormat>", layout.OptionalMagic switch
        {
            PeConstants.OptionalMagicPe32 => "PE32",
            PeConstants.OptionalMagicPe32Plus => "PE32+",
            PeConstants.OptionalMagicRom => "PE32 ROM image",
            _ => string.Create(CultureInfo.InvariantCulture, $"unknown (0x{layout.OptionalMagic:X4})"),
        }, node.Range);
        fields.Derived("<SectionCount>", layout.Sections.Count, node.Range);
        fields.Derived("<DataDirectoryCount>", layout.DirectoryCount, node.Range);
        fields.Derived("<TimeDateStamp>", PeFormatting.FormatUnixTime(layout.TimeDateStamp), node.Range);

        if (layout.AddressOfEntryPoint != 0)
        {
            fields.Derived("AddressOfEntryPoint", layout.AddressOfEntryPoint, node.Range);
            if (layout.TryRvaToOffset(layout.AddressOfEntryPoint, out var entryOffset))
            {
                fields.Derived("<EntryPointFileOffset>", entryOffset, node.Range);
            }
        }

        if (layout.OptionalFixedLength != 0)
        {
            fields.Derived("<ImageBase>", layout.ImageBase, node.Range);
            fields.Derived("<Subsystem>", PeConstants.FormatSubsystem(layout.Subsystem), node.Range);
            fields.Derived("<IsDll>", (layout.Characteristics & 0x2000) != 0 ? "yes" : "no", node.Range);
        }

        var rsrc = node.Children.FirstOrDefault(static child => child.Kind == NodeKind.Container);
        if (rsrc is not null)
        {
            fields.Derived("<ResourceSection>", rsrc.Name, rsrc.Range);
        }

        return Result(node, fields, title);
    }

    private static NodeParseResult ParseDosHeader(ParseContext context, FormatNode node)
    {
        var fields = context.CreateFieldList();
        var reader = new SourceReader(context.Source, node.Range.Offset, node.Range.Length);

        if (reader.Remaining < PeConstants.DosHeaderLength)
        {
            fields.Warning(
                DiagnosticCodes.TruncatedHeader,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"The DOS header needs {PeConstants.DosHeaderLength} bytes but only {reader.Remaining} are available."),
                node.Range);
            if (reader.Remaining >= 2)
            {
                var partialMagic = reader.ReadUInt16();
                fields.RawHex("e_magic", partialMagic, 4, new SourceRange(node.Range.Offset, 2));
            }

            return Result(node, fields);
        }

        var start = node.Range.Offset;
        var magic = ReadUInt16(context.Source, start, out _);
        fields.RawHex("e_magic", magic, 4, new SourceRange(start, 2));
        fields.Raw("e_cblp", ReadUInt16(context.Source, start + 0x02, out _), new SourceRange(start + 0x02, 2));
        fields.Raw("e_cp", ReadUInt16(context.Source, start + 0x04, out _), new SourceRange(start + 0x04, 2));
        fields.Raw("e_crlc", ReadUInt16(context.Source, start + 0x06, out _), new SourceRange(start + 0x06, 2));
        fields.Raw("e_cparhdr", ReadUInt16(context.Source, start + 0x08, out _), new SourceRange(start + 0x08, 2));
        fields.Raw("e_minalloc", ReadUInt16(context.Source, start + 0x0A, out _), new SourceRange(start + 0x0A, 2));
        fields.Raw("e_maxalloc", ReadUInt16(context.Source, start + 0x0C, out _), new SourceRange(start + 0x0C, 2));
        fields.Raw("e_ss", ReadUInt16(context.Source, start + 0x0E, out _), new SourceRange(start + 0x0E, 2));
        fields.Raw("e_sp", ReadUInt16(context.Source, start + 0x10, out _), new SourceRange(start + 0x10, 2));
        fields.Raw("e_csum", ReadUInt16(context.Source, start + 0x12, out _), new SourceRange(start + 0x12, 2));
        fields.Raw("e_ip", ReadUInt16(context.Source, start + 0x14, out _), new SourceRange(start + 0x14, 2));
        fields.Raw("e_cs", ReadUInt16(context.Source, start + 0x16, out _), new SourceRange(start + 0x16, 2));
        fields.Raw("e_lfarlc", ReadUInt16(context.Source, start + 0x18, out _), new SourceRange(start + 0x18, 2));
        fields.Raw("e_ovno", ReadUInt16(context.Source, start + 0x1A, out _), new SourceRange(start + 0x1A, 2));

        for (var index = 0; index < 4; index++)
        {
            fields.Raw(
                string.Create(CultureInfo.InvariantCulture, $"e_res[{index}]"),
                ReadUInt16(context.Source, start + 0x1C + (index * 2), out _),
                new SourceRange(start + 0x1C + (index * 2), 2));
        }

        fields.Raw("e_oemid", ReadUInt16(context.Source, start + 0x24, out _), new SourceRange(start + 0x24, 2));
        fields.Raw("e_oeminfo", ReadUInt16(context.Source, start + 0x26, out _), new SourceRange(start + 0x26, 2));

        for (var index = 0; index < 10; index++)
        {
            fields.Raw(
                string.Create(CultureInfo.InvariantCulture, $"e_res2[{index}]"),
                ReadUInt16(context.Source, start + 0x28 + (index * 2), out _),
                new SourceRange(start + 0x28 + (index * 2), 2));
        }

        var lfanew = ReadUInt32(context.Source, start + PeConstants.ELfanewOffset, out _);
        fields.Raw("e_lfanew", lfanew, new SourceRange(start + PeConstants.ELfanewOffset, 4));
        fields.Derived("<DosHeaderLength>", PeConstants.DosHeaderLength, node.Range);
        return Result(node, fields, "DosHeader 'MZ'");
    }

    private static NodeParseResult ParseDosStub(ParseContext context, FormatNode node)
    {
        var fields = context.CreateFieldList();
        fields.Derived("<StubLength>", node.Range.Length, node.Range);

        // The Rich header is an undocumented MSVC artifact; only its presence is noted, never decoded.
        if (node.Range.Length >= 8)
        {
            var limit = (int)Math.Min(node.Range.Length, 4096);
            var buffer = new byte[limit];
            if (SourceRead.ReadAtMost(context.Source, node.Range.Offset, buffer) > 0)
            {
                var rich = buffer.AsSpan().IndexOf("Rich"u8);
                if (rich >= 0)
                {
                    fields.Derived("<RichHeaderOffset>", node.Range.Offset + rich, new SourceRange(node.Range.Offset + rich, 4));
                }
            }
        }

        return Result(node, fields);
    }

    private static NodeParseResult ParseSignature(FormatNode node) =>
        new(
            node.Name,
            node.Range,
            node.Range,
            [Field.Derived("<SignatureLength>", "4", node.Range)],
            []);

    private static NodeParseResult ParseCoffHeader(ParseContext context, FormatNode node)
    {
        var fields = context.CreateFieldList();
        if (node.Range.Length < PeConstants.CoffHeaderLength)
        {
            fields.Warning(DiagnosticCodes.TruncatedHeader, "The COFF header is truncated.", node.Range);
            return Result(node, fields);
        }

        var start = node.Range.Offset;
        var machine = ReadUInt16(context.Source, start, out _);
        fields.Raw("Machine", string.Create(CultureInfo.InvariantCulture, $"0x{machine:X4} ({PeConstants.FormatMachine(machine)})"), new SourceRange(start, 2));
        fields.Raw("NumberOfSections", ReadUInt16(context.Source, start + 2, out _), new SourceRange(start + 2, 2));
        fields.Raw("TimeDateStamp", ReadUInt32(context.Source, start + 4, out _), new SourceRange(start + 4, 4));
        fields.Derived("<TimeDateStamp>", PeFormatting.FormatUnixTime(ReadUInt32(context.Source, start + 4, out _)), new SourceRange(start + 4, 4));
        fields.Raw("PointerToSymbolTable", ReadUInt32(context.Source, start + 8, out _), new SourceRange(start + 8, 4));
        fields.Raw("NumberOfSymbols", ReadUInt32(context.Source, start + 12, out _), new SourceRange(start + 12, 4));
        fields.Raw("SizeOfOptionalHeader", ReadUInt16(context.Source, start + 16, out _), new SourceRange(start + 16, 2));
        var characteristics = ReadUInt16(context.Source, start + 18, out _);
        fields.Raw("Characteristics", PeConstants.FormatFileCharacteristics(characteristics), new SourceRange(start + 18, 2));
        return Result(node, fields);
    }

    private static NodeParseResult ParseOptionalHeader(ParseContext context, FormatNode node)
    {
        var fields = context.CreateFieldList();
        if (node.Range.Length < 2)
        {
            fields.Warning(DiagnosticCodes.TruncatedHeader, "The optional header is truncated.", node.Range);
            return Result(node, fields);
        }

        var start = node.Range.Offset;
        var magic = ReadUInt16(context.Source, start, out _);
        fields.RawHex("Magic", magic, 4, new SourceRange(start, 2));

        var is32 = magic == PeConstants.OptionalMagicPe32;
        var is64 = magic == PeConstants.OptionalMagicPe32Plus;
        if (!is32 && !is64)
        {
            fields.Derived("<OptionalHeaderFormat>", "unknown", node.Range);
            fields.Note("The optional header magic is not 0x10B (PE32) or 0x20B (PE32+).", node.Range, DiagnosticCodes.InvalidSignature);
            fields.Derived("<OptionalHeaderLength>", node.Range.Length, node.Range);
            return Result(node, fields);
        }

        var required = is32 ? PeConstants.OptionalHeader32Length : PeConstants.OptionalHeader64Length;
        if (node.Range.Length < required)
        {
            fields.Warning(
                DiagnosticCodes.TruncatedHeader,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"{required} bytes are required for this optional header but only {node.Range.Length} are present."),
                node.Range);
            return Result(node, fields);
        }

        fields.Derived("<OptionalHeaderFormat>", is32 ? "PE32" : "PE32+", node.Range);
        fields.Raw("MajorLinkerVersion", ReadByte(context.Source, start + 0x02), new SourceRange(start + 0x02, 1));
        fields.Raw("MinorLinkerVersion", ReadByte(context.Source, start + 0x03), new SourceRange(start + 0x03, 1));
        fields.Raw("SizeOfCode", ReadUInt32(context.Source, start + 0x04, out _), new SourceRange(start + 0x04, 4));
        fields.Raw("SizeOfInitializedData", ReadUInt32(context.Source, start + 0x08, out _), new SourceRange(start + 0x08, 4));
        fields.Raw("SizeOfUninitializedData", ReadUInt32(context.Source, start + 0x0C, out _), new SourceRange(start + 0x0C, 4));
        var entryPoint = ReadUInt32(context.Source, start + 0x10, out _);
        fields.Raw("AddressOfEntryPoint", entryPoint, new SourceRange(start + 0x10, 4));
        fields.Raw("BaseOfCode", ReadUInt32(context.Source, start + 0x14, out _), new SourceRange(start + 0x14, 4));

        ulong imageBase;
        if (is32)
        {
            fields.Raw("BaseOfData", ReadUInt32(context.Source, start + 0x18, out _), new SourceRange(start + 0x18, 4));
            imageBase = ReadUInt32(context.Source, start + 0x1C, out _);
            fields.Raw("ImageBase", imageBase, new SourceRange(start + 0x1C, 4));
        }
        else
        {
            imageBase = ReadUInt64(context.Source, start + 0x18, out _);
            fields.Raw("ImageBase", imageBase, new SourceRange(start + 0x18, 8));
        }

        fields.Raw("SectionAlignment", ReadUInt32(context.Source, start + 0x20, out _), new SourceRange(start + 0x20, 4));
        fields.Raw("FileAlignment", ReadUInt32(context.Source, start + 0x24, out _), new SourceRange(start + 0x24, 4));
        fields.Raw("MajorOperatingSystemVersion", ReadUInt16(context.Source, start + 0x28, out _), new SourceRange(start + 0x28, 2));
        fields.Raw("MinorOperatingSystemVersion", ReadUInt16(context.Source, start + 0x2A, out _), new SourceRange(start + 0x2A, 2));
        fields.Raw("MajorImageVersion", ReadUInt16(context.Source, start + 0x2C, out _), new SourceRange(start + 0x2C, 2));
        fields.Raw("MinorImageVersion", ReadUInt16(context.Source, start + 0x2E, out _), new SourceRange(start + 0x2E, 2));
        fields.Raw("MajorSubsystemVersion", ReadUInt16(context.Source, start + 0x30, out _), new SourceRange(start + 0x30, 2));
        fields.Raw("MinorSubsystemVersion", ReadUInt16(context.Source, start + 0x32, out _), new SourceRange(start + 0x32, 2));
        fields.Raw("Win32VersionValue", ReadUInt32(context.Source, start + 0x34, out _), new SourceRange(start + 0x34, 4));
        fields.Raw("SizeOfImage", ReadUInt32(context.Source, start + 0x38, out _), new SourceRange(start + 0x38, 4));
        fields.Raw("SizeOfHeaders", ReadUInt32(context.Source, start + 0x3C, out _), new SourceRange(start + 0x3C, 4));
        fields.RawHex("CheckSum", ReadUInt32(context.Source, start + 0x40, out _), 8, new SourceRange(start + 0x40, 4));
        var subsystem = ReadUInt16(context.Source, start + 0x44, out _);
        fields.Raw(
            "Subsystem",
            string.Create(CultureInfo.InvariantCulture, $"{subsystem} ({PeConstants.FormatSubsystem(subsystem)})"),
            new SourceRange(start + 0x44, 2));
        var dllCharacteristics = ReadUInt16(context.Source, start + 0x46, out _);
        fields.Raw("DllCharacteristics", PeConstants.FormatDllCharacteristics(dllCharacteristics), new SourceRange(start + 0x46, 2));

        if (is32)
        {
            fields.Raw("SizeOfStackReserve", ReadUInt32(context.Source, start + 0x48, out _), new SourceRange(start + 0x48, 4));
            fields.Raw("SizeOfStackCommit", ReadUInt32(context.Source, start + 0x4C, out _), new SourceRange(start + 0x4C, 4));
            fields.Raw("SizeOfHeapReserve", ReadUInt32(context.Source, start + 0x50, out _), new SourceRange(start + 0x50, 4));
            fields.Raw("SizeOfHeapCommit", ReadUInt32(context.Source, start + 0x54, out _), new SourceRange(start + 0x54, 4));
            fields.Raw("LoaderFlags", ReadUInt32(context.Source, start + 0x58, out _), new SourceRange(start + 0x58, 4));
            fields.Raw("NumberOfRvaAndSizes", ReadUInt32(context.Source, start + 0x5C, out _), new SourceRange(start + 0x5C, 4));
        }
        else
        {
            fields.Raw("SizeOfStackReserve", ReadUInt64(context.Source, start + 0x48, out _), new SourceRange(start + 0x48, 8));
            fields.Raw("SizeOfStackCommit", ReadUInt64(context.Source, start + 0x50, out _), new SourceRange(start + 0x50, 8));
            fields.Raw("SizeOfHeapReserve", ReadUInt64(context.Source, start + 0x58, out _), new SourceRange(start + 0x58, 8));
            fields.Raw("SizeOfHeapCommit", ReadUInt64(context.Source, start + 0x60, out _), new SourceRange(start + 0x60, 8));
            fields.Raw("LoaderFlags", ReadUInt32(context.Source, start + 0x68, out _), new SourceRange(start + 0x68, 4));
            fields.Raw("NumberOfRvaAndSizes", ReadUInt32(context.Source, start + 0x6C, out _), new SourceRange(start + 0x6C, 4));
        }

        fields.Derived("<OptionalHeaderLength>", required, node.Range);

        if (entryPoint != 0)
        {
            var layout = PeLayoutReader.Read(context.Source);
            if (layout.TryRvaToOffset(entryPoint, out var offset))
            {
                fields.Derived("<EntryPointFileOffset>", offset, node.Range);
            }
        }

        return Result(node, fields);
    }

    private static NodeParseResult ParseDataDirectory(ParseContext context, FormatNode node, int index)
    {
        var fields = context.CreateFieldList();
        if (node.Range.Length < PeConstants.DataDirectoryEntryLength)
        {
            fields.Warning(DiagnosticCodes.TruncatedHeader, "The data-directory entry is truncated.", node.Range);
            return Result(node, fields);
        }

        var start = node.Range.Offset;
        var rva = ReadUInt32(context.Source, start, out _);
        var size = ReadUInt32(context.Source, start + 4, out _);
        fields.Raw("VirtualAddress", rva, new SourceRange(start, 4));
        fields.Raw("Size", size, new SourceRange(start + 4, 4));

        if (rva == 0)
        {
            fields.Derived("<Present>", "no", node.Range);
            return Result(node, fields);
        }

        fields.Derived("<Present>", "yes", node.Range);

        if (PeConstants.IsFileOffsetDirectory(index))
        {
            // The certificate table is the one directory whose field is a file offset, not an RVA.
            fields.Derived("<FileOffset>", rva, new SourceRange(start, 4));
            if ((long)rva + size > context.Source.Length)
            {
                fields.Derived("<OutsideFile>", "yes", node.Range);
            }

            return Result(node, fields);
        }

        var layout = PeLayoutReader.Read(context.Source);
        if (layout.TryRvaToOffset(rva, out var offset))
        {
            fields.Derived("<FileOffset>", offset, new SourceRange(start, 4));
            var section = layout.Sections.FirstOrDefault(candidate =>
                rva >= candidate.VirtualAddress
                && (long)rva - candidate.VirtualAddress < candidate.VirtualExtent);
            if (section is not null)
            {
                fields.Derived("<Section>", section.Name, node.Range);
            }
        }

        return Result(node, fields);
    }

    private static NodeParseResult ParseSectionHeader(ParseContext context, FormatNode node, int index)
    {
        var fields = context.CreateFieldList();
        if (node.Range.Length < PeConstants.SectionHeaderLength)
        {
            fields.Warning(DiagnosticCodes.TruncatedHeader, "The section header is truncated.", node.Range);
            return Result(node, fields);
        }

        var layout = PeLayoutReader.Read(context.Source);
        var start = node.Range.Offset;
        var rawName = new byte[8];
        _ = SourceRead.ReadAtMost(context.Source, start, rawName);
        var name = PeFormatting.FormatSectionName(rawName);

        fields.Raw("Name", name, new SourceRange(start, 8));
        fields.Raw("VirtualSize", ReadUInt32(context.Source, start + 8, out _), new SourceRange(start + 8, 4));
        var virtualAddress = ReadUInt32(context.Source, start + 12, out _);
        fields.Raw("VirtualAddress", virtualAddress, new SourceRange(start + 12, 4));
        var sizeOfRawData = ReadUInt32(context.Source, start + 16, out _);
        fields.Raw("SizeOfRawData", sizeOfRawData, new SourceRange(start + 16, 4));
        var pointerToRawData = ReadUInt32(context.Source, start + 20, out _);
        fields.Raw("PointerToRawData", pointerToRawData, new SourceRange(start + 20, 4));
        fields.Raw("PointerToRelocations", ReadUInt32(context.Source, start + 24, out _), new SourceRange(start + 24, 4));
        fields.Raw("PointerToLinenumbers", ReadUInt32(context.Source, start + 28, out _), new SourceRange(start + 28, 4));
        fields.Raw("NumberOfRelocations", ReadUInt16(context.Source, start + 32, out _), new SourceRange(start + 32, 2));
        fields.Raw("NumberOfLinenumbers", ReadUInt16(context.Source, start + 34, out _), new SourceRange(start + 34, 2));
        var characteristics = ReadUInt32(context.Source, start + 36, out _);
        fields.Raw("Characteristics", PeConstants.FormatSectionCharacteristics(characteristics), new SourceRange(start + 36, 4));

        fields.Derived("<SectionIndex>", index, node.Range);
        if (layout.HasPeSignature && layout.TryRvaToOffset(virtualAddress, out var mapped))
        {
            fields.Derived("<VirtualAddressFileOffset>", mapped, node.Range);
        }

        // SizeOfRawData beyond the file is a truncation, and the data node stops where the file ends.
        if (sizeOfRawData != 0)
        {
            var declaredEnd = (long)pointerToRawData + sizeOfRawData;
            var actualEnd = Math.Min(declaredEnd, context.Source.Length);
            fields.Derived("<RawDataLength>", Math.Max(0, actualEnd - pointerToRawData), node.Range);
        }

        return Result(node, fields, string.Create(CultureInfo.InvariantCulture, $"SectionHeader '{name}'"));
    }

    private static NodeParseResult ParseSectionData(ParseContext context, FormatNode node, int index)
    {
        var fields = context.CreateFieldList();
        var layout = PeLayoutReader.Read(context.Source);
        var header = layout.Sections.FirstOrDefault(section => section.Index == index);

        fields.Derived("<SectionIndex>", index, node.Range);
        fields.Derived("<DataLength>", node.Range.Length, node.Range);

        if (header is not null)
        {
            fields.Derived("<VirtualAddress>", header.VirtualAddress, node.Range);
            fields.Derived("<Characteristics>", PeConstants.FormatSectionCharacteristics(header.Characteristics), node.Range);
        }

        if (node.Children.Length == 0)
        {
            // Section bytes are known to be code or data and are deliberately not decoded, so the
            // unparsed extent is expressed as a length entry rather than a note (D-045).
            fields.Derived("<UnparsedLength>", node.Range.Length, node.Range);
            return Result(node, fields, node.Name);
        }

        // A container section is the resource tree; its own bytes are fully covered by the children.
        var entries = node.Children.Count(static child =>
            child.StableId?.StartsWith(PeResources.DataEntryPrefix, StringComparison.Ordinal) == true);
        fields.Derived("<ResourceEntryCount>", entries, node.Range);
        fields.Derived(
            "<ResourceDirectoryCount>",
            node.Children.Count(static child =>
                child.StableId?.StartsWith(PeResources.DirectoryPrefix, StringComparison.Ordinal) == true),
            node.Range);

        return Result(node, fields, string.Create(CultureInfo.InvariantCulture, $"ResourceSection '{node.Name}'"));
    }

    private static NodeParseResult ParseResourceDirectory(ParseContext context, FormatNode node, long relative)
    {
        var fields = context.CreateFieldList();
        var start = node.Range.Offset;
        fields.Derived("<SectionOffset>", relative, node.Range);

        if (node.Range.Length < PeConstants.ResourceDirectoryLength)
        {
            fields.Warning(DiagnosticCodes.TruncatedHeader, "The resource directory header is truncated.", node.Range);
            return Result(node, fields);
        }

        fields.RawHex("Characteristics", ReadUInt32(context.Source, start, out _), 8, new SourceRange(start, 4));
        fields.Raw("TimeDateStamp", ReadUInt32(context.Source, start + 4, out _), new SourceRange(start + 4, 4));
        fields.Raw("MajorVersion", ReadUInt16(context.Source, start + 8, out _), new SourceRange(start + 8, 2));
        fields.Raw("MinorVersion", ReadUInt16(context.Source, start + 10, out _), new SourceRange(start + 10, 2));
        var named = ReadUInt16(context.Source, start + 12, out _);
        var ids = ReadUInt16(context.Source, start + 14, out _);
        fields.Raw("NumberOfNamedEntries", named, new SourceRange(start + 12, 2));
        fields.Raw("NumberOfIdEntries", ids, new SourceRange(start + 14, 2));
        fields.Derived("<EntryCount>", (long)named + ids, node.Range);
        fields.Derived("<ReadEntryCount>", (node.Range.Length - PeConstants.ResourceDirectoryLength) / PeConstants.ResourceDirectoryEntryLength, node.Range);
        return Result(node, fields);
    }

    private static NodeParseResult ParseResourceString(ParseContext context, FormatNode node, long relative)
    {
        var fields = context.CreateFieldList();
        fields.Derived("<SectionOffset>", relative, node.Range);
        fields.Derived("<StringLength>", Math.Max(0, node.Range.Length - 2), node.Range);

        var text = PeFormatting.ReadResourceString(
            context.Source,
            node.Range.Offset,
            node.Range.End,
            context.Limits.MaxStringBytes,
            out var readable,
            out _);
        if (!readable)
        {
            fields.Warning(DiagnosticCodes.TruncatedPayload, "The resource name string is truncated.", node.Range);
            return Result(node, fields);
        }

        fields.Derived("<Name>", text, node.Range);
        return Result(node, fields, string.Create(CultureInfo.InvariantCulture, $"ResourceString '{text}'"));
    }

    private static NodeParseResult ParseResourceDataEntry(ParseContext context, FormatNode node, long relative)
    {
        var fields = context.CreateFieldList();
        var start = node.Range.Offset;
        fields.Derived("<SectionOffset>", relative, node.Range);

        if (node.Range.Length < PeConstants.ResourceDataEntryLength)
        {
            fields.Warning(DiagnosticCodes.TruncatedHeader, "The resource data entry is truncated.", node.Range);
            return Result(node, fields, node.Name);
        }

        var dataRva = ReadUInt32(context.Source, start, out _);
        var size = ReadUInt32(context.Source, start + 4, out _);
        fields.Raw("OffsetToData", dataRva, new SourceRange(start, 4));
        fields.Raw("Size", size, new SourceRange(start + 4, 4));
        fields.Raw("CodePage", ReadUInt32(context.Source, start + 8, out _), new SourceRange(start + 8, 4));
        fields.Raw("Reserved", ReadUInt32(context.Source, start + 12, out _), new SourceRange(start + 12, 4));

        var layout = PeLayoutReader.Read(context.Source);
        if (layout.TryRvaToOffset(dataRva, out var dataOffset))
        {
            fields.Derived("<FileOffset>", dataOffset, new SourceRange(start, 4));
        }

        // The resource path itself is the node name; repeating it as a field would duplicate identity.
        fields.Derived("<ResourcePath>", node.Name, node.Range);

        // The third path segment of a resource is its language identifier. Naming it here keeps the
        // tree name raw while the decoded tag stays available.
        if (TryGetLanguage(node.Name, out var language))
        {
            fields.Derived("<Language>", PeFormatting.FormatLanguage(language), node.Range);
        }

        return Result(node, fields, string.Create(CultureInfo.InvariantCulture, $"{node.Name} (resource)"));
    }

    private static NodeParseResult ParseSynthetic(ParseContext context, FormatNode node)
    {
        var fields = context.CreateFieldList();
        switch (node.Kind)
        {
            case NodeKind.Padding:
                fields.Derived("<PaddingLength>", node.Range.Length, node.Range);
                break;
            case NodeKind.Unparsed:
                fields.Derived("<UnparsedLength>", node.Range.Length, node.Range);
                break;
            default:
                fields.Derived("<Length>", node.Range.Length, node.Range);
                break;
        }

        return Result(node, fields);
    }

    private static bool TryGetLanguage(string path, out uint language)
    {
        language = 0;
        var segments = path.Split('/');
        // Type / name / language; a two-segment path has no language level.
        return segments.Length >= 3
            && uint.TryParse(segments[^1], NumberStyles.None, CultureInfo.InvariantCulture, out language);
    }

    private static bool TryGetIndex(string stableId, string prefix, out int value)
    {
        value = 0;
        return stableId.StartsWith(prefix, StringComparison.Ordinal)
            && int.TryParse(
                stableId.AsSpan(prefix.Length),
                NumberStyles.Integer,
                CultureInfo.InvariantCulture,
                out value);
    }

    /// <summary>Reads a section-relative offset encoded as a decimal number after the prefix.</summary>
    private static bool TryGetValue(string stableId, string prefix, out long value)
    {
        value = 0;
        return stableId.StartsWith(prefix, StringComparison.Ordinal)
            && long.TryParse(
                stableId.AsSpan(prefix.Length),
                NumberStyles.Integer,
                CultureInfo.InvariantCulture,
                out value);
    }

    private static NodeParseResult Result(FormatNode node, FieldList fields, string? title = null) =>
        new(
            title ?? node.Name,
            node.Range,
            node.Range,
            fields.ToImmutable(),
            [.. fields.Diagnostics]);

    private static ushort ReadUInt16(IRandomAccessSource source, long offset, out bool ok)
    {
        Span<byte> buffer = stackalloc byte[2];
        if (offset < 0 || offset > source.Length - 2)
        {
            ok = false;
            return 0;
        }

        ok = SourceRead.ReadAtMost(source, offset, buffer) == 2;
        return ok ? BinaryPrimitives.ReadUInt16LittleEndian(buffer) : (ushort)0;
    }

    private static uint ReadUInt32(IRandomAccessSource source, long offset, out bool ok)
    {
        Span<byte> buffer = stackalloc byte[4];
        if (offset < 0 || offset > source.Length - 4)
        {
            ok = false;
            return 0;
        }

        ok = SourceRead.ReadAtMost(source, offset, buffer) == 4;
        return ok ? BinaryPrimitives.ReadUInt32LittleEndian(buffer) : 0;
    }

    private static ulong ReadUInt64(IRandomAccessSource source, long offset, out bool ok)
    {
        Span<byte> buffer = stackalloc byte[8];
        if (offset < 0 || offset > source.Length - 8)
        {
            ok = false;
            return 0;
        }

        ok = SourceRead.ReadAtMost(source, offset, buffer) == 8;
        return ok ? BinaryPrimitives.ReadUInt64LittleEndian(buffer) : 0;
    }

    private static byte ReadByte(IRandomAccessSource source, long offset)
    {
        Span<byte> buffer = stackalloc byte[1];
        return offset >= 0 && offset < source.Length && SourceRead.ReadAtMost(source, offset, buffer) == 1
            ? buffer[0]
            : (byte)0;
    }
}
