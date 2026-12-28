namespace UniversalParser.Core.Formats.BluRay;

/// <summary>
/// Blu-ray Disc BDMV navigation constants. Two files are covered: the playlist (<c>MPLS</c>) and the
/// clip-information file (<c>CLPI</c>). Both are big-endian and both start with an eight-byte type
/// indicator: four ASCII letters and four ASCII version digits.
/// </summary>
internal static class BluRayConstants
{
    /// <summary>Four ASCII letters + four version digits, for example <c>MPLS0200</c>.</summary>
    public const int TypeIndicatorLength = 8;

    /// <summary>
    /// <c>MPLS</c> header: type indicator, three <c>u32</c> section offsets (PlayList, PlayListMark,
    /// ExtensionData) and 20 reserved bytes, so the first section starts at offset 40.
    /// </summary>
    public const int PlayListOffsetCount = 3;
    public const int PlayListHeaderLength = TypeIndicatorLength + (PlayListOffsetCount * 4) + 20;

    /// <summary>
    /// <c>CLPI</c> header: type indicator, five <c>u32</c> section offsets (SequenceInfo, ProgramInfo,
    /// CPI, ClipMark, ExtensionData) and 12 reserved bytes, so ClipInfo starts at offset 40.
    /// </summary>
    public const int ClipInfoOffsetCount = 5;
    public const int ClipInfoHeaderLength = TypeIndicatorLength + (ClipInfoOffsetCount * 4) + 12;

    /// <summary>
    /// A mark entry is a fixed 14-byte record: reserved, mark type, PlayItem reference, time stamp,
    /// entry ES/PID and duration.
    /// </summary>
    public const int MarkLength = 14;

    /// <summary>Both mark tables begin with a <c>u32</c> length and a <c>u16</c> count.</summary>
    public const int MarkHeaderLength = 6;

    /// <summary>EP-map coarse entry: 18-bit fine id, 14-bit PTS and a 32-bit SPN, packed in 8 bytes.</summary>
    public const int CoarseEntryLength = 8;

    /// <summary>EP-map fine entry: angle flag, 3-bit end offset, 11-bit PTS and 17-bit SPN, in 4 bytes.</summary>
    public const int FineEntryLength = 4;

    public static ReadOnlySpan<byte> PlayListIndicator => "MPLS"u8;
    public static ReadOnlySpan<byte> ClipInfoIndicator => "HDMV"u8;

    /// <summary>A section address must point at or after the fixed header and inside the file.</summary>
    public static bool IsUsableOffset(long offset, long headerLength, long fileLength) =>
        offset >= headerLength && offset <= fileLength;
}
