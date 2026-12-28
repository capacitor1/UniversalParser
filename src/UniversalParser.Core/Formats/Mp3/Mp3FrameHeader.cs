using System.Globalization;

namespace UniversalParser.Core.Formats.Mp3;

/// <summary>
/// One parsed 4-byte MPEG audio frame header. The struct carries the raw bit fields so callers can
/// emit them verbatim, plus the derived length information needed to walk the frame sequence.
/// </summary>
internal readonly record struct Mp3FrameHeader(
    long Offset,
    int Version,
    int Layer,
    bool HasCrc,
    int BitrateIndex,
    int SamplingIndex,
    bool Padding,
    bool IsPrivate,
    int ChannelMode,
    int ModeExtension,
    bool Copyright,
    bool Original,
    int Emphasis,
    int BitrateKbps,
    int SamplingFrequency,
    int FrameLength,
    int SamplesPerFrame)
{
    public bool IsMono => ChannelMode == 3;

    public bool IsFreeFormat => BitrateIndex == Mp3Constants.BitrateIndexFree;

    public int SideInformationLength => Mp3Constants.GetSideInformationLength(Version, IsMono);

    public double FrameDurationSeconds => SamplingFrequency > 0 ? (double)SamplesPerFrame / SamplingFrequency : 0;

    /// <summary>
    /// Reads and validates a frame header. Reserved version/layer/bitrate/sampling codes and
    /// free-format frames without a computable length are reported with <c>FrameLength == 0</c>;
    /// callers chain or stop the walk accordingly.
    /// </summary>
    public static bool TryRead(
        Binary.IRandomAccessSource source,
        long offset,
        long limit,
        out Mp3FrameHeader header)
    {
        ArgumentNullException.ThrowIfNull(source);
        header = default;
        if (limit - offset < Mp3Constants.FrameHeaderLength)
        {
            return false;
        }

        Span<byte> raw = stackalloc byte[Mp3Constants.FrameHeaderLength];
        if (Binary.SourceRead.ReadAtMost(source, offset, raw) < raw.Length)
        {
            return false;
        }

        var bits = (uint)(raw[0] << 24 | raw[1] << 16 | raw[2] << 8 | raw[3]);
        if ((bits >> 21) != Mp3Constants.SyncWord)
        {
            return false;
        }

        var version = (int)((bits >> 19) & 0x03);
        var layer = (int)((bits >> 17) & 0x03);
        var hasCrc = ((bits >> 16) & 0x01) == 0;
        var bitrateIndex = (int)((bits >> 12) & 0x0F);
        var samplingIndex = (int)((bits >> 10) & 0x03);
        var padding = ((bits >> 9) & 0x01) != 0;
        var isPrivate = ((bits >> 8) & 0x01) != 0;
        var channelMode = (int)((bits >> 6) & 0x03);
        var modeExtension = (int)((bits >> 4) & 0x03);
        var copyright = ((bits >> 3) & 0x01) != 0;
        var original = ((bits >> 2) & 0x01) != 0;
        var emphasis = (int)(bits & 0x03);

        // Reserved version/layer/bitrate/sampling codes mean this is not a decodable frame header.
        if (version == Mp3Constants.VersionReserved
            || layer == Mp3Constants.LayerReserved
            || bitrateIndex == Mp3Constants.BitrateIndexBad
            || samplingIndex == Mp3Constants.SamplingFrequencyReserved)
        {
            return false;
        }

        var bitrateKbps = Mp3Constants.GetBitrate(version, layer, bitrateIndex);
        var samplingFrequency = Mp3Constants.GetSamplingFrequency(version, samplingIndex);
        var frameLength = Mp3Constants.GetFrameLength(version, layer, bitrateKbps, samplingFrequency, padding ? 1 : 0);

        // Free-format frames carry no computable length. They are reported, never walked: the
        // caller stops the sequential scan instead of guessing a boundary.
        header = new Mp3FrameHeader(
            offset,
            version,
            layer,
            hasCrc,
            bitrateIndex,
            samplingIndex,
            padding,
            isPrivate,
            channelMode,
            modeExtension,
            copyright,
            original,
            emphasis,
            bitrateKbps,
            samplingFrequency,
            frameLength > 0 ? frameLength : 0,
            Mp3Constants.GetSamplesPerFrame(version, layer));
        return true;
    }

    /// <summary>
    /// True when two headers can belong to the same stream. Bitrate is allowed to change (VBR
    /// files), but the MPEG version, the layer and the sampling frequency cannot; requiring that
    /// makes a coincidental sync word pattern far less likely to be accepted as a frame chain.
    /// </summary>
    public bool IsSameStream(in Mp3FrameHeader other) =>
        Version == other.Version
        && Layer == other.Layer
        && SamplingFrequency == other.SamplingFrequency;

    /// <summary>
    /// True when the frame has a derivable length. Free-format frames (bitrate_index 0) and reserved
    /// index combinations do not, so they can never anchor a chain.
    /// </summary>
    public bool HasDerivableLength => FrameLength > 0;

    public static string FormatVersion(int version) => version switch
    {
        0 => "0 (MPEG 2.5)",
        2 => "2 (MPEG 2)",
        3 => "3 (MPEG 1)",
        _ => version.ToString(CultureInfo.InvariantCulture),
    };

    public static string FormatLayer(int layer) => layer switch
    {
        1 => "1 (Layer III)",
        2 => "2 (Layer II)",
        3 => "3 (Layer I)",
        _ => layer.ToString(CultureInfo.InvariantCulture),
    };

    public static string FormatChannelMode(int mode) => mode switch
    {
        0 => "0 (Stereo)",
        1 => "1 (Joint stereo)",
        2 => "2 (Dual channel)",
        3 => "3 (Single channel)",
        _ => mode.ToString(CultureInfo.InvariantCulture),
    };

    public static string FormatEmphasis(int emphasis) => emphasis switch
    {
        0 => "0 (None)",
        1 => "1 (50/15 ms)",
        2 => "2 (Reserved)",
        3 => "3 (CCIT J.17)",
        _ => emphasis.ToString(CultureInfo.InvariantCulture),
    };

    public static string FormatModeExtension(int layer, int mode, int extension) => layer switch
    {
        Mp3Constants.Layer1 or Mp3Constants.Layer2 => extension switch
        {
            0 => "0 (4 to 31)",
            1 => "1 (8 to 31)",
            2 => "2 (12 to 31)",
            3 => "3 (16 to 31)",
            _ => extension.ToString(CultureInfo.InvariantCulture),
        },
        _ => mode is 1 ? extension switch
        {
            0 => "0 (Intensity stereo off, MS stereo off)",
            1 => "1 (Intensity stereo on, MS stereo off)",
            2 => "2 (Intensity stereo off, MS stereo on)",
            3 => "3 (Intensity stereo on, MS stereo on)",
            _ => extension.ToString(CultureInfo.InvariantCulture),
        } : extension.ToString(CultureInfo.InvariantCulture),
    };
}
