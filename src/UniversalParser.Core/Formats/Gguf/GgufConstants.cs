using System.Globalization;

namespace UniversalParser.Core.Formats.Gguf;

/// <summary>
/// GGUF constant tables (ggml-org/ggml <c>docs/gguf.md</c>). The authoritative source of the type
/// codes is <c>enum ggml_type</c> in <c>include/ggml.h</c>; the names and block layouts here mirror
/// the values the reference reader uses so tensor sizes can be computed without guessing.
/// </summary>
internal static class GgufConstants
{
    public const int MagicLength = 4;
    public const int HeaderLength = 24;
    public const uint Magic = 0x4655_4747; // "GGUF" in file order
    public const uint SupportedVersion = 3;
    public const uint DefaultAlignment = 32;

    public static ReadOnlySpan<byte> MagicBytes => "GGUF"u8;

    public const uint MetadataTypeUInt8 = 0;
    public const uint MetadataTypeInt8 = 1;
    public const uint MetadataTypeUInt16 = 2;
    public const uint MetadataTypeInt16 = 3;
    public const uint MetadataTypeUInt32 = 4;
    public const uint MetadataTypeInt32 = 5;
    public const uint MetadataTypeFloat32 = 6;
    public const uint MetadataTypeBool = 7;
    public const uint MetadataTypeString = 8;
    public const uint MetadataTypeArray = 9;
    public const uint MetadataTypeUInt64 = 10;
    public const uint MetadataTypeInt64 = 11;
    public const uint MetadataTypeFloat64 = 12;

    /// <summary>Fixed byte width of one scalar metadata value, or 0 for string/array.</summary>
    public static int ScalarWidth(uint type) => type switch
    {
        MetadataTypeUInt8 or MetadataTypeInt8 or MetadataTypeBool => 1,
        MetadataTypeUInt16 or MetadataTypeInt16 => 2,
        MetadataTypeUInt32 or MetadataTypeInt32 or MetadataTypeFloat32 => 4,
        MetadataTypeUInt64 or MetadataTypeInt64 or MetadataTypeFloat64 => 8,
        _ => 0,
    };

    public static string FormatMetadataType(uint type) => type switch
    {
        MetadataTypeUInt8 => "0 (uint8)",
        MetadataTypeInt8 => "1 (int8)",
        MetadataTypeUInt16 => "2 (uint16)",
        MetadataTypeInt16 => "3 (int16)",
        MetadataTypeUInt32 => "4 (uint32)",
        MetadataTypeInt32 => "5 (int32)",
        MetadataTypeFloat32 => "6 (float32)",
        MetadataTypeBool => "7 (bool)",
        MetadataTypeString => "8 (string)",
        MetadataTypeArray => "9 (array)",
        MetadataTypeUInt64 => "10 (uint64)",
        MetadataTypeInt64 => "11 (int64)",
        MetadataTypeFloat64 => "12 (float64)",
        _ => type.ToString(CultureInfo.InvariantCulture),
    };

    public static string GetTypeName(uint type) => type switch
    {
        0 => "F32",
        1 => "F16",
        2 => "Q4_0",
        3 => "Q4_1",
        6 => "Q5_0",
        7 => "Q5_1",
        8 => "Q8_0",
        9 => "Q8_1",
        10 => "Q2_K",
        11 => "Q3_K",
        12 => "Q4_K",
        13 => "Q5_K",
        14 => "Q6_K",
        15 => "Q8_K",
        16 => "IQ2_XXS",
        17 => "IQ2_XS",
        18 => "IQ3_XXS",
        19 => "IQ1_S",
        20 => "IQ4_NL",
        21 => "IQ3_S",
        22 => "IQ2_S",
        23 => "IQ4_XS",
        24 => "I8",
        25 => "I16",
        26 => "I32",
        27 => "I64",
        28 => "F64",
        29 => "IQ1_M",
        30 => "BF16",
        34 => "TQ1_0",
        35 => "TQ2_0",
        39 => "MXFP4",
        40 => "NVFP4",
        41 => "Q1_0",
        42 => "Q2_0",
        43 => "F8_E4M3",
        _ => "removed/reserved",
    };

    /// <summary>
    /// Elements per quantization block and bytes per block, mirroring <c>type_traits</c> in
    /// <c>ggml-common.h</c>. Unknown types return (0, 0) and the caller reports the byte size as
    /// unknown instead of guessing.
    /// </summary>
    public static (int Elements, double Bytes) BlockLayout(uint type) => type switch
    {
        0 => (1, 4),      // F32
        1 => (1, 2),      // F16
        2 => (32, 18),    // Q4_0
        3 => (32, 20),    // Q4_1
        6 => (32, 22),    // Q5_0
        7 => (32, 24),    // Q5_1
        8 => (32, 34),    // Q8_0
        9 => (32, 36),    // Q8_1
        10 => (256, 84),  // Q2_K
        11 => (256, 110), // Q3_K
        12 => (256, 144), // Q4_K
        13 => (256, 176), // Q5_K
        14 => (256, 210), // Q6_K
        15 => (256, 292), // Q8_K
        16 => (256, 66),  // IQ2_XXS
        17 => (256, 74),  // IQ2_XS
        18 => (256, 98),  // IQ3_XXS
        19 => (256, 50),  // IQ1_S
        20 => (32, 18),   // IQ4_NL
        21 => (256, 110), // IQ3_S
        22 => (256, 82),  // IQ2_S
        23 => (256, 136), // IQ4_XS
        24 => (1, 1),     // I8
        25 => (1, 2),     // I16
        26 => (1, 4),     // I32
        27 => (1, 8),     // I64
        28 => (1, 8),     // F64
        29 => (256, 56),  // IQ1_M
        30 => (1, 2),     // BF16
        34 => (256, 54),  // TQ1_0
        35 => (256, 66),  // TQ2_0
        39 => (32, 17),   // MXFP4
        41 => (128, 18),  // Q1_0
        42 => (64, 18),   // Q2_0
        43 => (1, 1),     // F8_E4M3
        _ => (0, 0),
    };

    /// <summary>Formats a per-element bit count derived from the block layout.</summary>
    public static string FormatBitsPerWeight(uint type)
    {
        var (elements, bytes) = BlockLayout(type);
        return elements == 0
            ? "unknown"
            : (bytes * 8 / elements).ToString("0.###", CultureInfo.InvariantCulture);
    }
}
