using System.Globalization;
using UniversalParser.Core.Binary;
using UniversalParser.Core.Model;
using UniversalParser.Core.Parsing;

#pragma warning disable IDE0060 // Uniform box-parser signature keeps the dispatcher simple.

namespace UniversalParser.Core.Formats.IsoBmff.Boxes;

/// <summary>
/// Canon camera private boxes found under QuickTime <c>udta</c> in MOV files. The layouts follow
/// ExifTool's QuickTime/Canon tables: CNCV is a compressor version string, CNDM is a tiny data
/// marker (FF D8 FF D9 in observed samples), and CNTH wraps a single CNDA JPEG thumbnail.
/// </summary>
internal static class CanonBoxes
{
    public static string Cncv(
        ParseContext context,
        FormatNode node,
        IsoBmffBoxHeader header,
        IsoBmffBoxReader data,
        FieldList fields)
    {
        var title = string.Create(CultureInfo.InvariantCulture, $"(Canon)CompressorVersion '{header.Type}'");
        var payload = data.ReadRemainingPrefix(context.Limits.MaxStringBytes, out var payloadLength, out var range);
        fields.Raw("CompressorVersion", IsoBmffFormatting.Display(IsoBmffFormatting.DecodeText(payload)), range);
        if (payloadLength > payload.Length)
        {
            fields.Warning(
                DiagnosticCodes.LimitString,
                $"The compressor version is {payloadLength} byte(s); only the first {payload.Length} are shown.",
                range);
        }

        return title;
    }

    public static string Cndm(
        ParseContext context,
        FormatNode node,
        IsoBmffBoxHeader header,
        IsoBmffBoxReader data,
        FieldList fields)
    {
        _ = context;
        var title = string.Create(CultureInfo.InvariantCulture, $"(Canon)DataMarker '{header.Type}'");
        var payload = data.ReadRemainingPrefix(64, out var payloadLength, out var range);
        fields.Raw("Data", IsoBmffFormatting.Hex(payload), range);
        fields.Derived("<PayloadLength>", payloadLength, range);
        if (payloadLength > payload.Length)
        {
            fields.Derived("<UnparsedLength>", payloadLength - payload.Length, range);
        }

        return title;
    }

    public static string Cnda(
        ParseContext context,
        FormatNode node,
        IsoBmffBoxHeader header,
        IsoBmffBoxReader data,
        FieldList fields)
    {
        _ = context;
        var title = string.Create(CultureInfo.InvariantCulture, $"(Canon)ThumbnailImage '{header.Type}'");
        fields.Derived("<JpegStreamLength>", data.Remaining, data.CurrentRange);
        fields.Note("Select a marker subnode of this thumbnail to inspect its fields.", node.Range);
        return title;
    }
}
