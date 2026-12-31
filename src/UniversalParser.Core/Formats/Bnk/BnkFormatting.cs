using System.Collections.Frozen;
using System.Globalization;
using System.Text;
using UniversalParser.Core.Model;

namespace UniversalParser.Core.Formats.Bnk;

/// <summary>Display names and identifiers for Wwise SoundBank chunks and HIRC objects.</summary>
internal static class BnkFormatting
{
    private static readonly FrozenDictionary<string, string> ChunkTitles = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["BKHD"] = "BankHeader",
        ["DIDX"] = "DataIndex",
        ["DATA"] = "DataSection",
        ["HIRC"] = "HircSection",
        ["STID"] = "StringTable",
        ["STMG"] = "GlobalSettings",
        ["INIT"] = "PluginList",
        ["ENVS"] = "EnvironmentSettings",
        ["FXPR"] = "EffectParameters",
        ["PLAT"] = "Platform",
        ["STCT"] = "StateTable",
        ["CNFG"] = "Config",
    }.ToFrozenDictionary(StringComparer.Ordinal);

    // Bank version 128 and later (the sample files are version 150).
    private static readonly FrozenDictionary<byte, string> HircTypeNames = new Dictionary<byte, string>()
    {
        [0x01] = "State",
        [0x02] = "Sound",
        [0x03] = "Action",
        [0x04] = "Event",
        [0x05] = "RandomSequenceContainer",
        [0x06] = "SwitchContainer",
        [0x07] = "ActorMixer",
        [0x08] = "Bus",
        [0x09] = "LayerContainer",
        [0x0A] = "MusicSegment",
        [0x0B] = "MusicTrack",
        [0x0C] = "MusicSwitchContainer",
        [0x0D] = "MusicPlaylistContainer",
        [0x0E] = "Attenuation",
        [0x0F] = "DialogueEvent",
        [0x10] = "FxShareSet",
        [0x11] = "FxCustom",
        [0x12] = "AuxiliaryBus",
        [0x13] = "LfoModulator",
        [0x14] = "EnvelopeModulator",
        [0x15] = "AudioDevice",
        [0x16] = "TimeModulator",
        [0x17] = "SidechainMix",
    }.ToFrozenDictionary();

    public static string DecodeFourCc(ReadOnlySpan<byte> bytes) => Encoding.Latin1.GetString(bytes);

    public static string FormatFourCc(string id) => RawIdentifier.FormatText(id);

    public static string FormatFourCc(ReadOnlySpan<byte> bytes) => RawIdentifier.FormatBytes(bytes);

    public static bool IsKnownChunk(string tag) => ChunkTitles.ContainsKey(tag);

    public static string ChunkTitle(string tag) =>
        ChunkTitles.TryGetValue(tag, out var title)
            ? string.Create(CultureInfo.InvariantCulture, $"{title} '{FormatFourCc(tag)}'")
            : string.Create(CultureInfo.InvariantCulture, $"UnknownChunk '{FormatFourCc(tag)}'");

    public static string HircTypeName(byte type) =>
        HircTypeNames.TryGetValue(type, out var name)
            ? name
            : string.Create(CultureInfo.InvariantCulture, $"HircObject0x{type:X2}");
}
