namespace UniversalParser.Core.Formats.Pck;

internal enum PckEntryKind
{
    Bank,
    Stream,
    External,
}

/// <summary>One row of a PCK bank, stream or external lookup table.</summary>
internal readonly record struct PckEntry(
    PckEntryKind Kind,
    int Index,
    ulong Id,
    uint BlockSize,
    uint Size,
    uint StartBlock,
    uint LanguageId,
    long TableEntryOffset);
