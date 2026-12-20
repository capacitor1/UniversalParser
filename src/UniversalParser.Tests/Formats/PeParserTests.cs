using System.Buffers.Binary;
using System.Text;
using UniversalParser.Core.Binary;
using UniversalParser.Core.Formats.Pe;
using UniversalParser.Core.Model;
using UniversalParser.Core.Parsing;
using UniversalParser.Core.Validation;

namespace UniversalParser.Tests.Formats;

/// <summary>
/// PE regression coverage: the DOS/COFF/optional/data-directory/section chain, both optional-header
/// magnitudes, the resource section node, the DOS-executable fallback, and the guarantee that every
/// byte of a PE image stays covered. Samples are built in memory.
/// </summary>
public sealed class PeParserTests
{
    private const int DosHeaderSize = 0x40;
    private const int SectionHeaderSize = 0x28;
    private const int FileAlignment = 0x200;

    [Fact]
    public void Pe32PlusImageBuildsACoveredContainerTree()
    {
        var image = BuildPe(plus: true, resourceSection: true, sectionCount: 2, overlay: 0x10);
        using var source = new MemorySource(image);
        var engine = new ParserEngine(ParserRegistry.CreateDefault());
        var document = engine.Parse(source, "sample.exe");

        Assert.Equal("pe", document.Parser.Id);
        Assert.Equal(ProbeConfidence.Strong, document.Probe.Confidence);
        Assert.Empty(NodeTreeValidator.Validate(document.Root, source.Length, requirePayloadCoverage: true));
        Assert.DoesNotContain(document.Diagnostics, static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);

        var names = document.Root.Children.Select(static child => child.Name).ToArray();
        Assert.Equal("DosHeader", names[0]);
        Assert.Equal("DosStub", names[1]);
        Assert.Equal("Signature", names[2]);
        Assert.Equal("CoffHeader", names[3]);
        Assert.Equal("OptionalHeader", names[4]);
        Assert.Equal("ExportTable", names[5]);
        Assert.Contains("SectionHeader", names);
        Assert.Contains(".text", names);
        Assert.Contains(".rsrc", names);
        Assert.Equal("<overlay>", names[^1]);
    }

    [Fact]
    public void DosHeaderExposesTheSpecifiedFields()
    {
        var image = BuildPe(plus: true);
        using var source = new MemorySource(image);
        var engine = new ParserEngine(ParserRegistry.CreateDefault());
        var document = engine.Parse(source, "sample.exe");

        var dos = Assert.Single(document.Root.Children, static child => child.Name == "DosHeader");
        var fields = engine.ParseNode(source, document, dos).Fields;

        Assert.Contains(fields, static field => field.Key == "e_magic" && field.Value == "0x5A4D");
        Assert.Contains(fields, static field => field.Key == "e_lfanew" && field.Value == "128");
        Assert.Contains(fields, static field => field.Key == "<DosHeaderLength>" && field.Value == "64");
    }

    [Fact]
    public void CoffAndOptionalHeadersExposeTheDeclaredValues()
    {
        var image = BuildPe(plus: true);
        using var source = new MemorySource(image);
        var engine = new ParserEngine(ParserRegistry.CreateDefault());
        var document = engine.Parse(source, "sample.exe");

        var coff = Assert.Single(document.Root.Children, static child => child.Name == "CoffHeader");
        var coffFields = engine.ParseNode(source, document, coff).Fields;
        Assert.Contains(coffFields, static field => field.Key == "Machine" && field.Value == "0x8664 (AMD64)");
        Assert.Contains(coffFields, static field => field.Key == "NumberOfSections" && field.Value == "2");
        Assert.Contains(
            coffFields,
            static field => field.Key == "Characteristics" && field.Value == "0x0022 (EXECUTABLE_IMAGE | LARGE_ADDRESS_AWARE)");

        var optional = Assert.Single(document.Root.Children, static child => child.Name == "OptionalHeader");
        var optionalFields = engine.ParseNode(source, document, optional).Fields;
        Assert.Contains(optionalFields, static field => field.Key == "Magic" && field.Value == "0x020B");
        Assert.Contains(optionalFields, static field => field.Key == "<OptionalHeaderFormat>" && field.Value == "PE32+");
        Assert.Contains(optionalFields, static field => field.Key == "AddressOfEntryPoint" && field.Value == "4096");
        Assert.Contains(optionalFields, static field => field.Key == "ImageBase" && field.Value == "1407374883553280");
        Assert.Contains(optionalFields, static field => field.Key == "SectionAlignment" && field.Value == "4096");
        Assert.Contains(optionalFields, static field => field.Key == "FileAlignment" && field.Value == "512");
        Assert.Contains(optionalFields, static field => field.Key == "NumberOfRvaAndSizes" && field.Value == "16");
        Assert.Contains(optionalFields, static field => field.Key == "<EntryPointFileOffset>" && field.Value == "512");
    }

    [Fact]
    public void Pe32ImageUsesTheThirtyTwoBitOptionalHeader()
    {
        var image = BuildPe(plus: false);
        using var source = new MemorySource(image);
        var engine = new ParserEngine(ParserRegistry.CreateDefault());
        var document = engine.Parse(source, "sample32.exe");

        Assert.Equal("pe", document.Parser.Id);
        Assert.Empty(NodeTreeValidator.Validate(document.Root, source.Length, requirePayloadCoverage: true));

        var optional = Assert.Single(document.Root.Children, static child => child.Name == "OptionalHeader");
        var fields = engine.ParseNode(source, document, optional).Fields;
        Assert.Contains(fields, static field => field.Key == "Magic" && field.Value == "0x010B");
        Assert.Contains(fields, static field => field.Key == "<OptionalHeaderFormat>" && field.Value == "PE32");
        // PE32 keeps BaseOfData between BaseOfCode and ImageBase.
        Assert.Contains(fields, static field => field.Key == "BaseOfData");
        Assert.Contains(fields, static field => field.Key == "ImageBase" && field.Value == "4194304");
    }

    [Fact]
    public void DataDirectoryEntriesResolveTheirRvaToAFileOffset()
    {
        var image = BuildPe(plus: true, resourceSection: true);
        using var source = new MemorySource(image);
        var engine = new ParserEngine(ParserRegistry.CreateDefault());
        var document = engine.Parse(source, "sample.exe");

        var resource = Assert.Single(document.Root.Children, static child => child.Name == "ResourceTable");
        var fields = engine.ParseNode(source, document, resource).Fields;
        Assert.Contains(fields, static field => field.Key == "VirtualAddress" && field.Value == "8192");
        Assert.Contains(fields, static field => field.Key == "<FileOffset>" && field.Value == "1024");
        Assert.Contains(fields, static field => field.Key == "<Section>" && field.Value == ".rsrc");

        var export = Assert.Single(document.Root.Children, static child => child.Name == "ExportTable");
        var exportFields = engine.ParseNode(source, document, export).Fields;
        Assert.Contains(exportFields, static field => field.Key == "<Present>" && field.Value == "no");
    }

    [Fact]
    public void CertificateTableIsTreatedAsAFileOffset()
    {
        var image = BuildPe(plus: true, certificate: true);
        using var source = new MemorySource(image);
        var engine = new ParserEngine(ParserRegistry.CreateDefault());
        var document = engine.Parse(source, "signed.exe");

        var certificate = Assert.Single(document.Root.Children, static child => child.Name == "CertificateTable");
        var fields = engine.ParseNode(source, document, certificate).Fields;
        Assert.Contains(fields, static field => field.Key == "VirtualAddress" && field.Value == "1536");
        // A file offset maps to itself; it must never be pushed through the RVA lookup.
        Assert.Contains(fields, static field => field.Key == "<FileOffset>" && field.Value == "1536");
    }

    [Fact]
    public void SectionHeadersAndSectionDataStayLinked()
    {
        var image = BuildPe(plus: true);
        using var source = new MemorySource(image);
        var engine = new ParserEngine(ParserRegistry.CreateDefault());
        var document = engine.Parse(source, "sample.exe");

        var headers = document.Root.Children.Where(static child => child.Name == "SectionHeader").ToArray();
        Assert.Equal(2, headers.Length);

        var textHeader = engine.ParseNode(source, document, headers[0]).Fields;
        Assert.Contains(textHeader, static field => field.Key == "Name" && field.Value == ".text");
        Assert.Contains(textHeader, static field => field.Key == "VirtualAddress" && field.Value == "4096");
        Assert.Contains(textHeader, static field => field.Key == "PointerToRawData" && field.Value == "512");
        Assert.Contains(textHeader, static field => field.Key == "SizeOfRawData" && field.Value == "512");
        Assert.Contains(textHeader, static field => field.Key == "<VirtualAddressFileOffset>" && field.Value == "512");

        var text = Assert.Single(document.Root.Children, static child => child.Name == ".text");
        Assert.Equal(NodeKind.Unparsed, text.Kind);
        Assert.Equal(FileAlignment, text.Range.Length);
        var textFields = engine.ParseNode(source, document, text).Fields;
        Assert.Contains(textFields, static field => field.Key == "<DataLength>" && field.Value == "512");
        Assert.Contains(textFields, static field => field.Key == "<UnparsedLength>" && field.Value == "512");
        // Section content is known to be code but is never treated as decoded.
        Assert.DoesNotContain(textFields, static field => field.Kind == FieldKind.Note);
    }

    [Fact]
    public void ResourceSectionBecomesANavigableNodeWithItsEntries()
    {
        var image = BuildPe(plus: true, resourceSection: true);
        using var source = new MemorySource(image);
        var engine = new ParserEngine(ParserRegistry.CreateDefault());
        var document = engine.Parse(source, "sample.exe");

        var resourceSection = Assert.Single(document.Root.Children, static child => child.Name == ".rsrc");
        Assert.Equal(NodeKind.Container, resourceSection.Kind);
        Assert.NotEmpty(resourceSection.Children);
        Assert.Empty(NodeTreeValidator.Validate(document.Root, source.Length, requirePayloadCoverage: true));

        var directories = resourceSection.Children
            .Where(static child => child.Name == "ResourceDirectory")
            .ToArray();
        Assert.Equal(3, directories.Length);

        var rootFields = engine.ParseNode(source, document, directories[0]).Fields;
        Assert.Contains(rootFields, static field => field.Key == "NumberOfNamedEntries" && field.Value == "0");
        Assert.Contains(rootFields, static field => field.Key == "NumberOfIdEntries" && field.Value == "1");

        var entry = Assert.Single(resourceSection.Children, static child => child.Name.StartsWith("RT_ICON", StringComparison.Ordinal));

        // The tree name keeps the raw path; the decoded language tag belongs to the field view.
        Assert.Equal("RT_ICON/1/1033", entry.Name);
        var entryFields = engine.ParseNode(source, document, entry).Fields;
        Assert.Contains(entryFields, static field => field.Key == "OffsetToData" && field.Value == "8448");
        Assert.Contains(entryFields, static field => field.Key == "Size" && field.Value == "64");
        Assert.Contains(entryFields, static field => field.Key == "<FileOffset>" && field.Value == "1280");
        Assert.Contains(entryFields, static field => field.Key == "<ResourcePath>" && field.Value == "RT_ICON/1/1033");
        Assert.Contains(
            entryFields,
            static field => field.Key == "<Language>" && field.Value == "1033 (LCID 0x0409 English (United States))");

        var sectionFields = engine.ParseNode(source, document, resourceSection).Fields;
        Assert.Contains(sectionFields, static field => field.Key == "<ResourceEntryCount>" && field.Value == "1");
        Assert.Contains(sectionFields, static field => field.Key == "<ResourceDirectoryCount>" && field.Value == "3");
    }

    [Fact]
    public void ImageWithoutSectionsStillCoversEveryByte()
    {
        var image = BuildPe(plus: true, sectionCount: 0, overlay: 0x40);
        using var source = new MemorySource(image);
        var engine = new ParserEngine(ParserRegistry.CreateDefault());
        var document = engine.Parse(source, "headeronly.exe");

        Assert.Equal("pe", document.Parser.Id);
        Assert.Empty(NodeTreeValidator.Validate(document.Root, source.Length, requirePayloadCoverage: true));
        Assert.DoesNotContain(document.Root.Children, static child => child.Kind == NodeKind.Container && child.Name is ".text" or ".rsrc");
        Assert.Equal("<overlay>", document.Root.Children[^1].Name);
    }

    [Fact]
    public void HeaderNodesNeverReachPastATruncatedFile()
    {
        var image = BuildPe(plus: true, sectionCount: 1);
        var coffStart = 0x80 + 4;

        // Cut the file inside the COFF header: the declared structure is larger than the file, so the
        // node must stop at the last real byte instead of claiming bytes that do not exist.
        foreach (var cut in new[] { coffStart + 2, coffStart + 12, coffStart + 0x14 })
        {
            using var source = new MemorySource(image.AsSpan(0, cut).ToArray());
            var engine = new ParserEngine(ParserRegistry.CreateDefault());
            var document = engine.Parse(source, "cut.exe");

            Assert.Equal("pe", document.Parser.Id);
            Assert.Empty(NodeTreeValidator.Validate(document.Root, source.Length, requirePayloadCoverage: true));
            foreach (var child in document.Root.Children)
            {
                Assert.True(child.Range.End <= source.Length);
            }

            var coff = document.Root.Children.FirstOrDefault(static child => child.Name == "CoffHeader");
            if (coff is null)
            {
                continue;
            }

            Assert.Equal(source.Length, coff.Range.End);
            var fields = engine.ParseNode(source, document, coff).Fields;
            var isPartial = coff.Range.Length < PeConstants.CoffHeaderLength;
            Assert.Equal(
                isPartial,
                fields.Any(static field => field.Key == "<Warning>"));

            // Whether partial or complete, the values that are present match the original header.
            if (!isPartial)
            {
                Assert.Contains(fields, static field => field.Key == "NumberOfSections" && field.Value == "1");
            }
        }
    }

    [Fact]
    public void DosOnlyExecutableDegradesToTheDosHeader()
    {
        var image = BuildDosOnly(0x400);
        using var source = new MemorySource(image);
        var engine = new ParserEngine(ParserRegistry.CreateDefault());
        var document = engine.Parse(source, "setup.exe");

        Assert.Equal("pe", document.Parser.Id);
        Assert.Equal(ProbeConfidence.Weak, document.Probe.Confidence);
        Assert.Empty(NodeTreeValidator.Validate(document.Root, source.Length, requirePayloadCoverage: true));

        Assert.Equal(2, document.Root.Children.Length);
        Assert.Equal("DosHeader", document.Root.Children[0].Name);
        Assert.Equal("<unparsed data>", document.Root.Children[1].Name);
        Assert.Equal(source.Length - DosHeaderSize, document.Root.Children[1].Range.Length);

        // Signatures are format facts, so a mismatch is reported, but only as a note.
        Assert.Contains(document.Diagnostics, static diagnostic => diagnostic.Code == DiagnosticCodes.UnparsedPayload);
        Assert.DoesNotContain(document.Diagnostics, static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void NeHeaderIsNamedWithoutParsingTheSixteenBitStructure()
    {
        // The Windows 95 Setup.exe case: 4 KB, MZ, and e_lfanew pointing at "NE", not "PE\0\0".
        var image = BuildDosOnly(0x1000);
        var lfanew = (int)BinaryPrimitives.ReadUInt32LittleEndian(image.AsSpan(0x3C));
        image[lfanew] = (byte)'N';
        image[lfanew + 1] = (byte)'E';
        // NE structures would follow, but none of them may be interpreted.
        image.AsSpan(lfanew + 2, 0x20).Fill(0x7F);

        using var source = new MemorySource(image);
        var engine = new ParserEngine(ParserRegistry.CreateDefault());
        var document = engine.Parse(source, "setup.exe");

        Assert.Equal("pe", document.Parser.Id);
        Assert.Equal("MZ (New Executable (16-bit) header)", engine.ParseNode(source, document, document.Root).Title);
        Assert.Empty(NodeTreeValidator.Validate(document.Root, source.Length, requirePayloadCoverage: true));
        Assert.Equal(2, document.Root.Children.Length);
        // Everything after the DOS header is one opaque range: no NE segment or resource nodes.
        Assert.Equal(NodeKind.Unparsed, document.Root.Children[1].Kind);
        Assert.Empty(document.Root.Children[1].Children);
    }

    [Fact]
    public void SectionDeclaredPastTheFileEndIsClampedAndReported()
    {
        var image = BuildPe(plus: true, resourceSection: false, sectionCount: 1);
        var textStart = FindSectionDataStart(image);
        var truncated = image[..(textStart + 0x40)];
        using var source = new MemorySource(truncated);
        var engine = new ParserEngine(ParserRegistry.CreateDefault());
        var document = engine.Parse(source, "truncated.exe");

        Assert.Equal("pe", document.Parser.Id);
        Assert.Empty(NodeTreeValidator.Validate(document.Root, source.Length, requirePayloadCoverage: true));
        Assert.Contains(document.Diagnostics, static diagnostic => diagnostic.Code == DiagnosticCodes.TruncatedPayload);

        var text = Assert.Single(document.Root.Children, static child => child.Name == ".text");
        Assert.Equal(source.Length, text.Range.End);
    }

    [Fact]
    public void UnknownOptionalMagicIsReportedButTheSectionTableStillParses()
    {
        var image = BuildPe(plus: true, sectionCount: 1);
        // Turn the optional header magic into a value the loader does not define.
        BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(FindOptionalHeaderStart(image)), 0x0999);
        using var source = new MemorySource(image);
        var engine = new ParserEngine(ParserRegistry.CreateDefault());
        var document = engine.Parse(source, "odd.exe");

        Assert.Equal("pe", document.Parser.Id);
        var optional = Assert.Single(document.Root.Children, static child => child.Name == "OptionalHeader");
        Assert.Equal(NodeKind.Unparsed, optional.Kind);
        Assert.Empty(NodeTreeValidator.Validate(document.Root, source.Length, requirePayloadCoverage: true));

        // The magic is a format fact, so it is reported on the node itself as a note, never as an error.
        var fields = engine.ParseNode(source, document, optional).Fields;
        Assert.Contains(fields, static field => field.Key == "Magic" && field.Value == "0x0999");
        Assert.Contains(fields, static field => field.Key == "<OptionalHeaderFormat>" && field.Value == "unknown");
        Assert.Contains(fields, static field => field.Kind == FieldKind.Note);
        Assert.DoesNotContain(fields, static field => field.Kind == FieldKind.Error);

        // SizeOfOptionalHeader still locates the section table, so the sections remain readable.
        var text = Assert.Single(document.Root.Children, static child => child.Name == ".text");
        Assert.Equal(FileAlignment, text.Range.Length);
        var header = Assert.Single(document.Root.Children, static child => child.Name == "SectionHeader");
        Assert.Contains(
            engine.ParseNode(source, document, header).Fields,
            static field => field.Key == "Name" && field.Value == ".text");
    }

    [Fact]
    public void NonMzDataFallsBackToRaw()
    {
        var bytes = new byte[512];
        bytes.AsSpan().Fill(0x41);
        using var source = new MemorySource(bytes);
        var engine = new ParserEngine(ParserRegistry.CreateDefault());
        var document = engine.Parse(source, "text.bin");

        Assert.Equal("raw", document.Parser.Id);
    }

    [Fact]
    public void EveryResourceEntryIsEmittedWithoutARecordCap()
    {
        // One hundred siblings is well past any private "first N entries" cap a parser might invent.
        const int entryCount = 100;
        var image = BuildPe(plus: true, resourceSection: true, resourceSiblings: entryCount);
        using var source = new MemorySource(image);
        var engine = new ParserEngine(ParserRegistry.CreateDefault());
        var document = engine.Parse(source, "many.exe");

        var resourceSection = Assert.Single(document.Root.Children, static child => child.Name == ".rsrc");
        var entries = resourceSection.Children
            .Count(static child => child.Name.StartsWith("RT_ICON/", StringComparison.Ordinal));
        Assert.Equal(entryCount, entries);
        Assert.DoesNotContain(document.Diagnostics, static diagnostic => diagnostic.Code == DiagnosticCodes.LimitRecords);
        Assert.Empty(NodeTreeValidator.Validate(document.Root, source.Length, requirePayloadCoverage: true));
    }

    // ---- sample builder --------------------------------------------------------------------

    /// <summary>
    /// Builds a PE image with an optional resource directory. The layout is deliberately conventional:
    /// 0x200-byte file alignment, one code section and optionally one resource section, then overlay.
    /// </summary>
    private static byte[] BuildPe(
        bool plus,
        bool resourceSection = false,
        int sectionCount = 2,
        int overlay = 0x10,
        bool certificate = false,
        int resourceSiblings = 1)
    {
        var optionalFixed = plus ? 0x70 : 0x60;
        var directoryBytes = 16 * 8;
        var optionalSize = optionalFixed + directoryBytes;
        var signatureOffset = 0x80;
        var coffOffset = signatureOffset + 4;
        var optionalOffset = coffOffset + 0x14;
        var sectionTableStart = optionalOffset + optionalSize;

        var actualSections = sectionCount;
        var sectionTableEnd = sectionTableStart + (actualSections * SectionHeaderSize);
        var sizeOfHeaders = Align(sectionTableEnd, FileAlignment);

        var textOffset = sizeOfHeaders;
        var resourceOffset = textOffset + FileAlignment;
        // Each sibling costs one name entry (8), one language directory (0x18) and one data entry
        // (0x10), plus the two fixed directory headers.
        var resourceSize = Align(0x100 + (resourceSiblings * 0x30), FileAlignment);
        var contentEnd = resourceSection ? resourceOffset + resourceSize : textOffset + FileAlignment;
        var file = new byte[contentEnd + overlay];

        // ---- DOS header and stub
        file[0] = (byte)'M';
        file[1] = (byte)'Z';
        BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(0x02), 0x0090); // e_cblp
        BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(0x04), 0x0003); // e_cp
        BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(0x08), 0x0004); // e_cparhdr
        BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(0x18), 0x0040); // e_lfarlc
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(0x3C), (uint)signatureOffset);

        // A recognisable stub so the stub node is not all zeros.
        file.AsSpan(DosHeaderSize, 0x10).Fill(0x0E);

        // ---- PE signature
        file[signatureOffset] = (byte)'P';
        file[signatureOffset + 1] = (byte)'E';

        // ---- COFF header
        var coff = file.AsSpan(coffOffset);
        BinaryPrimitives.WriteUInt16LittleEndian(coff, plus ? (ushort)0x8664 : (ushort)0x014C);
        BinaryPrimitives.WriteUInt16LittleEndian(coff[2..], (ushort)actualSections);
        BinaryPrimitives.WriteUInt32LittleEndian(coff[4..], 1_700_000_000); // 2023-11-14 UTC
        BinaryPrimitives.WriteUInt16LittleEndian(coff[16..], (ushort)optionalSize);
        BinaryPrimitives.WriteUInt16LittleEndian(coff[18..], 0x0022); // EXECUTABLE_IMAGE | LARGE_ADDRESS_AWARE

        // ---- optional header
        var optional = file.AsSpan(optionalOffset);
        BinaryPrimitives.WriteUInt16LittleEndian(optional, plus ? (ushort)0x020B : (ushort)0x010B);
        optional[2] = 14; // MajorLinkerVersion
        optional[3] = 29; // MinorLinkerVersion
        BinaryPrimitives.WriteUInt32LittleEndian(optional[4..], 0x200);   // SizeOfCode
        BinaryPrimitives.WriteUInt32LittleEndian(optional[8..], 0x200);   // SizeOfInitializedData
        BinaryPrimitives.WriteUInt32LittleEndian(optional[0x10..], 0x1000); // AddressOfEntryPoint
        BinaryPrimitives.WriteUInt32LittleEndian(optional[0x14..], 0x1000); // BaseOfCode

        if (plus)
        {
            BinaryPrimitives.WriteUInt64LittleEndian(optional[0x18..], 0x0005_0000_0000_0000); // ImageBase
        }
        else
        {
            BinaryPrimitives.WriteUInt32LittleEndian(optional[0x18..], 0x2000); // BaseOfData
            BinaryPrimitives.WriteUInt32LittleEndian(optional[0x1C..], 0x0040_0000); // ImageBase
        }

        BinaryPrimitives.WriteUInt32LittleEndian(optional[0x20..], 0x1000); // SectionAlignment
        BinaryPrimitives.WriteUInt32LittleEndian(optional[0x24..], (uint)FileAlignment);
        BinaryPrimitives.WriteUInt16LittleEndian(optional[0x28..], 6); // MajorOperatingSystemVersion
        BinaryPrimitives.WriteUInt16LittleEndian(optional[0x30..], 6); // MajorSubsystemVersion
        var imageSize = resourceSection ? 0x3000u : 0x2000u;
        BinaryPrimitives.WriteUInt32LittleEndian(optional[0x38..], imageSize); // SizeOfImage
        BinaryPrimitives.WriteUInt32LittleEndian(optional[0x3C..], (uint)sizeOfHeaders);
        BinaryPrimitives.WriteUInt16LittleEndian(optional[0x44..], 3); // Subsystem: Windows CUI
        BinaryPrimitives.WriteUInt16LittleEndian(optional[0x46..], 0x8160); // DYNAMIC_BASE|NX_COMPAT|TERMINAL_SERVER_AWARE

        var directoryOffset = optionalFixed;
        BinaryPrimitives.WriteUInt32LittleEndian(optional[(optionalFixed - 4)..], 16); // NumberOfRvaAndSizes

        if (resourceSection)
        {
            WriteDirectory(optional[directoryOffset..], PeConstants.DirectoryResource, 0x2000, 0x100);
        }

        if (certificate)
        {
            WriteDirectory(optional[directoryOffset..], PeConstants.DirectoryCertificate, 0x600, 0x20);
        }

        // ---- section table
        if (actualSections >= 1)
        {
            WriteSection(
                file.AsSpan(sectionTableStart),
                ".text",
                virtualSize: 0x100,
                virtualAddress: 0x1000,
                rawSize: FileAlignment,
                rawPointer: textOffset,
                characteristics: 0x60000020); // CNT_CODE | MEM_EXECUTE | MEM_READ
        }

        if (actualSections >= 2)
        {
            WriteSection(
                file.AsSpan(sectionTableStart + SectionHeaderSize),
                ".rsrc",
                virtualSize: 0x100,
                virtualAddress: 0x2000,
                rawSize: resourceSection ? resourceSize : 0,
                rawPointer: resourceOffset,
                characteristics: 0x40000040); // CNT_INITIALIZED_DATA | MEM_READ
        }

        if (resourceSection)
        {
            WriteResourceDirectory(file.AsSpan(resourceOffset), resourceSiblings);

            // Opaque resource bytes at the tail of the section: enough to prove the payload node is
            // not decoded, and past every directory structure the builder writes.
            file.AsSpan(resourceOffset + resourceSize - 0x30, 0x30).Fill(0xCD);
        }

        // Code bytes: never interpreted, only shown as an unparsed range.
        file.AsSpan(textOffset, 0x40).Fill(0xCC);

        if (overlay > 0)
        {
            // An overlay that looks nothing like a container: no signature scanning anywhere.
            file.AsSpan(contentEnd, Math.Min(overlay, 8)).Fill(0x42);
        }

        return file;
    }

    /// <summary>
    /// Root directory: one type entry pointing at a name directory, which points at a language
    /// directory, which points at the data entry. That is the documented three-level shape.
    /// </summary>
    private static void WriteResourceDirectory(Span<byte> section, int siblings)
    {
        // Level 0: type directory with one entry (RT_ICON) -> the name directory at 0x18.
        WriteDirectoryHeader(section, named: 0, ids: 1);
        BinaryPrimitives.WriteUInt32LittleEndian(section[0x10..], 3); // RT_ICON
        BinaryPrimitives.WriteUInt32LittleEndian(section[0x14..], 0x8000_0018);

        // Level 1: one name entry per sibling. Each points at its own language directory so every
        // sibling reaches a distinct data entry.
        const int level1Header = 0x18;
        const int level1Entries = level1Header + 0x10;
        var level2Start = level1Entries + (siblings * 8);
        var dataEntryStart = level2Start + (siblings * 0x18);

        WriteDirectoryHeader(section[level1Header..], named: 0, ids: (ushort)siblings);
        for (var index = 0; index < siblings; index++)
        {
            var level2Offset = (uint)(level2Start + (index * 0x18));
            var entry = section[(level1Entries + (index * 8))..];
            BinaryPrimitives.WriteUInt32LittleEndian(entry, (uint)(index + 1)); // icon id
            BinaryPrimitives.WriteUInt32LittleEndian(entry[4..], 0x8000_0000 | level2Offset);
        }

        for (var index = 0; index < siblings; index++)
        {
            // Level 2: language directory with one entry (en-US) -> this sibling's data entry.
            var level2Header = level2Start + (index * 0x18);
            var dataEntryOffset = (uint)(dataEntryStart + (index * 0x10));
            WriteDirectoryHeader(section[level2Header..], named: 0, ids: 1);
            BinaryPrimitives.WriteUInt32LittleEndian(section[(level2Header + 0x10)..], 0x0409); // en-US
            BinaryPrimitives.WriteUInt32LittleEndian(section[(level2Header + 0x14)..], dataEntryOffset);

            var dataEntry = section[(dataEntryStart + (index * 0x10))..];
            BinaryPrimitives.WriteUInt32LittleEndian(dataEntry, 0x2000 + 0x100 + (uint)(index * 8)); // OffsetToData
            BinaryPrimitives.WriteUInt32LittleEndian(dataEntry[4..], 0x40);                          // Size
        }
    }

    private static void WriteDirectoryHeader(Span<byte> destination, ushort named, ushort ids)
    {
        BinaryPrimitives.WriteUInt16LittleEndian(destination[8..], 4); // MajorVersion
        BinaryPrimitives.WriteUInt16LittleEndian(destination[12..], named);
        BinaryPrimitives.WriteUInt16LittleEndian(destination[14..], ids);
    }

    private static void WriteDirectory(Span<byte> directories, int index, uint rva, uint size)
    {
        var entry = directories[(index * 8)..];
        BinaryPrimitives.WriteUInt32LittleEndian(entry, rva);
        BinaryPrimitives.WriteUInt32LittleEndian(entry[4..], size);
    }

    private static void WriteSection(
        Span<byte> destination,
        string name,
        int virtualSize,
        int virtualAddress,
        int rawSize,
        int rawPointer,
        uint characteristics)
    {
        var bytes = Encoding.ASCII.GetBytes(name);
        bytes.CopyTo(destination);
        BinaryPrimitives.WriteUInt32LittleEndian(destination[8..], (uint)virtualSize);
        BinaryPrimitives.WriteUInt32LittleEndian(destination[12..], (uint)virtualAddress);
        BinaryPrimitives.WriteUInt32LittleEndian(destination[16..], (uint)rawSize);
        BinaryPrimitives.WriteUInt32LittleEndian(destination[20..], (uint)rawPointer);
        BinaryPrimitives.WriteUInt32LittleEndian(destination[36..], characteristics);
    }

    /// <summary>Builds a DOS executable: an MZ header whose e_lfanew does not reach a PE signature.</summary>
    private static byte[] BuildDosOnly(int length)
    {
        var file = new byte[length];
        file[0] = (byte)'M';
        file[1] = (byte)'Z';
        BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(0x02), 0x0090);
        BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(0x04), 0x0003);
        BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(0x18), 0x001C);
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(0x3C), DosHeaderSize);
        // The 0x40 offset holds the real-mode entry code, not "PE\0\0".
        file.AsSpan(DosHeaderSize, 16).Fill(0xB4);
        return file;
    }

    private static int FindSectionDataStart(byte[] image)
    {
        var optionalOffset = FindOptionalHeaderStart(image);
        var optionalSize = BinaryPrimitives.ReadUInt16LittleEndian(image.AsSpan(optionalOffset - 4));
        var sectionTable = optionalOffset + optionalSize;
        return (int)BinaryPrimitives.ReadUInt32LittleEndian(image.AsSpan(sectionTable + 20));
    }

    private static int FindOptionalHeaderStart(byte[] image)
    {
        var eLfanew = (int)BinaryPrimitives.ReadUInt32LittleEndian(image.AsSpan(0x3C));
        return eLfanew + 4 + 0x14;
    }

    private static int Align(int value, int alignment) => (value + alignment - 1) / alignment * alignment;
}
