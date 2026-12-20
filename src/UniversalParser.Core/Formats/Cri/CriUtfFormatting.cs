using System.Globalization;
using UniversalParser.Core.Formatting;
using UniversalParser.Core.Model;

namespace UniversalParser.Core.Formats.Cri;

/// <summary>Display helpers for CRI tables and USM stream enumerations.</summary>
internal static class CriUtfFormatting
{
    public static string FormatText(ReadOnlySpan<byte> bytes) => TextDecoding.DisplayPredicted(bytes);

    /// <summary>Formats one @UTF cell using the schema type that produced it.</summary>
    public static string FormatValue(in CriUtfValue value, byte[] strings)
    {
        if (!value.IsValid)
        {
            return "invalid";
        }

        switch (value.Type)
        {
            case CriUtfType.SInt8:
                return ((sbyte)value.Integer).ToString(CultureInfo.InvariantCulture);
            case CriUtfType.SInt16:
                return ((short)value.Integer).ToString(CultureInfo.InvariantCulture);
            case CriUtfType.SInt32:
                return ((int)value.Integer).ToString(CultureInfo.InvariantCulture);
            case CriUtfType.SInt64:
                return ((long)value.Integer).ToString(CultureInfo.InvariantCulture);
            case CriUtfType.Single:
                return BitConverter.UInt32BitsToSingle((uint)value.Integer)
                    .ToString("R", CultureInfo.InvariantCulture);
            case CriUtfType.Double:
                return BitConverter.UInt64BitsToDouble(value.Integer)
                    .ToString("R", CultureInfo.InvariantCulture);
            case CriUtfType.String:
                return CriUtfTable.ReadString(strings, (int)value.TextOffset);
            case CriUtfType.Data:
                return string.Create(CultureInfo.InvariantCulture, $"<data:{value.DataLength}>");
            case CriUtfType.UInt128:
                return "128-bit value";
            default:
                return value.Integer.ToString(CultureInfo.InvariantCulture);
        }
    }

    /// <summary>USM chunk signature as four printable characters, escaping anything else.</summary>
    public static string FormatChunkId(ReadOnlySpan<byte> id) => RawIdentifier.FormatBytes(id);

    /// <summary>USM chunk payload type (offset 0x0E).</summary>
    public static string FormatChunkType(ushort type) => type switch
    {
        0 => "0 (Data)",
        1 => "1 (Header)",
        2 => "2 (Comment)",
        3 => "3 (Seek info)",
        _ => type.ToString(CultureInfo.InvariantCulture),
    };

    /// <summary>USM stream table <c>stmid</c> value.</summary>
    public static string FormatStreamId(uint id) => id switch
    {
        CriUsmConstants.StreamIdVideo => "1079199318 (@SFV)",
        CriUsmConstants.StreamIdAudio => "1079199297 (@SFA)",
        CriUsmConstants.StreamIdAlpha => "1079199299 (@ALP)",
        CriUsmConstants.StreamIdSubtitles => "1079199316 (@SBT)",
        0 => "0 (container)",
        _ => id.ToString(CultureInfo.InvariantCulture),
    };

    /// <summary>USM <c>audio_codec</c> value.</summary>
    public static string FormatAudioCodec(int codec) => codec switch
    {
        2 => "2 (ADX)",
        4 => "4 (HCA)",
        _ => codec.ToString(CultureInfo.InvariantCulture),
    };

    /// <summary>USM <c>mpeg_codec</c> value.</summary>
    public static string FormatVideoCodec(int codec) => codec switch
    {
        1 => "1 (MPEG-1 Video)",
        2 => "2 (MPEG-2 Video)",
        4 => "4 (MPEG-4 AVC/H.264)",
        5 => "5 (H.264)",
        6 => "6 (Sofdec1)",
        9 => "9 (VP9)",
        _ => codec.ToString(CultureInfo.InvariantCulture),
    };

    /// <summary>USM <c>alpha_type</c> value.</summary>
    public static string FormatAlphaType(uint type) => type switch
    {
        0 => "0 (None)",
        1 => "1 (Sofdec2 alpha)",
        2 => "2 (VP9 alpha)",
        _ => type.ToString(CultureInfo.InvariantCulture),
    };
}

/// <summary>USM/CRI constants from the public community documentation of Sofdec2.</summary>
internal static class CriUsmConstants
{
    public const int ChunkHeaderLength = 0x18;
    public const int ChunkAlignment = 0x20;

    public const uint StreamIdVideo = 1079199318;
    public const uint StreamIdAudio = 1079199297;
    public const uint StreamIdAlpha = 1079199299;
    public const uint StreamIdSubtitles = 1079199316;

    public const ushort ChunkTypeData = 0;
    public const ushort ChunkTypeHeader = 1;
    public const ushort ChunkTypeComment = 2;
    public const ushort ChunkTypeSeek = 3;

    public static ReadOnlySpan<byte> CridSignature => "CRID"u8;

    public static ReadOnlySpan<byte> VideoSignature => "@SFV"u8;

    public static ReadOnlySpan<byte> AudioSignature => "@SFA"u8;

    public static ReadOnlySpan<byte> AlphaSignature => "@ALP"u8;

    public static ReadOnlySpan<byte> SubtitlesSignature => "@SBT"u8;

    /// <summary>True for the four stream chunk signatures; CRID is the container header.</summary>
    public static bool IsStreamChunk(ReadOnlySpan<byte> id) =>
        id.SequenceEqual(VideoSignature)
        || id.SequenceEqual(AudioSignature)
        || id.SequenceEqual(AlphaSignature)
        || id.SequenceEqual(SubtitlesSignature);

    /// <summary>Tree name for one stream chunk signature.</summary>
    public static string GetChunkName(ReadOnlySpan<byte> id)
    {
        if (id.SequenceEqual(CridSignature))
        {
            return "CridHeader";
        }

        if (id.SequenceEqual(VideoSignature))
        {
            return "VideoChunk";
        }

        if (id.SequenceEqual(AudioSignature))
        {
            return "AudioChunk";
        }

        if (id.SequenceEqual(AlphaSignature))
        {
            return "AlphaChunk";
        }

        return id.SequenceEqual(SubtitlesSignature) ? "SubtitlesChunk" : "UnknownChunk";
    }
}
