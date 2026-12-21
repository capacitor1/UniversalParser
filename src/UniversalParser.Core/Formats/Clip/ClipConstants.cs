using System.Collections.Frozen;
using System.Globalization;

namespace UniversalParser.Core.Formats.Clip;

/// <summary>
/// CLIP STUDIO PAINT (.clip) constants. The format is not published by CELSYS; the values here come
/// from independent readers and the layout observed in real files. Every number in the container is
/// a big-endian unsigned integer unless noted.
/// </summary>
internal static class ClipConstants
{
    /// <summary>Root signature: <c>CSFCHUNK</c>.</summary>
    public static ReadOnlySpan<byte> FileMagic => "CSFCHUNK"u8;

    public const int FileHeaderLength = 24;
    public const int ChunkHeaderLength = 16;

    public const string HeadChunk = "CHNKHead";
    public const string ExternalChunk = "CHNKExta";
    public const string SqliteChunk = "CHNKSQLi";
    public const string FootChunk = "CHNKFoot";

    /// <summary>Prefix of every external id; the rest is 32 uppercase hex digits.</summary>
    public const string ExternalIdPrefix = "extrnlid";

    public const string BlockDataBeginLabel = "BlockDataBeginChunk";
    public const string BlockDataEndLabel = "BlockDataEndChunk";
    public const string BlockStatusLabel = "BlockStatus";
    public const string BlockCheckSumLabel = "BlockCheckSum";

    public static ReadOnlySpan<byte> BlockDataBeginLabelUtf16 => BlockDataBeginLabelBytes;

    private static readonly byte[] BlockDataBeginLabelBytes =
        System.Text.Encoding.BigEndianUnicode.GetBytes(BlockDataBeginLabel);

    /// <summary>Length of the fixed block-status/checksum field that follows the label.</summary>
    public const int BlockSummaryFieldLength = 12;

    public const int BlockTileAttributeLength = 12;

    /// <summary>Short label -> expected character count, used to recognise a block label cheaply.</summary>
    private static readonly FrozenDictionary<int, string> BlockLabels = new Dictionary<int, string>
    {
        [BlockDataBeginLabel.Length] = BlockDataBeginLabel,
        [BlockDataEndLabel.Length] = BlockDataEndLabel,
        [BlockStatusLabel.Length] = BlockStatusLabel,
        [BlockCheckSumLabel.Length] = BlockCheckSumLabel,
    }.ToFrozenDictionary();

    public static bool TryGetBlockLabel(int characterCount, out string label) =>
        BlockLabels.TryGetValue(characterCount, out label!);

    /// <summary>
    /// Number of bytes a block label occupies: a 32-bit character count followed by UTF-16BE units.
    /// </summary>
    public static int LabelLength(int characterCount) => 4 + (characterCount * 2);

    /// <summary>
    /// Compression signature of a tile payload. CSP writes zlib streams with the fastest setting, so
    /// <c>78 01</c> is what real files contain; the other two are accepted as zlib as well.
    /// </summary>
    public static bool IsZlibHeader(byte first, byte second) =>
        first == 0x78 && second is 0x01 or 0x5E or 0x9C or 0xDA;

    /// <summary>Chunk tag shown as a tree name.</summary>
    public static string ChunkTagName(ReadOnlySpan<byte> tag)
    {
        var text = System.Text.Encoding.Latin1.GetString(tag);
        return text switch
        {
            HeadChunk => "HeaderChunk",
            ExternalChunk => "ExternalChunk",
            SqliteChunk => "SqliteChunk",
            FootChunk => "FooterChunk",
            _ => "UnknownChunk",
        };
    }

    /// <summary>Tile attribute triple decoded from the twelve attribute bytes.</summary>
    public static string FormatTileAttributes(int channels, uint width, uint height) =>
        string.Create(CultureInfo.InvariantCulture, $"{channels} channel(s), {width}x{height}");
}
