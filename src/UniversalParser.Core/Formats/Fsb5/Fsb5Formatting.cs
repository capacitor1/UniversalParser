using System.Collections.Frozen;
using System.Globalization;

namespace UniversalParser.Core.Formats.Fsb5;

/// <summary>FMOD FSB5 codec, extra-chunk and sample-field naming.</summary>
internal static class Fsb5Formatting
{
    private static readonly uint[] SampleRates =
    [
        4000, 8000, 11000, 11025, 16000, 22050, 24000, 32000, 44100, 48000, 96000,
    ];

    private static readonly FrozenDictionary<uint, string> CodecNames = new Dictionary<uint, string>()
    {
        [0] = "None",
        [1] = "PCM8",
        [2] = "PCM16",
        [3] = "PCM24",
        [4] = "PCM32",
        [5] = "PCMFloat",
        [6] = "GCADPCM",
        [7] = "IMAADPCM",
        [8] = "VAG",
        [9] = "HEVAG",
        [10] = "XMA",
        [11] = "MPEG",
        [12] = "CELT",
        [13] = "ATRAC9",
        [14] = "XWMA",
        [15] = "Vorbis",
        [16] = "FADPCM",
        [17] = "Opus",
    }.ToFrozenDictionary();

    private static readonly FrozenDictionary<uint, string> ChunkTypeNames = new Dictionary<uint, string>()
    {
        [1] = "Channels",
        [2] = "Frequency",
        [3] = "Loop",
        [4] = "Comment",
        [5] = "Unknown32",
        [6] = "XMASeek",
        [7] = "DSPCoeff",
        [8] = "ATRAC9Config",
        [9] = "ATRAC9Config2",
        [10] = "XWMAConfig",
        [11] = "VorbisData",
        [13] = "PeakVolume",
        [14] = "VorbisLayerCount",
        [15] = "OpusDataSize",
    }.ToFrozenDictionary();

    public static string? CodecName(uint codec) =>
        CodecNames.TryGetValue(codec, out var name) ? name : null;

    public static string FormatCodec(uint codec) =>
        CodecName(codec) is { } name
            ? string.Create(CultureInfo.InvariantCulture, $"{codec} ({name})")
            : codec.ToString(CultureInfo.InvariantCulture);

    public static string FormatChunkType(uint type) =>
        ChunkTypeNames.TryGetValue(type, out var name)
            ? string.Create(CultureInfo.InvariantCulture, $"{type} ({name})")
            : type.ToString(CultureInfo.InvariantCulture);

    public static bool TryGetSampleRate(int index, out uint rate)
    {
        if (index >= 0 && index < SampleRates.Length)
        {
            rate = SampleRates[index];
            return true;
        }

        rate = 0;
        return false;
    }

    public static int ChannelsFromCode(int code) => code switch
    {
        0 => 1,
        1 => 2,
        2 => 6,
        3 => 8,
        _ => 1,
    };
}
