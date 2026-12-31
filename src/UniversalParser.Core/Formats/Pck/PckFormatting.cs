using System.Globalization;

namespace UniversalParser.Core.Formats.Pck;

/// <summary>Display names and stable tokens for PCK tables and data entries.</summary>
internal static class PckFormatting
{
    public static string KindToken(PckEntryKind kind) => kind switch
    {
        PckEntryKind.Bank => "bank",
        PckEntryKind.Stream => "stream",
        _ => "external",
    };

    public static bool TryParseKindToken(string token, out PckEntryKind kind)
    {
        switch (token)
        {
            case "bank":
                kind = PckEntryKind.Bank;
                return true;
            case "stream":
                kind = PckEntryKind.Stream;
                return true;
            case "external":
                kind = PckEntryKind.External;
                return true;
            default:
                kind = default;
                return false;
        }
    }

    public static int EntrySize(PckEntryKind kind) => kind == PckEntryKind.External ? 24 : 20;

    public static string IndexNodeName(PckEntryKind kind) => kind switch
    {
        PckEntryKind.Bank => "BankIndex",
        PckEntryKind.Stream => "StreamIndex",
        _ => "ExternalIndex",
    };

    public static string IndexTitle(PckEntryKind kind) => IndexNodeName(kind);

    public static string IndexEntryName(PckEntryKind kind, int index) => kind switch
    {
        PckEntryKind.Bank => string.Create(CultureInfo.InvariantCulture, $"BankIndexEntry[{index}]"),
        PckEntryKind.Stream => string.Create(CultureInfo.InvariantCulture, $"StreamIndexEntry[{index}]"),
        _ => string.Create(CultureInfo.InvariantCulture, $"ExternalIndexEntry[{index}]"),
    };

    public static string IndexEntryTitle(PckEntryKind kind, ulong id) => kind switch
    {
        PckEntryKind.Bank => string.Create(CultureInfo.InvariantCulture, $"BankIndexEntry '0x{id:X8}'"),
        PckEntryKind.Stream => string.Create(CultureInfo.InvariantCulture, $"StreamIndexEntry '0x{id:X8}'"),
        _ => string.Create(CultureInfo.InvariantCulture, $"ExternalIndexEntry '0x{id:X16}'"),
    };

    public static string IndexEntryFallbackTitle(PckEntryKind kind) => kind switch
    {
        PckEntryKind.Bank => "BankIndexEntry",
        PckEntryKind.Stream => "StreamIndexEntry",
        _ => "ExternalIndexEntry",
    };

    public static string DataName(PckEntryKind kind, int index) => kind switch
    {
        PckEntryKind.Bank => string.Create(CultureInfo.InvariantCulture, $"Bank[{index}]"),
        PckEntryKind.Stream => string.Create(CultureInfo.InvariantCulture, $"Stream[{index}]"),
        _ => string.Create(CultureInfo.InvariantCulture, $"External[{index}]"),
    };

    public static string DataTitle(PckEntryKind kind, ulong id) => kind switch
    {
        PckEntryKind.Bank => string.Create(CultureInfo.InvariantCulture, $"Bank '0x{id:X8}'"),
        PckEntryKind.Stream => string.Create(CultureInfo.InvariantCulture, $"Stream '0x{id:X8}'"),
        _ => string.Create(CultureInfo.InvariantCulture, $"External '0x{id:X16}'"),
    };

    public static string DataFallbackTitle(PckEntryKind kind) => kind switch
    {
        PckEntryKind.Bank => "Bank",
        PckEntryKind.Stream => "Stream",
        _ => "External",
    };
}
