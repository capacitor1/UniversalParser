using System.Buffers.Binary;
using System.Globalization;
using UniversalParser.Core.Model;

namespace UniversalParser.Core.Formats.Ivf;

/// <summary>Codec FourCC formatting for IVF file headers.</summary>
internal static class IvfFormatting
{
    public static string FormatCodec(uint codec)
    {
        Span<byte> bytes = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, codec);
        return RawIdentifier.FormatBytes(bytes);
    }

    public static string? CodecName(uint codec)
    {
        Span<byte> bytes = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, codec);
        if (bytes.SequenceEqual("VP80"u8))
        {
            return "VP8";
        }

        if (bytes.SequenceEqual("VP90"u8))
        {
            return "VP9";
        }

        if (bytes.SequenceEqual("AV01"u8))
        {
            return "AV1";
        }

        return null;
    }

    public static string? FormatFrameRate(uint denominator, uint numerator)
    {
        if (denominator == 0 || numerator == 0)
        {
            return null;
        }

        return ((double)denominator / numerator).ToString("0.###", CultureInfo.InvariantCulture);
    }

    public static string FormatCodecWithName(uint codec)
    {
        var raw = FormatCodec(codec);
        var name = CodecName(codec);
        return name is null ? raw : $"{raw} ({name})";
    }
}
