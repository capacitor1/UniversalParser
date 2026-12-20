using System.Globalization;
using UniversalParser.Core.Binary;

namespace UniversalParser.Core.Formats.Gguf;

/// <summary>Display helpers for GGUF metadata values and tensor types.</summary>
internal static class GgufFormatting
{
    public static string FormatMetadataType(uint type) => GgufConstants.FormatMetadataType(type);

    public static string FormatTensorType(uint type) =>
        string.Create(CultureInfo.InvariantCulture, $"{type} ({GgufConstants.GetTypeName(type)})");

    /// <summary>Formats a scalar metadata value from its raw little/big-endian bytes.</summary>
    public static string FormatScalar(uint type, ReadOnlySpan<byte> bytes, bool littleEndian)
    {
        var order = littleEndian ? Endian.Little : Endian.Big;
        switch (type)
        {
            case GgufConstants.MetadataTypeUInt8:
                return bytes[0].ToString(CultureInfo.InvariantCulture);
            case GgufConstants.MetadataTypeInt8:
                return unchecked((sbyte)bytes[0]).ToString(CultureInfo.InvariantCulture);
            case GgufConstants.MetadataTypeUInt16:
                return ReadUInt16(bytes, order).ToString(CultureInfo.InvariantCulture);
            case GgufConstants.MetadataTypeInt16:
                return unchecked((short)ReadUInt16(bytes, order)).ToString(CultureInfo.InvariantCulture);
            case GgufConstants.MetadataTypeUInt32:
                return ReadUInt32(bytes, order).ToString(CultureInfo.InvariantCulture);
            case GgufConstants.MetadataTypeInt32:
                return unchecked((int)ReadUInt32(bytes, order)).ToString(CultureInfo.InvariantCulture);
            case GgufConstants.MetadataTypeUInt64:
                return ReadUInt64(bytes, order).ToString(CultureInfo.InvariantCulture);
            case GgufConstants.MetadataTypeInt64:
                return unchecked((long)ReadUInt64(bytes, order)).ToString(CultureInfo.InvariantCulture);
            case GgufConstants.MetadataTypeFloat32:
                return BitConverter.UInt32BitsToSingle((uint)ReadUInt32(bytes, order))
                    .ToString("R", CultureInfo.InvariantCulture);
            case GgufConstants.MetadataTypeFloat64:
                return BitConverter.UInt64BitsToDouble(ReadUInt64(bytes, order))
                    .ToString("R", CultureInfo.InvariantCulture);
            case GgufConstants.MetadataTypeBool:
                return bytes[0] switch
                {
                    0 => "false",
                    1 => "true",
                    _ => bytes[0].ToString(CultureInfo.InvariantCulture) + " (invalid bool)",
                };
            default:
                return HexFormatting.Format(bytes, 32);
        }
    }

    /// <summary>Formats a GGUF string prefix, decoding with the shared text policy.</summary>
    public static string FormatString(byte[] prefix, long length) => GgufReader.FormatString(prefix, length);

    /// <summary>Human-readable architecture summary used by the root node.</summary>
    public static string DescribeArchitecture(string? architecture) =>
        string.IsNullOrEmpty(architecture) ? "unknown" : architecture;

    private static ushort ReadUInt16(ReadOnlySpan<byte> bytes, Endian order) =>
        order == Endian.Little
            ? System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(bytes)
            : System.Buffers.Binary.BinaryPrimitives.ReadUInt16BigEndian(bytes);

    private static uint ReadUInt32(ReadOnlySpan<byte> bytes, Endian order) =>
        order == Endian.Little
            ? System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(bytes)
            : System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(bytes);

    private static ulong ReadUInt64(ReadOnlySpan<byte> bytes, Endian order) =>
        order == Endian.Little
            ? System.Buffers.Binary.BinaryPrimitives.ReadUInt64LittleEndian(bytes)
            : System.Buffers.Binary.BinaryPrimitives.ReadUInt64BigEndian(bytes);
}
