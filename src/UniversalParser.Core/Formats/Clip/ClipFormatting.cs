using System.Globalization;

namespace UniversalParser.Core.Formats.Clip;

/// <summary>
/// Display helpers for the CLIP container. Values the format does not document are shown as raw
/// numbers; no meaning is invented for them.
/// </summary>
internal static class ClipFormatting
{
    /// <summary>
    /// Formats the opaque 16-byte file identifier. It is laid out like a UUID but the format does not
    /// declare it as one, so the bytes are shown as hex without claiming a field layout.
    /// </summary>
    public static string FormatFileIdentifier(ReadOnlySpan<byte> bytes) =>
        bytes.IsEmpty ? string.Empty : Convert.ToHexString(bytes);

    /// <summary>
    /// Formats the two leading bytes of a zlib stream. Only the signature is shown: the stream is
    /// never inflated, so the compression settings cannot be verified from it.
    /// </summary>
    public static string FormatZlibHeader(ReadOnlySpan<byte> bytes) =>
        bytes.Length >= 2 ? string.Create(CultureInfo.InvariantCulture, $"{bytes[0]:X2} {bytes[1]:X2}") : string.Empty;
}
