using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Globalization;
using UniversalParser.Core.Binary;
using UniversalParser.Core.Model;
using UniversalParser.Core.Parsing;

namespace UniversalParser.Core.Formats.Clip;

/// <summary>
/// Builds the CLIP tree: the 24-byte root header, one node per top-level chunk, the metadata database
/// summary, and the tile structure of every external chunk whose payload is a block container.
/// Chunk bodies are located by their declared lengths, never by scanning for signatures, so an
/// embedded signature inside a tile cannot move the walk.
/// </summary>
internal sealed class ClipDocumentParser
{
    internal const string RootStableId = "clip-root";
    internal const string HeadStableId = "clip:head";
    internal const string FileHeaderStableId = "clip:file-header";
    internal const string SqliteStableId = "clip:sqlite";
    internal const string FootStableId = "clip:foot";

    private readonly ParseContext _context;
    private readonly IRandomAccessSource _source;
    private readonly DiagnosticBag _diagnostics;

    public ClipDocumentParser(ParseContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        _context = context;
        _source = context.Source;
        _diagnostics = context.Diagnostics;
    }

    public FormatNode Parse()
    {
        var fileRange = new SourceRange(0, _source.Length);

        // The probe already verified the magic; a failure here means the file changed under us.
        if (!ClipChunkReader.HasMagic(_source))
        {
            _diagnostics.Error(
                DiagnosticCodes.InvalidSignature,
                "The file does not start with the 'CSFCHUNK' signature.",
                new SourceRange(0, Math.Min(_source.Length, 8)));
            return Root(fileRange, ImmutableArray.Create(Unparsed(0, _source.Length)));
        }

        var (declaredLength, firstChunkOffset) = ClipChunkReader.ReadFileHeader(_source);
        var children = ImmutableArray.CreateBuilder<FormatNode>();
        children.Add(new FormatNode(
            "FileHeader",
            NodeKind.Leaf,
            new SourceRange(0, Math.Min(_source.Length, ClipConstants.FileHeaderLength)),
            formatId: ClipParser.IdValue,
            stableId: FileHeaderStableId));

        if (declaredLength != (ulong)_source.Length)
        {
            _diagnostics.Warning(
                DiagnosticCodes.SchemaMismatch,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"The root header declares {declaredLength:N0} byte(s) but the file is {_source.Length:N0} bytes."),
                new SourceRange(8, 8));
        }

        // CSP always writes 24, but the field exists so it is honoured rather than assumed.
        var start = firstChunkOffset is >= ClipConstants.FileHeaderLength and <= int.MaxValue
            ? (long)firstChunkOffset
            : ClipConstants.FileHeaderLength;

        var chunks = ClipChunkReader.ReadChunks(_source, _diagnostics, start);
        var head = default(ClipHead);
        var headPresent = false;
        var sqliteChunk = default(ClipChunk);
        var sqlitePresent = false;

        var cursor = (long)start;
        foreach (var chunk in chunks)
        {
            _context.ThrowIfCancellationRequested();
            _context.ReportProgress("CLIP", chunk.HeaderOffset, _source.Length);

            if (chunk.HeaderOffset > cursor)
            {
                children.Add(Unparsed(cursor, chunk.HeaderOffset));
            }

            var node = BuildChunkNode(chunk, ref head, ref headPresent, ref sqliteChunk, ref sqlitePresent);
            children.Add(node);
            cursor = Math.Max(cursor, chunk.Range.End);
        }

        if (cursor < _source.Length)
        {
            children.Add(Unparsed(cursor, _source.Length, "<trailing data>"));
        }

        // The head records where the database lives; a mismatch against the walk is a real structural
        // fact, so it is reported rather than silently preferred.
        if (headPresent && targetOffsetIsValid(head.SqliteOffset) && !sqlitePresent)
        {
            _diagnostics.Warning(
                DiagnosticCodes.SchemaMismatch,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"The header points at 0x{head.SqliteOffset:X} for the database, but no chunk starts there."),
                new SourceRange(ClipConstants.FileHeaderLength, 0));
        }

        if (sqlitePresent && headPresent && targetOffsetIsValid(head.SqliteOffset) && head.SqliteOffset != (ulong)sqliteChunk.HeaderOffset)
        {
            _diagnostics.Warning(
                DiagnosticCodes.SchemaMismatch,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"The header points at 0x{head.SqliteOffset:X} but the database chunk starts at 0x{sqliteChunk.HeaderOffset:X}."),
                new SourceRange(sqliteChunk.HeaderOffset, ClipConstants.ChunkHeaderLength));
        }

        return Root(fileRange, children.ToImmutable());
    }

    private bool targetOffsetIsValid(ulong offset) =>
        offset <= (ulong)_source.Length;

    private FormatNode BuildChunkNode(
        in ClipChunk chunk,
        ref ClipHead head,
        ref bool headPresent,
        ref ClipChunk sqliteChunk,
        ref bool sqlitePresent)
    {
        switch (chunk.TagName)
        {
            case "HeaderChunk":
                {
                    if (ClipBodyReader.TryReadHead(_source, chunk, out var parsed))
                    {
                        head = parsed;
                        headPresent = true;
                        return new FormatNode(
                            "HeaderChunk",
                            NodeKind.Leaf,
                            chunk.Range,
                            chunk.BodyRange,
                            formatId: ClipParser.IdValue,
                            stableId: HeadStableId);
                    }

                    _diagnostics.Warning(
                        DiagnosticCodes.TruncatedHeader,
                        string.Create(
                            CultureInfo.InvariantCulture,
                            $"The header chunk at 0x{chunk.HeaderOffset:X} is shorter than {ClipBodyReader.HeadBodyLength} bytes."),
                        chunk.Range);
                    return new FormatNode(
                        "HeaderChunk",
                        NodeKind.Unparsed,
                        chunk.Range,
                        formatId: ClipParser.IdValue,
                        stableId: HeadStableId);
                }

            case "SqliteChunk":
                {
                    sqliteChunk = chunk;
                    sqlitePresent = true;
                    return new FormatNode(
                        "SqliteChunk",
                        NodeKind.Leaf,
                        chunk.Range,
                        chunk.BodyRange,
                        formatId: ClipParser.IdValue,
                        stableId: SqliteStableId);
                }

            case "FooterChunk":
                return new FormatNode(
                    "FooterChunk",
                    NodeKind.Leaf,
                    chunk.Range,
                    chunk.BodyRange,
                    formatId: ClipParser.IdValue,
                    stableId: FootStableId);

            case "ExternalChunk":
                return BuildExternalNode(chunk);

            default:
                // An unknown tag keeps its raw identifier and stays opaque.
                return new FormatNode(
                    $"UnknownChunk {RawIdentifier.FormatBytes(chunk.TagBytes.Span)}",
                    NodeKind.Unparsed,
                    chunk.Range,
                    chunk.BodyRange,
                    formatId: ClipParser.IdValue,
                    stableId: string.Create(CultureInfo.InvariantCulture, $"clip:unknown:{chunk.HeaderOffset}"));
        }
    }

    private FormatNode BuildExternalNode(in ClipChunk chunk)
    {
        if (!ClipBodyReader.TryReadExternalHeader(_source, chunk, out var header))
        {
            _diagnostics.Warning(
                DiagnosticCodes.TruncatedHeader,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"The external chunk at 0x{chunk.HeaderOffset:X} has an unreadable prefix."),
                chunk.Range);
            return new FormatNode(
                "ExternalChunk",
                NodeKind.Unparsed,
                chunk.Range,
                formatId: ClipParser.IdValue,
                stableId: string.Create(CultureInfo.InvariantCulture, $"clip:exta:{chunk.HeaderOffset}"));
        }

        // The payload kind is decided by the first bytes only; the tile walk then validates itself.
        var kind = ClipPayloadDetection.Detect(_source, header.PayloadOffset, header.PayloadLength);
        var stableId = string.Create(CultureInfo.InvariantCulture, $"clip:exta:{chunk.HeaderOffset}");

        if (kind == ClipPayloadKind.BlockData)
        {
            var tiles = ClipBlockData.Build(
                _source,
                _context,
                header.PayloadOffset,
                header.PayloadOffset + header.PayloadLength,
                StableIdSuffix(chunk.HeaderOffset));

            // A container that yields nodes is a container; an unreadable one stays opaque.
            if (tiles.Length > 0)
            {
                // The container payload is the tile region, not the whole body: the id and length
                // prefix in front of it belongs to the chunk header, not to the block structure.
                return new FormatNode(
                    "BlockData",
                    NodeKind.Container,
                    chunk.Range,
                    SourceRange.FromBounds(header.PayloadOffset, header.PayloadOffset + header.PayloadLength),
                    tiles,
                    formatId: ClipParser.IdValue,
                    stableId: stableId);
            }
        }

        return new FormatNode(
            kind.DisplayName(),
            NodeKind.Leaf,
            chunk.Range,
            SourceRange.FromBounds(header.PayloadOffset, header.PayloadOffset + header.PayloadLength),
            formatId: ClipParser.IdValue,
            stableId: stableId);
    }

    private static string StableIdSuffix(long offset) =>
        string.Create(CultureInfo.InvariantCulture, $"{offset}");

    internal static FormatNode Root(SourceRange range, ImmutableArray<FormatNode> children)
    {
        return new FormatNode(
            ClipParser.DisplayNameValue,
            NodeKind.Container,
            range,
            range,
            children,
            ClipParser.IdValue,
            RootStableId);
    }

    internal static FormatNode Unparsed(long start, long end, string name = "<unparsed data>") =>
        new(
            name,
            NodeKind.Unparsed,
            SourceRange.FromBounds(start, end),
            formatId: ClipParser.IdValue);
}

/// <summary>What the first bytes of an external payload are, as far as the signatures allow.</summary>
internal enum ClipPayloadKind
{
    BlockData,
    ZlibCompressedLittleEndianLength,
    ZlibCompressedBigEndianLength,
    RiffWave,
    Id3Audio,
    MpegAudio,
    ClipStudio3D,
    Unknown,
}

internal static class ClipPayloadKindExtensions
{
    public static string DisplayName(this ClipPayloadKind kind) => kind switch
    {
        ClipPayloadKind.BlockData => "BlockData",
        ClipPayloadKind.ZlibCompressedLittleEndianLength => "CompressedBlob",
        ClipPayloadKind.ZlibCompressedBigEndianLength => "CompressedBlob",
        ClipPayloadKind.RiffWave => "WaveAudio",
        ClipPayloadKind.Id3Audio => "Mp3Audio",
        ClipPayloadKind.MpegAudio => "MpegAudio",
        ClipPayloadKind.ClipStudio3D => "ClipStudio3D",
        _ => "ExternalPayload",
    };
}

/// <summary>Signature-based payload classification, using only the documented leading bytes.</summary>
internal static class ClipPayloadDetection
{
    /// <summary>The 3D scene payload opens with a little-endian length and this tag.</summary>
    private static ReadOnlySpan<byte> ClipStudio3DTag => "CLIP_STUDIO_3D_DATA2"u8;

    public static ClipPayloadKind Detect(
        IRandomAccessSource source,
        long payloadOffset,
        long payloadLength)
    {
        ArgumentNullException.ThrowIfNull(source);

        if (payloadLength < 4)
        {
            return ClipPayloadKind.Unknown;
        }

        if (ClipBlockData.LooksLikeBlockData(source, payloadOffset, payloadLength))
        {
            return ClipPayloadKind.BlockData;
        }

        Span<byte> head = stackalloc byte[24];
        var read = (int)Math.Min(payloadLength, head.Length);
        if (SourceRead.ReadAtMost(source, payloadOffset, head[..read]) < read)
        {
            return ClipPayloadKind.Unknown;
        }

        if (read >= ClipStudio3DTag.Length + 4
            && head.Slice(4, ClipStudio3DTag.Length).SequenceEqual(ClipStudio3DTag))
        {
            return ClipPayloadKind.ClipStudio3D;
        }

        if (read >= 12 && head[..4].SequenceEqual("RIFF"u8))
        {
            return ClipPayloadKind.RiffWave;
        }

        if (read >= 3 && head[..3].SequenceEqual("ID3"u8))
        {
            return ClipPayloadKind.Id3Audio;
        }

        if (read >= 2 && head[0] == 0xFF && (head[1] & 0xE0) == 0xE0)
        {
            return ClipPayloadKind.MpegAudio;
        }

        // A length that equals the remaining payload minus that length, followed by a zlib header, is
        // the documented "length + stream" form. Both byte orders occur, for different tables.
        if (read >= 8)
        {
            var little = BinaryPrimitives.ReadUInt32LittleEndian(head);
            if (little == payloadLength - 4 && ClipConstants.IsZlibHeader(head[4], head[5]))
            {
                return ClipPayloadKind.ZlibCompressedLittleEndianLength;
            }

            var big = BinaryPrimitives.ReadUInt32BigEndian(head);
            if (big == payloadLength - 4 && ClipConstants.IsZlibHeader(head[4], head[5]))
            {
                return ClipPayloadKind.ZlibCompressedBigEndianLength;
            }
        }

        return ClipPayloadKind.Unknown;
    }
}
