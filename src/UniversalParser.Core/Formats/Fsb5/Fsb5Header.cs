namespace UniversalParser.Core.Formats.Fsb5;

/// <summary>Decoded scalar fields of the fixed FSB5 base header.</summary>
internal readonly record struct Fsb5Header(
    uint Version,
    uint SampleCount,
    uint SampleHeadersSize,
    uint NameTableSize,
    uint SampleDataSize,
    uint Codec,
    uint Reserved,
    uint Flags,
    uint Unknown1,
    uint Unknown2,
    int BaseHeaderSize);
