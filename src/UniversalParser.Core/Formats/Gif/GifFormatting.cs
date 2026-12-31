using System.Globalization;

namespace UniversalParser.Core.Formats.Gif;

/// <summary>GIF version signatures, packed-field descriptions and extension names.</summary>
internal static class GifFormatting
{
    public const string Signature87a = "GIF87a";
    public const string Signature89a = "GIF89a";

    public static bool IsKnownExtension(byte label) => label is 0x01 or 0xF9 or 0xFE or 0xFF;

    public static string ExtensionName(byte label) => label switch
    {
        0x01 => "PlainTextExtension",
        0xF9 => "GraphicControlExtension",
        0xFE => "CommentExtension",
        0xFF => "ApplicationExtension",
        _ => "UnknownExtension",
    };

    public static string ExtensionTitle(byte label) =>
        string.Create(CultureInfo.InvariantCulture, $"{ExtensionName(label)} '0x{label:X2}'");

    public static string FormatScreenPacked(byte packed)
    {
        var gct = (packed & 0x80) != 0;
        var colorResolution = ((packed >> 4) & 0x07) + 1;
        var sort = (packed & 0x08) != 0;
        var entries = 1 << ((packed & 0x07) + 1);
        return string.Create(
            CultureInfo.InvariantCulture,
            $"0x{packed:X2} (GCT={(gct ? "yes" : "no")}, colorResolution={colorResolution}, sort={(sort ? "yes" : "no")}, gctEntries={entries})");
    }

    public static string FormatImagePacked(byte packed)
    {
        var lct = (packed & 0x80) != 0;
        var interlace = (packed & 0x40) != 0;
        var sort = (packed & 0x20) != 0;
        var reserved = (packed >> 3) & 0x03;
        var entries = 1 << ((packed & 0x07) + 1);
        return string.Create(
            CultureInfo.InvariantCulture,
            $"0x{packed:X2} (LCT={(lct ? "yes" : "no")}, interlace={(interlace ? "yes" : "no")}, sort={(sort ? "yes" : "no")}, reserved={reserved}, lctEntries={entries})");
    }

    public static string FormatGraphicControlPacked(byte packed)
    {
        var disposal = (packed >> 2) & 0x07;
        var userInput = (packed & 0x02) != 0;
        var transparent = (packed & 0x01) != 0;
        return string.Create(
            CultureInfo.InvariantCulture,
            $"0x{packed:X2} (disposal={disposal}, userInput={(userInput ? "yes" : "no")}, transparent={(transparent ? "yes" : "no")})");
    }
}
