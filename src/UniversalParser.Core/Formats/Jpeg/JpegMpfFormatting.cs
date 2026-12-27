using System.Collections.Frozen;
using System.Globalization;

namespace UniversalParser.Core.Formats.Jpeg;

/// <summary>
/// CIPA DC-007 (Multi-Picture Format) enumerations. Names follow the tag and type names used by the
/// published standard and by ExifTool's MPF tables; unknown codes stay numeric so a file cannot make
/// the field list claim a meaning.
/// </summary>
internal static class JpegMpfFormatting
{
    private static readonly FrozenDictionary<ushort, string> TagNames = new Dictionary<ushort, string>()
    {
        [0xB000] = "MPFVersion",
        [0xB001] = "NumberOfImages",
        [0xB002] = "MPEntry",
        [0xB003] = "ImageUIDList",
        [0xB004] = "TotalFrames",
        [0xB101] = "MPIndividualNum",
        [0xB201] = "PanOrientation",
        [0xB202] = "PanOverlap_H",
        [0xB203] = "PanOverlap_V",
        [0xB204] = "BaseViewpointNum",
        [0xB205] = "ConvergenceAngle",
        [0xB206] = "BaselineLength",
        [0xB207] = "VerticalDivergence",
        [0xB208] = "AxisDistance_X",
        [0xB209] = "AxisDistance_Y",
        [0xB20A] = "AxisDistance_Z",
        [0xB20B] = "YawAngle",
        [0xB20C] = "PitchAngle",
        [0xB20D] = "RollAngle",
    }.ToFrozenDictionary();

    /// <summary>MP Type Code, the low 24 bits of the Individual Image Attribute (Table 4).</summary>
    private static readonly FrozenDictionary<uint, string> TypeCodes = new Dictionary<uint, string>()
    {
        [0x000000] = "Undefined",
        [0x010001] = "Large Thumbnail (VGA equivalent)",
        [0x010002] = "Large Thumbnail (full HD equivalent)",
        [0x010003] = "Large Thumbnail (4K equivalent)",
        [0x010004] = "Large Thumbnail (8K equivalent)",
        [0x010005] = "Large Thumbnail (16K equivalent)",
        [0x020001] = "Multi-frame Panorama",
        [0x020002] = "Multi-frame Disparity",
        [0x020003] = "Multi-angle",
        [0x030000] = "Baseline MP Primary Image",
        [0x040000] = "Original Preservation Image",
        [0x050000] = "Gain Map Image",
    }.ToFrozenDictionary();

    public static string DescribeTag(ushort tag) =>
        TagNames.TryGetValue(tag, out var name) ? name : "unknown MPF tag";

    /// <summary>TIFF field types, named as in TIFF 6.0; the number stays in front.</summary>
    public static string FormatType(ushort type) => type switch
    {
        1 => "1 (BYTE)",
        2 => "2 (ASCII)",
        3 => "3 (SHORT)",
        4 => "4 (LONG)",
        5 => "5 (RATIONAL)",
        6 => "6 (SBYTE)",
        7 => "7 (UNDEFINED)",
        8 => "8 (SSHORT)",
        9 => "9 (SLONG)",
        10 => "10 (SRATIONAL)",
        11 => "11 (FLOAT)",
        12 => "12 (DOUBLE)",
        _ => type.ToString(CultureInfo.InvariantCulture),
    };

    /// <summary>Component size in bytes, or 0 for a type MPF does not use.</summary>
    public static int GetComponentSize(ushort type) => type switch
    {
        1 or 2 or 6 or 7 => 1,
        3 or 8 => 2,
        4 or 9 or 11 => 4,
        5 or 10 or 12 => 8,
        _ => 0,
    };

    /// <summary>
    /// Individual Image Attribute: three flag bits above the 24-bit MP Type Code (Figure 8).
    /// Flags and type are shown together because the attribute is one original LONG value.
    /// </summary>
    public static string DescribeAttribute(uint attribute)
    {
        var parts = new List<string>(5);
        if ((attribute & 0x8000_0000) != 0)
        {
            parts.Add("dependent parent image");
        }

        if ((attribute & 0x4000_0000) != 0)
        {
            parts.Add("dependent child image");
        }

        if ((attribute & 0x2000_0000) != 0)
        {
            parts.Add("representative image");
        }

        var format = (attribute >> 24) & 0x07;
        parts.Add(format == 0
            ? "JPEG"
            : string.Create(CultureInfo.InvariantCulture, $"format {format}"));

        var type = attribute & 0x00FF_FFFF;
        parts.Add(TypeCodes.TryGetValue(type, out var name)
            ? name
            : string.Create(CultureInfo.InvariantCulture, $"MP type 0x{type:X6}"));

        return string.Join(", ", parts);
    }
}
