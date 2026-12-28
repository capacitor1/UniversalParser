namespace UniversalParser.Core.Formats.Mp3;

/// <summary>
/// MPEG audio (MP3) constant tables from ISO/IEC 11172-3 §2.4.2.3 and ISO/IEC 13818-3 §2.4.2.3.
/// Values are the specification's own enumerations, not display labels.
/// </summary>
internal static class Mp3Constants
{
    public const int FrameHeaderLength = 4;
    public const int CrcLength = 2;
    public const int Id3v2HeaderLength = 10;
    public const int Id3v2FooterLength = 10;
    public const int Id3v1Length = 128;
    public const int Id3v1ExtendedLength = 227;
    public const int ApeFooterLength = 32;

    /// <summary>
    /// Consecutive frame headers that must agree before a probe accepts the file as MPEG audio.
    /// Three is the smallest count that still rejects a single accidental sync word followed by
    /// unrelated data; it is an enumeration, not a data-size limit.
    /// </summary>
    public const int RequiredChainLength = 3;

    /// <summary>11-bit frame syncword, kept as the top bits of the first header byte.</summary>
    public const int SyncWord = 0x7FF;

    // version bits (ID): 0 = MPEG 2.5, 1 = reserved, 2 = MPEG 2, 3 = MPEG 1.
    public const int VersionReserved = 1;

    // layer bits: 0 = reserved, 1 = Layer III, 2 = Layer II, 3 = Layer I.
    public const int LayerReserved = 0;

    public const int LsfMpeg25 = 0;
    public const int LsfMpeg2 = 2;
    public const int LsfMpeg1 = 3;

    public const int Layer3 = 1;
    public const int Layer2 = 2;
    public const int Layer1 = 3;

    // bitrate_index 0 = free format, 15 = bad. Both stop the frame scan.
    public const int BitrateIndexFree = 0;
    public const int BitrateIndexBad = 15;

    public const int SamplingFrequencyReserved = 3;

    public static ReadOnlySpan<byte> Id3v2Identifier => "ID3"u8;

    public static ReadOnlySpan<byte> Id3v1Identifier => "TAG"u8;

    public static ReadOnlySpan<byte> Id3v1ExtendedIdentifier => "TAG+"u8;

    public static ReadOnlySpan<byte> ApeIdentifier => "APETAGEX"u8;

    public static ReadOnlySpan<byte> XingIdentifier => "Xing"u8;

    public static ReadOnlySpan<byte> InfoIdentifier => "Info"u8;

    public static ReadOnlySpan<byte> VbriIdentifier => "VBRI"u8;

    /// <summary>MPEG-1 Layer I/II/III bitrate in kbit/s, indexed by bitrate_index.</summary>
    private static readonly int[] Mpeg1Layer1Bitrates =
        [-1, 32, 64, 96, 128, 160, 192, 224, 256, 288, 320, 352, 384, 416, 448, -1];

    private static readonly int[] Mpeg1Layer2Bitrates =
        [-1, 32, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320, 384, -1];

    private static readonly int[] Mpeg1Layer3Bitrates =
        [-1, 32, 40, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320, -1];

    /// <summary>MPEG-2/2.5 Layer I bitrate in kbit/s.</summary>
    private static readonly int[] LsfLayer1Bitrates =
        [-1, 32, 48, 56, 64, 80, 96, 112, 128, 144, 160, 176, 192, 224, 256, -1];

    /// <summary>MPEG-2/2.5 Layer II and Layer III bitrate in kbit/s.</summary>
    private static readonly int[] LsfLayer23Bitrates =
        [-1, 8, 16, 24, 32, 40, 48, 56, 64, 80, 96, 112, 128, 144, 160, -1];

    private static readonly int[] Mpeg1SamplingFrequencies = [44100, 48000, 32000, -1];

    private static readonly int[] Mpeg2SamplingFrequencies = [22050, 24000, 16000, -1];

    private static readonly int[] Mpeg25SamplingFrequencies = [11025, 12000, 8000, -1];

    public static bool IsMpeg1(int version) => version == LsfMpeg1;

    /// <summary>Bitrate in kbit/s for one header, or -1 for free/bad indices.</summary>
    public static int GetBitrate(int version, int layer, int bitrateIndex)
    {
        if (bitrateIndex is BitrateIndexFree or BitrateIndexBad)
        {
            return -1;
        }

        var table = IsMpeg1(version)
            ? layer switch
            {
                Layer1 => Mpeg1Layer1Bitrates,
                Layer2 => Mpeg1Layer2Bitrates,
                _ => Mpeg1Layer3Bitrates,
            }
            : layer == Layer1 ? LsfLayer1Bitrates : LsfLayer23Bitrates;
        return table[bitrateIndex];
    }

    /// <summary>Sampling frequency in Hz, or -1 for the reserved code.</summary>
    public static int GetSamplingFrequency(int version, int samplingIndex) =>
        (version switch
        {
            LsfMpeg1 => Mpeg1SamplingFrequencies,
            LsfMpeg2 => Mpeg2SamplingFrequencies,
            _ => Mpeg25SamplingFrequencies,
        })[samplingIndex];

    /// <summary>PCM samples carried by one frame (§2.4.2.3, Table 2-B / Table 2-C).</summary>
    public static int GetSamplesPerFrame(int version, int layer) => layer switch
    {
        Layer1 => 384,
        Layer2 => 1152,
        _ => IsMpeg1(version) ? 1152 : 576,
    };

    /// <summary>
    /// Frame length in bytes including the 4-byte header. Layer I uses 4-byte slots; Layer II/III
    /// use 144 or 72 bytes per 1152/576 samples.
    /// </summary>
    public static int GetFrameLength(int version, int layer, int bitrateKbps, int samplingFrequency, int padding)
    {
        if (bitrateKbps <= 0 || samplingFrequency <= 0)
        {
            return -1;
        }

        var bitrate = (long)bitrateKbps * 1000;
        return layer switch
        {
            Layer1 => (int)((12 * bitrate / samplingFrequency + padding) * 4),
            Layer2 => (int)(144 * bitrate / samplingFrequency + padding),
            _ => (int)((IsMpeg1(version) ? 144 : 72) * bitrate / samplingFrequency + padding),
        };
    }

    /// <summary>
    /// Distance from the frame header to the optional Xing/Info/VBRI marker. It is the side
    /// information size, which depends on version and channel mode.
    /// </summary>
    public static int GetSideInformationLength(int version, bool mono) =>
        IsMpeg1(version) ? (mono ? 17 : 32) : (mono ? 9 : 17);
}
