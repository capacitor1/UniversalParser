using System.Globalization;
using UniversalParser.Core.Binary;
using UniversalParser.Core.Formatting;

namespace UniversalParser.Core.Formats.Gguf;

/// <summary>
/// Bounded sequential reader for the GGUF header area (magic through tensor infos). GGUF is a
/// strictly forward-written format, so one cursor with an end bound covers every read without
/// random access; large string payloads are previewed through the parse limits instead of being
/// materialized.
/// </summary>
internal sealed class GgufReader : IBoundedReader
{
    private readonly SourceReader _reader;
    private readonly bool _littleEndian;

    public GgufReader(IRandomAccessSource source, long offset, long length, bool littleEndian)
    {
        ArgumentNullException.ThrowIfNull(source);
        _reader = new SourceReader(source, offset, length);
        _littleEndian = littleEndian;
    }

    public bool LittleEndian => _littleEndian;

    public long Position => _reader.Position;
    public long Remaining => _reader.Remaining;
    public SourceRange CurrentRange => new(_reader.Position, _reader.Remaining);
    public SourceRange LastRange { get; set; } = SourceRange.Empty;

    private Endian Order => _littleEndian ? Endian.Little : Endian.Big;

    public byte ReadByteCore() => _reader.ReadByte();

    public ushort ReadUInt16Core(Endian endian) => _reader.ReadUInt16(endian);

    public uint ReadUInt32Core(Endian endian) => _reader.ReadUInt32(endian);

    public ulong ReadUInt64Core(Endian endian) => _reader.ReadUInt64(endian);

    public void ReadExactlyCore(Span<byte> destination) => _reader.ReadExactly(destination);

    public void SkipCore(long count) => _reader.Skip(count);

    public bool TryUInt32(out uint value) => this.TryUInt32(Order, out value);

    public bool TryUInt64(out ulong value) => this.TryUInt64(Order, out value);

    public bool TryInt32(out int value)
    {
        if (!this.TryUInt32(Order, out var raw))
        {
            value = 0;
            return false;
        }

        value = unchecked((int)raw);
        return true;
    }

    public bool TryInt64(out long value)
    {
        if (!this.TryUInt64(Order, out var raw))
        {
            value = 0;
            return false;
        }

        value = unchecked((long)raw);
        return true;
    }

    public bool TryFloat32(out float value)
    {
        if (!this.TryUInt32(Order, out var raw))
        {
            value = 0;
            return false;
        }

        value = BitConverter.UInt32BitsToSingle(raw);
        return true;
    }

    public bool TryFloat64(out double value)
    {
        if (!this.TryUInt64(Order, out var raw))
        {
            value = 0;
            return false;
        }

        value = BitConverter.UInt64BitsToDouble(raw);
        return true;
    }

    /// <summary>
    /// Reads a GGUF string: a u64 byte length followed by that many UTF-8 bytes. Only a bounded
    /// prefix is materialized; <paramref name="length"/> is the declared byte count and
    /// <paramref name="range"/> always covers it.
    /// </summary>
    public bool TryString(int maxBytes, out byte[] prefix, out long length, out SourceRange range)
    {
        prefix = [];
        length = 0;
        range = SourceRange.Empty;
        if (!TryUInt64(out var declared))
        {
            return false;
        }

        var start = _reader.Position;
        // A length beyond the container is a truncation; clamp so the cursor stays inside.
        length = declared > (ulong)Remaining ? Remaining : (long)declared;
        range = new SourceRange(start, length);

        var take = (int)Math.Min(length, maxBytes);
        prefix = new byte[take];
        if (take > 0)
        {
            _reader.ReadExactly(prefix);
        }

        SkipCore(length - take);
        LastRange = range;
        return true;
    }

    /// <summary>Advances past <paramref name="count"/> bytes without reading them.</summary>
    public bool TrySkip(long count)
    {
        if (count < 0 || count > Remaining)
        {
            return false;
        }

        SkipCore(count);
        LastRange = new SourceRange(_reader.Position - count, count);
        return true;
    }

    /// <summary>Formats a string prefix; a shortened preview keeps the declared byte count visible.</summary>
    public static string FormatString(byte[] prefix, long length) =>
        length <= prefix.Length
            ? TextDecoding.DisplayPredicted(prefix)
            : string.Create(
                CultureInfo.InvariantCulture,
                $"{TextDecoding.DisplayPredicted(prefix)} ({length:N0} byte(s))");
}
