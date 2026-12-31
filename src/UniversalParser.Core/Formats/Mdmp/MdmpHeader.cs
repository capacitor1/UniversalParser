namespace UniversalParser.Core.Formats.Mdmp;

/// <summary>Decoded fixed 32-byte MINIDUMP_HEADER fields.</summary>
internal readonly record struct MdmpHeader(
    uint Version,
    uint NumberOfStreams,
    uint StreamDirectoryRva,
    uint CheckSum,
    uint TimeDateStamp,
    ulong Flags);
