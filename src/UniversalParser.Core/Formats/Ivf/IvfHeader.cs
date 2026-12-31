namespace UniversalParser.Core.Formats.Ivf;

/// <summary>Decoded fixed 32-byte IVF file header.</summary>
internal readonly record struct IvfHeader(
    ushort Version,
    ushort HeaderLength,
    uint Codec,
    ushort Width,
    ushort Height,
    uint TimebaseDenominator,
    uint TimebaseNumerator,
    uint FrameCount,
    uint Unused);
