using System.Buffers.Binary;
using UniversalParser.Core.Binary;
using UniversalParser.Core.Model;

namespace UniversalParser.Core.Formats.Clip;

/// <summary>
/// One outer container chunk. <c>TagBytes</c> keeps the raw eight bytes so an unknown chunk is
/// reported with its real identifier instead of a lossy string.
/// </summary>
internal readonly record struct ClipChunk(
    long HeaderOffset,
    long BodyOffset,
    ulong DeclaredBodyLength,
    long DeclaredEnd,
    long Limit,
    string TagName,
    ReadOnlyMemory<byte> TagBytes)
{
    /// <summary>True when the declared body is fully inside the file.</summary>
    public bool IsComplete => DeclaredEnd <= Limit;

    /// <summary>End of the readable part of the body; a truncated chunk stops at the file end.</summary>
    public long BodyEnd => Math.Min(DeclaredEnd, Limit);

    public long ReadableBodyLength => Math.Max(0, BodyEnd - BodyOffset);

    public SourceRange Range => SourceRange.FromBounds(HeaderOffset, Math.Min(DeclaredEnd, Limit));

    public SourceRange BodyRange
    {
        get
        {
            var end = Math.Max(BodyOffset, Math.Min(DeclaredEnd, Limit));
            return new SourceRange(BodyOffset, end - BodyOffset);
        }
    }
}

/// <summary>Reads the big-endian container and the per-chunk prefixes without materializing bodies.</summary>
internal static class ClipChunkReader
{
    public static bool HasMagic(IRandomAccessSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (source.Length < ClipConstants.FileMagic.Length)
        {
            return false;
        }

        Span<byte> magic = stackalloc byte[8];
        return SourceRead.ReadAtMost(source, 0, magic) == 8
            && magic.SequenceEqual(ClipConstants.FileMagic);
    }

    /// <summary>Reads the root header: the declared file size and the first chunk offset.</summary>
    public static (ulong DeclaredLength, ulong FirstChunkOffset) ReadFileHeader(IRandomAccessSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        Span<byte> buffer = stackalloc byte[16];
        if (source.Length < ClipConstants.FileHeaderLength
            || SourceRead.ReadAtMost(source, 8, buffer) < buffer.Length)
        {
            return (0, 0);
        }

        return (
            BinaryPrimitives.ReadUInt64BigEndian(buffer),
            BinaryPrimitives.ReadUInt64BigEndian(buffer[8..]));
    }

    /// <summary>
    /// Walks the top-level chunk list. The walk is driven by the declared body lengths, so the file is
    /// never scanned for signatures; a chunk that would overrun the file ends the walk.
    /// </summary>
    public static List<ClipChunk> ReadChunks(IRandomAccessSource source, DiagnosticBag diagnostics, long startOffset)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(diagnostics);

        var chunks = new List<ClipChunk>();
        var length = source.Length;
        var position = startOffset;
        if (position < ClipConstants.FileHeaderLength || position > length)
        {
            return chunks;
        }

        var header = new byte[ClipConstants.ChunkHeaderLength];
        var loopGuard = 0;
        while (position + ClipConstants.ChunkHeaderLength <= length)
        {
            // Every iteration consumes at least a header, so this cannot spin; the guard only keeps a
            // pathological file from producing an unbounded list of zero-length chunks.
            if (++loopGuard > 4_000_000)
            {
                diagnostics.Warning(
                    DiagnosticCodes.LimitRecords,
                    "Chunk walk stopped after 4,000,000 chunks.",
                    SourceRange.FromBounds(position, length - position));
                break;
            }

            if (SourceRead.ReadAtMost(source, position, header) < header.Length)
            {
                break;
            }

            var tagBytes = header.AsSpan(0, 8).ToArray();
            var tagName = ClipConstants.ChunkTagName(tagBytes);
            var bodyLength = BinaryPrimitives.ReadUInt64BigEndian(header.AsSpan(8));
            var bodyOffset = position + ClipConstants.ChunkHeaderLength;
            var remaining = (ulong)(length - bodyOffset);

            if (bodyLength > remaining)
            {
                chunks.Add(new ClipChunk(position, bodyOffset, bodyLength, length, length, tagName, tagBytes));
                diagnostics.Warning(
                    DiagnosticCodes.TruncatedPayload,
                    $"Chunk '{tagName}' at 0x{position:X} declares {bodyLength:N0} byte(s) but only {remaining:N0} are available.",
                    SourceRange.FromBounds(position, Math.Min(length - position, ClipConstants.ChunkHeaderLength)));
                return chunks;
            }

            var declaredEnd = bodyOffset + (long)bodyLength;
            chunks.Add(new ClipChunk(position, bodyOffset, bodyLength, declaredEnd, length, tagName, tagBytes));
            position = declaredEnd;
        }

        return chunks;
    }
}

/// <summary>
/// The <c>CHNKHead</c> body: a format value, the absolute offset of the SQLite chunk, the identifier
/// length and an opaque file identifier.
/// </summary>
internal readonly record struct ClipHead(
    ulong FormatValue,
    ulong SqliteOffset,
    ulong IdentifierLength,
    ReadOnlyMemory<byte> Identifier);

/// <summary>Prefix of one <c>CHNKExta</c> body.</summary>
internal readonly record struct ClipExternalHeader(
    ulong IdentifierLength,
    string Identifier,
    ulong BodyLength,
    long PayloadOffset,
    long PayloadLength);

/// <summary>Reads the two chunk bodies whose layout is known well enough to expose fields.</summary>
internal static class ClipBodyReader
{
    public const int HeadBodyLength = 40;

    public static bool TryReadHead(IRandomAccessSource source, in ClipChunk chunk, out ClipHead head)
    {
        ArgumentNullException.ThrowIfNull(source);
        head = default;
        if (chunk.ReadableBodyLength < HeadBodyLength)
        {
            return false;
        }

        Span<byte> buffer = stackalloc byte[HeadBodyLength];
        if (SourceRead.ReadAtMost(source, chunk.BodyOffset, buffer) < buffer.Length)
        {
            return false;
        }

        head = new ClipHead(
            BinaryPrimitives.ReadUInt64BigEndian(buffer),
            BinaryPrimitives.ReadUInt64BigEndian(buffer[8..]),
            BinaryPrimitives.ReadUInt64BigEndian(buffer[16..]),
            buffer[24..].ToArray());
        return true;
    }

    /// <summary>
    /// Reads the external-chunk prefix: an 8-byte id length, the id text, and an 8-byte payload length.
    /// The id length is validated so a corrupt value cannot make the walk read far ahead.
    /// </summary>
    public static bool TryReadExternalHeader(IRandomAccessSource source, in ClipChunk chunk, out ClipExternalHeader header)
    {
        ArgumentNullException.ThrowIfNull(source);
        header = default;

        Span<byte> lengthBytes = stackalloc byte[8];
        if (chunk.ReadableBodyLength < 16
            || SourceRead.ReadAtMost(source, chunk.BodyOffset, lengthBytes) < 8)
        {
            return false;
        }

        var identifierLength = BinaryPrimitives.ReadUInt64BigEndian(lengthBytes);
        if (identifierLength == 0
            || identifierLength > 256
            || identifierLength > (ulong)(chunk.ReadableBodyLength - 16))
        {
            return false;
        }

        var idBytes = new byte[identifierLength];
        if (SourceRead.ReadAtMost(source, chunk.BodyOffset + 8, idBytes) < idBytes.Length)
        {
            return false;
        }

        var payloadLengthOffset = chunk.BodyOffset + 8 + (long)identifierLength;
        if (payloadLengthOffset > chunk.BodyEnd - 8
            || SourceRead.ReadAtMost(source, payloadLengthOffset, lengthBytes) < 8)
        {
            return false;
        }

        var payloadLength = BinaryPrimitives.ReadUInt64BigEndian(lengthBytes);
        var payloadOffset = payloadLengthOffset + 8;
        var available = chunk.BodyEnd - payloadOffset;
        if (available < 0)
        {
            return false;
        }

        header = new ClipExternalHeader(
            identifierLength,
            System.Text.Encoding.Latin1.GetString(idBytes),
            payloadLength,
            payloadOffset,
            Math.Min(available, (long)Math.Min(payloadLength, (ulong)available)));
        return true;
    }
}
