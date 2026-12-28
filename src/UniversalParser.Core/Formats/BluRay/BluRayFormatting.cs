using UniversalParser.Core.Model;

namespace UniversalParser.Core.Formats.BluRay;

/// <summary>
/// Display helpers shared by the Blu-ray playlist and clip-information parsers. Names follow the
/// BDA Read-Only Format tables (stream coding types 5.7, video formats 5-7, frame rates 5-8, audio
/// formats 5-10, audio rates 5-11); values the BDA does not define stay numeric.
/// </summary>
internal static class BluRayFormatting
{
    /// <summary>Raw identifier text with escapes for non-printable bytes.</summary>
    public static string FormatIdentifier(ReadOnlySpan<byte> bytes) => RawIdentifier.FormatBytes(bytes);

    /// <summary>Version digits kept verbatim, e.g. <c>0200</c>.</summary>
    public static string FormatVersion(ReadOnlySpan<byte> bytes) => FormatIdentifier(bytes);

    /// <summary>
    /// 45 kHz timestamp used by PlayItem IN/OUT and every mark time, in seconds with three decimals.
    /// The raw tick value keeps its own field.
    /// </summary>
    public static string FormatTicks(long ticks) =>
        (ticks / 45000d).ToString("0.000", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>PlayItem connection_condition: 1 non-seamless, 5/6 seamless.</summary>
    public static string FormatConnectionCondition(int value) => value switch
    {
        1 => "1 (non-seamless)",
        5 => "5 (seamless, close to previous)",
        6 => "6 (seamless, close to next)",
        _ => Number(value),
    };

    /// <summary>PlayItem still_mode.</summary>
    public static string FormatStillMode(int value) => value switch
    {
        0 => "0 (not still)",
        1 => "1 (still, still_time gives the duration)",
        2 => "2 (still until user action)",
        _ => Number(value),
    };

    /// <summary>Mark type shared by PlayListMark and ClipMark.</summary>
    public static string FormatMarkType(int value) => value switch
    {
        1 => "1 (entry mark)",
        2 => "2 (link point)",
        _ => Number(value),
    };

    /// <summary>AppInfoPlayList playback_type.</summary>
    public static string FormatPlaybackType(int value) => value switch
    {
        1 => "1 (standard play)",
        2 => "2 (random play)",
        3 => "3 (shuffle play)",
        _ => Number(value),
    };

    /// <summary>SubPath sub_path_type.</summary>
    public static string FormatSubPathType(int value) => value switch
    {
        1 => "1 (primary audio)",
        2 => "2 (primary PG)",
        3 => "3 (interactive graphics menu)",
        4 => "4 (text subtitle)",
        5 => "5 (out-of-mux synchronized audio)",
        6 => "6 (out-of-mux synchronized PG)",
        _ => Number(value),
    };

    /// <summary>ClipInfo clip_stream_type.</summary>
    public static string FormatClipStreamType(int value) => value switch
    {
        1 => "1 (transport stream)",
        2 => "2 (still image, MPEG-2)",
        3 => "3 (still image, MPEG-4 AVC)",
        _ => Number(value),
    };

    /// <summary>ClipInfo application_type.</summary>
    public static string FormatApplicationType(int value) => value switch
    {
        0 => "0 (reserved)",
        1 => "1 (main transport stream)",
        2 => "2 (main transport stream, sub-path)",
        3 => "3 (interactive graphics stream)",
        4 => "4 (text subtitle stream)",
        5 => "5 (reserved)",
        6 => "6 (sub-path of a text subtitle, carries fonts)",
        _ => Number(value),
    };

    /// <summary>STN / ProgramInfo stream_coding_type.</summary>
    public static string FormatCodingType(int value) => value switch
    {
        0x01 => "0x01 (MPEG-1 Video)",
        0x02 => "0x02 (MPEG-2 Video)",
        0x03 => "0x03 (MPEG-1 Audio)",
        0x04 => "0x04 (MPEG-2 Audio)",
        0x1B => "0x1B (MPEG-4 AVC)",
        0x20 => "0x20 (MVC dependent view)",
        0x24 => "0x24 (HEVC)",
        0x80 => "0x80 (LPCM)",
        0x81 => "0x81 (Dolby Digital)",
        0x82 => "0x82 (DTS)",
        0x83 => "0x83 (Dolby TrueHD)",
        0x84 => "0x84 (Dolby Digital Plus)",
        0x85 => "0x85 (DTS-HD High Resolution)",
        0x86 => "0x86 (DTS-HD Master Audio)",
        0x90 => "0x90 (Presentation Graphics)",
        0x91 => "0x91 (Interactive Graphics)",
        0x92 => "0x92 (Text Subtitle)",
        0xA1 => "0xA1 (secondary Dolby Digital)",
        0xA2 => "0xA2 (secondary DTS)",
        0xEA => "0xEA (VC-1)",
        _ => Hex(value),
    };

    /// <summary>STN stream_type: how the PID is addressed.</summary>
    public static string FormatStreamType(int value) => value switch
    {
        1 => "1 (primary)",
        2 => "2 (secondary, sub-clip)",
        3 => "3 (secondary, sub-path)",
        4 => "4 (secondary, sub-path and sub-clip)",
        _ => Number(value),
    };

    /// <summary>Video video_format (Table 5-7).</summary>
    public static string FormatVideoFormat(int value) => value switch
    {
        1 => "1 (480i)",
        2 => "2 (576i)",
        3 => "3 (480p)",
        4 => "4 (1080i)",
        5 => "5 (720p)",
        6 => "6 (1080p)",
        7 => "7 (576p)",
        8 => "8 (2160p)",
        _ => Number(value),
    };

    /// <summary>Video frame_rate (Table 5-8).</summary>
    public static string FormatFrameRate(int value) => value switch
    {
        1 => "1 (23.976 fps)",
        2 => "2 (24 fps)",
        3 => "3 (25 fps)",
        4 => "4 (29.97 fps)",
        6 => "6 (50 fps)",
        7 => "7 (59.94 fps)",
        _ => Number(value),
    };

    /// <summary>Video aspect_ratio (Table 5-9); the low nibble is reserved.</summary>
    public static string FormatAspectRatio(int value) => value switch
    {
        1 => "1 (4:3)",
        2 => "2 (16:9)",
        3 => "3 (2.21:1)",
        _ => Number(value),
    };

    /// <summary>Audio audio_format (Table 5-10).</summary>
    public static string FormatAudioFormat(int value) => value switch
    {
        1 => "1 (mono)",
        3 => "3 (stereo)",
        6 => "6 (5.1 channels)",
        12 => "12 (7.1 channels)",
        _ => Number(value),
    };

    /// <summary>Audio audio_rate (Table 5-11).</summary>
    public static string FormatAudioRate(int value) => value switch
    {
        1 => "1 (48 kHz)",
        2 => "2 (96 kHz)",
        3 => "3 (192 kHz)",
        4 => "4 (48/96 kHz)",
        5 => "5 (48/96/192 kHz)",
        12 => "12 (48 kHz, 192 kHz)",
        14 => "14 (48 kHz, 96 kHz)",
        _ => Number(value),
    };

    /// <summary>Three-letter language code, or a marker when the field is all zero.</summary>
    public static string FormatLanguage(ReadOnlySpan<byte> bytes) =>
        bytes.IndexOfAnyExcept((byte)0) < 0 ? "(none)" : FormatIdentifier(bytes);

    /// <summary>
    /// UO mask (8 bytes, MSB first). The mask disables user operations, so only set bits are named.
    /// </summary>
    public static string FormatUserOperationMask(ReadOnlySpan<byte> mask)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(mask.Length, 8);
        var names = new List<string>(8);
        AddIfSet(mask, 0, "menu_call", names);
        AddIfSet(mask, 1, "title_search", names);
        AddIfSet(mask, 2, "chapter_search", names);
        AddIfSet(mask, 3, "time_search", names);
        AddIfSet(mask, 4, "skip_to_next_point", names);
        AddIfSet(mask, 5, "skip_to_prev_point", names);
        AddIfSet(mask, 6, "play_firstplay", names);
        AddIfSet(mask, 7, "stop", names);
        AddIfSet(mask, 8, "pause_on", names);
        AddIfSet(mask, 9, "pause_off", names);
        AddIfSet(mask, 10, "still_off", names);
        AddIfSet(mask, 11, "forward", names);
        AddIfSet(mask, 12, "backward", names);
        AddIfSet(mask, 13, "resume", names);
        AddIfSet(mask, 14, "move_up", names);
        AddIfSet(mask, 15, "move_down", names);
        AddIfSet(mask, 16, "move_left", names);
        AddIfSet(mask, 17, "move_right", names);
        AddIfSet(mask, 18, "select", names);
        AddIfSet(mask, 19, "activate", names);
        AddIfSet(mask, 20, "select_and_activate", names);
        AddIfSet(mask, 21, "primary_audio_change", names);
        AddIfSet(mask, 23, "angle_change", names);
        AddIfSet(mask, 24, "popup_on", names);
        AddIfSet(mask, 25, "popup_off", names);
        AddIfSet(mask, 26, "pg_enable_disable", names);
        AddIfSet(mask, 27, "pg_change", names);
        AddIfSet(mask, 28, "secondary_video_enable_disable", names);
        AddIfSet(mask, 29, "secondary_video_change", names);
        AddIfSet(mask, 30, "secondary_audio_enable_disable", names);
        AddIfSet(mask, 31, "secondary_audio_change", names);
        AddIfSet(mask, 33, "pip_pg_change", names);
        return names.Count == 0 ? "none" : string.Join(" | ", names);
    }

    private static void AddIfSet(ReadOnlySpan<byte> mask, int bit, string name, List<string> names)
    {
        if ((mask[bit >> 3] & (0x80 >> (bit & 7))) != 0)
        {
            names.Add(name);
        }
    }

    private static string Number(int value) =>
        value.ToString(System.Globalization.CultureInfo.InvariantCulture);

    private static string Hex(int value) =>
        string.Create(System.Globalization.CultureInfo.InvariantCulture, $"0x{value:X2}");
}
