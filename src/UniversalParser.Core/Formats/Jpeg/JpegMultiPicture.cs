using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using UniversalParser.Core.Binary;
using UniversalParser.Core.Formats.Embedded;
using UniversalParser.Core.Formatting;
using UniversalParser.Core.Model;
using UniversalParser.Core.Parsing;

namespace UniversalParser.Core.Formats.Jpeg;

/// <summary>
/// CIPA DC-007 Multi-Picture Format index behind the <c>MPF</c> APPn identifier.
/// </summary>
/// <remarks>
/// The body after <c>MPF\0</c> is a minimal TIFF stream: a four-byte MP Endian field
/// (<c>II*\0</c> or <c>MM\0*</c>), the offset of the MP Index IFD relative to that field, and the
/// index itself. The index holds <c>MPFVersion</c>, <c>NumberOfImages</c> and one 16-byte MP Entry
/// per individual image with the image type, its byte length and the offset of its SOI marker.
/// <para>
/// An APPn payload is bounded by the 16-bit segment length (65,533 bytes), so the whole body is read
/// into one small array and every TIFF offset is checked against it. Nothing is followed across the
/// segment boundary: referenced individual images are separate JPEG streams that the document parser
/// reports on its own, so an MP Entry offset only becomes the absolute start it denotes.
/// </para>
/// </remarks>
internal static class JpegMultiPicture
{
    private const int TiffHeaderLength = 8;
    private const int DirectoryEntryLength = 12;
    private const int MpEntryLength = 16;

    private const ushort MpFVersionTag = 0xB000;
    private const ushort NumberOfImagesTag = 0xB001;
    private const ushort MpEntryTag = 0xB002;

    public static void Parse(ParseContext context, FieldList fields, BigEndianReader data)
    {
        var start = data.Position;
        var length = checked((int)data.Remaining);
        if (length == 0)
        {
            fields.Warning(DiagnosticCodes.TruncatedPayload, "The MPF payload is empty.", data.CurrentRange);
            return;
        }

        var body = new byte[length];
        if (!data.TryReadBytes(body))
        {
            fields.Warning(DiagnosticCodes.TruncatedPayload, "The MPF payload is truncated.", data.CurrentRange);
            return;
        }

        if (!TryReadMpHeader(fields, body, start, out var tiff, out var ifdOffset))
        {
            return;
        }

        ParseIndexIfd(context, fields, tiff, ifdOffset);
    }

    private static bool TryReadMpHeader(
        FieldList fields,
        byte[] body,
        long start,
        out MpfTiff tiff,
        out int ifdOffset)
    {
        tiff = default;
        ifdOffset = 0;
        if (body.Length < TiffHeaderLength)
        {
            fields.Warning(
                DiagnosticCodes.TruncatedHeader,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"The MPF payload is {body.Length} byte(s), shorter than the {TiffHeaderLength}-byte MP header."),
                new SourceRange(start, body.Length));
            return false;
        }

        bool littleEndian;
        if (body[0] == (byte)'I' && body[1] == (byte)'I')
        {
            littleEndian = true;
        }
        else if (body[0] == (byte)'M' && body[1] == (byte)'M')
        {
            littleEndian = false;
        }
        else
        {
            fields.Warning(
                DiagnosticCodes.InvalidSignature,
                $"The MP Endian field starts with {HexFormatting.Format(body.AsSpan(0, 2), 2)}; CIPA DC-007 requires II or MM.",
                new SourceRange(start, 2));
            return false;
        }

        // MP Endian is one four-byte value: the byte-order word plus the TIFF magic.
        var endianRange = new SourceRange(start, 4);
        fields.Raw(
            "MP Endian",
            string.Create(
                CultureInfo.InvariantCulture,
                $"{HexFormatting.Format(body.AsSpan(0, 4), 4)} ({(littleEndian ? "II, little-endian" : "MM, big-endian")})"),
            endianRange);

        var magic = littleEndian
            ? BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(2, 2))
            : BinaryPrimitives.ReadUInt16BigEndian(body.AsSpan(2, 2));
        if (magic != 0x002A)
        {
            fields.Warning(
                DiagnosticCodes.InvalidSignature,
                $"The MP Endian field carries TIFF magic 0x{magic:X4}, not 0x002A.",
                endianRange);
            return false;
        }

        var rawOffset = littleEndian
            ? BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(4, 4))
            : BinaryPrimitives.ReadUInt32BigEndian(body.AsSpan(4, 4));
        var offsetRange = new SourceRange(start + 4, 4);
        fields.Raw("Offset to First IFD", rawOffset, offsetRange);

        if (rawOffset < TiffHeaderLength)
        {
            fields.Warning(
                DiagnosticCodes.InvalidLength,
                $"The MP Index IFD offset {rawOffset} points inside the MP header.",
                offsetRange);
            return false;
        }

        if (rawOffset > int.MaxValue)
        {
            fields.Warning(
                DiagnosticCodes.InvalidLength,
                $"The MP Index IFD offset {rawOffset} is too large for this segment.",
                offsetRange);
            return false;
        }

        ifdOffset = (int)rawOffset;
        tiff = new MpfTiff(body, start, littleEndian);
        return true;
    }

    private static void ParseIndexIfd(ParseContext context, FieldList fields, MpfTiff tiff, int ifdOffset)
    {
        if (!tiff.Contains(ifdOffset, 2))
        {
            fields.Warning(
                DiagnosticCodes.TruncatedPayload,
                $"The MP Index IFD offset {ifdOffset} points outside the MPF payload.",
                tiff.Range(0, tiff.Length));
            return;
        }

        fields.Raw("MPIndexIFD.Offset", ifdOffset, tiff.Range(ifdOffset, 2));

        var entryCount = tiff.UInt16(ifdOffset);
        fields.Raw("MPIndexIFD.EntryCount", entryCount, tiff.Range(ifdOffset, 2));

        var entriesStart = ifdOffset + 2;
        // The four-byte next-IFD offset follows the entries, so it must still fit in the payload.
        var available = Math.Max(0, (tiff.Length - entriesStart - 4) / DirectoryEntryLength);
        var complete = entryCount <= available;
        if (!complete)
        {
            fields.Warning(
                DiagnosticCodes.TruncatedPayload,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"The MP Index IFD declares {entryCount} entries but only {available} fit in the MPF payload."),
                tiff.Range(entriesStart, Math.Max(0, tiff.Length - entriesStart)));
        }

        var usable = Math.Min(entryCount, available);
        var shown = Math.Min(usable, context.Limits.MaxDataLines);
        if (usable > shown)
        {
            fields.Warning(
                DiagnosticCodes.LimitRecords,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"The MP Index IFD declares {usable} usable entries; only the first {shown} are read."),
                tiff.Range(entriesStart, usable * DirectoryEntryLength));
        }

        for (var index = 0; index < shown; index++)
        {
            context.ThrowIfCancellationRequested();
            var entryOffset = entriesStart + (index * DirectoryEntryLength);
            var tag = tiff.UInt16(entryOffset);
            var type = tiff.UInt16(entryOffset + 2);
            var count = tiff.UInt32(entryOffset + 4);
            var valueOrOffset = tiff.UInt32(entryOffset + 8);

            switch (tag)
            {
                case MpFVersionTag:
                    ParseVersion(fields, tiff, entryOffset, type, count, valueOrOffset);
                    break;
                case NumberOfImagesTag:
                    ParseImageCount(fields, tiff, entryOffset, type, count, valueOrOffset);
                    break;
                case MpEntryTag:
                    ParseEntryTable(context, fields, tiff, entryOffset, type, count, valueOrOffset);
                    break;
                default:
                    // Vendor extensions are legal here; keep the framing visible without guessing.
                    fields.Raw(
                        string.Create(CultureInfo.InvariantCulture, $"UnknownTag_0x{tag:X4}"),
                        string.Create(
                            CultureInfo.InvariantCulture,
                            $"{JpegMpfFormatting.FormatType(type)}, {count} component(s)"),
                        tiff.Range(entryOffset, DirectoryEntryLength));
                    break;
            }
        }

        if (complete)
        {
            ReportNextIfd(fields, tiff, entriesStart + (usable * DirectoryEntryLength));
        }
        else
        {
            fields.Note(
                "The MP Index IFD is truncated, so its next-IFD offset is unavailable.",
                tiff.Range(entriesStart, Math.Max(0, tiff.Length - entriesStart)));
        }
    }

    private static void ReportNextIfd(FieldList fields, MpfTiff tiff, int offset)
    {
        if (!tiff.Contains(offset, 4))
        {
            fields.Warning(
                DiagnosticCodes.TruncatedPayload,
                "The MP Index IFD is missing its four-byte next-IFD offset.",
                tiff.Range(offset, 0));
            return;
        }

        var next = tiff.UInt32(offset);
        fields.Raw("MPIndexIFD.NextIFDOffset", next, tiff.Range(offset, 4));
        if (next != 0)
        {
            // CIPA DC-007 puts the per-image MP Attribute IFD here. Those tags describe one image's
            // geometry, not the container framing, so they are left for a later task.
            fields.Note(
                "An MP Attribute IFD follows the MP Index IFD; it is not interpreted.",
                tiff.Range(offset, 4));
        }
    }

    private static void ParseVersion(
        FieldList fields,
        MpfTiff tiff,
        int entryOffset,
        ushort type,
        uint count,
        uint valueOrOffset)
    {
        var entryRange = tiff.Range(entryOffset, DirectoryEntryLength);
        if (count != 4)
        {
            fields.Warning(
                DiagnosticCodes.InvalidLength,
                $"MPFVersion declares {count} component(s); CIPA DC-007 defines four.",
                entryRange);
        }

        var length = (int)Math.Min(count, 4);
        if (!TryGetValueOffset(entryOffset, type, count, valueOrOffset, out var valueOffset)
            || !tiff.Contains(valueOffset, length))
        {
            fields.Warning(DiagnosticCodes.TruncatedPayload, "The MPFVersion value is outside the MPF payload.", entryRange);
            return;
        }

        fields.Raw("MPFVersion", TextDecoding.Display(tiff.Data.AsSpan(valueOffset, length), Encoding.ASCII), tiff.Range(valueOffset, length));
    }

    private static void ParseImageCount(
        FieldList fields,
        MpfTiff tiff,
        int entryOffset,
        ushort type,
        uint count,
        uint valueOrOffset)
    {
        var entryRange = tiff.Range(entryOffset, DirectoryEntryLength);
        if (type is not 3 and not 4)
        {
            fields.Warning(
                DiagnosticCodes.InvalidLength,
                $"NumberOfImages is stored as TIFF type {type}; CIPA DC-007 defines LONG or SHORT.",
                entryRange);
        }

        if (count != 1)
        {
            fields.Warning(
                DiagnosticCodes.InvalidLength,
                $"NumberOfImages declares {count} component(s); CIPA DC-007 defines exactly one.",
                entryRange);
        }

        if (!TryGetValueOffset(entryOffset, type, count, valueOrOffset, out var valueOffset))
        {
            fields.Warning(DiagnosticCodes.TruncatedPayload, "The NumberOfImages value is outside the MPF payload.", entryRange);
            return;
        }

        if (type == 3)
        {
            if (!tiff.Contains(valueOffset, 2))
            {
                fields.Warning(DiagnosticCodes.TruncatedPayload, "The NumberOfImages value is outside the MPF payload.", entryRange);
                return;
            }

            fields.Raw("NumberOfImages", tiff.UInt16(valueOffset), tiff.Range(valueOffset, 2));
            return;
        }

        if (!tiff.Contains(valueOffset, 4))
        {
            fields.Warning(DiagnosticCodes.TruncatedPayload, "The NumberOfImages value is outside the MPF payload.", entryRange);
            return;
        }

        fields.Raw("NumberOfImages", tiff.UInt32(valueOffset), tiff.Range(valueOffset, 4));
    }

    private static void ParseEntryTable(
        ParseContext context,
        FieldList fields,
        MpfTiff tiff,
        int entryOffset,
        ushort type,
        uint count,
        uint valueOrOffset)
    {
        var entryRange = tiff.Range(entryOffset, DirectoryEntryLength);
        var componentSize = JpegMpfFormatting.GetComponentSize(type);
        if (componentSize == 0)
        {
            fields.Warning(
                DiagnosticCodes.InvalidLength,
                $"MP Entry uses TIFF type {type}, which has no component size.",
                entryRange);
            return;
        }

        var totalLength = (long)componentSize * count;
        if (totalLength == 0 || totalLength % MpEntryLength != 0)
        {
            fields.Warning(
                DiagnosticCodes.InvalidLength,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"MP Entry declares {totalLength} byte(s); CIPA DC-007 defines 16 bytes per individual image."),
                entryRange);
            return;
        }

        if (!TryGetValueOffset(entryOffset, type, count, valueOrOffset, out var tableOffset)
            || !tiff.Contains(tableOffset, totalLength))
        {
            fields.Warning(DiagnosticCodes.TruncatedPayload, "The MP Entry table is outside the MPF payload.", entryRange);
            return;
        }

        var tableRange = tiff.Range(tableOffset, checked((int)totalLength));
        var imageCount = totalLength / MpEntryLength;
        fields.Raw(
            "MPEntry",
            string.Create(
                CultureInfo.InvariantCulture,
                $"{JpegMpfFormatting.FormatType(type)}, {totalLength} byte(s) ({imageCount} entr{(imageCount == 1 ? "y" : "ies")})"),
            entryRange);
        fields.Derived("<MPEntryCount>", imageCount, tableRange);

        var entries = (int)imageCount;
        if (entries > context.Limits.MaxDataLines)
        {
            fields.Warning(
                DiagnosticCodes.LimitRecords,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"The MP Entry table declares {entries} entries; only the first {context.Limits.MaxDataLines} are read."),
                tableRange);
            entries = context.Limits.MaxDataLines;
        }

        for (var index = 0; index < entries; index++)
        {
            context.ThrowIfCancellationRequested();
            WriteEntry(fields, tiff, tableOffset + (index * MpEntryLength), index);
        }
    }

    private static void WriteEntry(FieldList fields, MpfTiff tiff, int entryOffset, int index)
    {
        var key = string.Create(CultureInfo.InvariantCulture, $"MPEntry[{index}]");
        var attribute = tiff.UInt32(entryOffset);
        fields.Raw(
            key + ".Individual Image Attribute",
            $"0x{attribute:X8} ({JpegMpfFormatting.DescribeAttribute(attribute)})",
            tiff.Range(entryOffset, 4));
        fields.Raw(key + ".Individual Image Size", tiff.UInt32(entryOffset + 4), tiff.Range(entryOffset + 4, 4));
        var relative = tiff.UInt32(entryOffset + 8);
        fields.Raw(key + ".Individual Image Data Offset", relative, tiff.Range(entryOffset + 8, 4));
        fields.Raw(key + ".Dependent Image 1 Entry Number", tiff.UInt16(entryOffset + 12), tiff.Range(entryOffset + 12, 2));
        fields.Raw(key + ".Dependent Image 2 Entry Number", tiff.UInt16(entryOffset + 14), tiff.Range(entryOffset + 14, 2));

        // Offsets are relative to the MP Endian field. The first individual image is defined to have a
        // null offset because it is the image that carries this index.
        fields.Derived(
            $"<{key}.AbsoluteImageOffset>",
            relative == 0 ? "0 (first individual image)" : (tiff.Offset + relative).ToString(CultureInfo.InvariantCulture));
    }

    /// <summary>
    /// Locates a value inside the MPF payload: values of four bytes or fewer are stored inline in the
    /// directory entry, longer values are stored at an offset relative to the MP Endian field.
    /// </summary>
    private static bool TryGetValueOffset(
        int entryOffset,
        ushort type,
        uint count,
        uint valueOrOffset,
        out int valueOffset)
    {
        valueOffset = 0;
        var size = JpegMpfFormatting.GetComponentSize(type);
        if (size == 0)
        {
            return false;
        }

        var total = (long)size * count;
        if (total <= 0)
        {
            return false;
        }

        if (total <= 4)
        {
            valueOffset = entryOffset + 8;
            return true;
        }

        if (valueOrOffset > int.MaxValue)
        {
            return false;
        }

        valueOffset = (int)valueOrOffset;
        return true;
    }

    /// <summary>Bounded TIFF view over the whole MPF payload; every offset is payload-relative.</summary>
    private readonly struct MpfTiff(byte[] data, long offset, bool littleEndian)
    {
        public byte[] Data { get; } = data;
        public long Offset { get; } = offset;
        public bool LittleEndian { get; } = littleEndian;
        public int Length => Data.Length;

        public bool Contains(int offset, long length) =>
            offset >= 0 && length >= 0 && length <= Length - offset;

        public ushort UInt16(int offset) => LittleEndian
            ? BinaryPrimitives.ReadUInt16LittleEndian(Data.AsSpan(offset, 2))
            : BinaryPrimitives.ReadUInt16BigEndian(Data.AsSpan(offset, 2));

        public uint UInt32(int offset) => LittleEndian
            ? BinaryPrimitives.ReadUInt32LittleEndian(Data.AsSpan(offset, 4))
            : BinaryPrimitives.ReadUInt32BigEndian(Data.AsSpan(offset, 4));

        public SourceRange Range(int offset, int length) => new(Offset + offset, length);
    }
}
