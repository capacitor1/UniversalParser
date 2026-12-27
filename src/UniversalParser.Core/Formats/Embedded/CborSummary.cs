using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Text.Unicode;
using UniversalParser.Core.Binary;
using UniversalParser.Core.Formatting;

namespace UniversalParser.Core.Formats.Embedded;

/// <summary>
/// CBOR (RFC 8949) structure summary for JUMBF text assertions. The walker emits one short derived
/// field per scalar and never materializes large byte strings.
/// </summary>
/// <remarks>
/// There is deliberately no depth cap and no collection item cap: the walk is data-driven and every
/// item consumes at least one byte, so the structure itself bounds the work (D-048). Only display
/// prefixes for binary and text scalars are shortened, matching the hex preview convention used by
/// every other format.
/// </remarks>
internal static class CborSummary
{
    private const int MaxBytesPreview = 32;
    private const int MaxTextPreview = 256;

    /// <summary>
    /// Walks the CBOR item in <paramref name="data"/>. <paramref name="emit"/> receives a path and a
    /// display value; it returns false to stop early (for example when the caller is cancelled).
    /// </summary>
    public static bool TrySummarize(
        byte[] data,
        Func<string, string, bool> emit,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(emit);

        var cursor = new Cursor(data);
        return ReadItem(cursor, string.Empty, emit, cancellationToken);
    }

    /// <summary>Cheap sanity check that the first byte can open a CBOR data item.</summary>
    public static bool LooksLikeCbor(ReadOnlySpan<byte> data) => !data.IsEmpty && (data[0] >> 5) <= 6;

    private static bool ReadItem(
        Cursor cursor,
        string path,
        Func<string, string, bool> emit,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!cursor.TryReadByte(out var initial))
        {
            return false;
        }

        var major = initial >> 5;
        var additional = initial & 0x1F;
        switch (major)
        {
            case 0:
                if (!cursor.TryReadUnsigned(additional, out var unsignedValue))
                {
                    return false;
                }

                return emit(Derive(path, "unsigned"), unsignedValue.ToString(CultureInfo.InvariantCulture));

            case 1:
                if (!cursor.TryReadUnsigned(additional, out var negativeValue))
                {
                    return false;
                }

                // CBOR negative integers are stored as -1 - n.
                return emit(Derive(path, "negative"), (-1L - (long)negativeValue).ToString(CultureInfo.InvariantCulture));

            case 2:
                {
                    if (!TryReadLength(cursor, additional, out var byteCount))
                    {
                        return false;
                    }

                    var preview = cursor.ReadPrefix(byteCount, MaxBytesPreview, out var truncated);
                    var text = HexFormatting.Format(preview, MaxBytesPreview);
                    if (truncated)
                    {
                        text = string.Create(CultureInfo.InvariantCulture, $"{text} ({byteCount} byte(s))");
                    }

                    return emit(Derive(path, "bytes"), text);
                }

            case 3:
                {
                    if (!TryReadLength(cursor, additional, out var textCount))
                    {
                        return false;
                    }

                    var bytes = cursor.ReadPrefix(textCount, MaxTextPreview, out var truncated);
                    var text = Utf8.IsValid(bytes)
                        ? TextEscaping.Escape(Encoding.UTF8.GetString(bytes))
                        : TextDecodingDisplay(bytes);
                    if (truncated)
                    {
                        text = string.Create(CultureInfo.InvariantCulture, $"{text} ({textCount} byte(s))");
                    }

                    return emit(Derive(path, "text"), text);
                }

            case 4:
                {
                    if (!TryReadLength(cursor, additional, out var itemCount))
                    {
                        return false;
                    }

                    for (var index = 0; index < itemCount; index++)
                    {
                        if (!ReadItem(cursor, Index(path, index), emit, cancellationToken))
                        {
                            return false;
                        }
                    }

                    return true;
                }

            case 5:
                {
                    if (!TryReadLength(cursor, additional, out var pairCount))
                    {
                        return false;
                    }

                    for (var index = 0; index < pairCount; index++)
                    {
                        if (!TryReadMapKey(cursor, out var mapKey))
                        {
                            return false;
                        }

                        if (!ReadItem(cursor, Join(path, mapKey), emit, cancellationToken))
                        {
                            return false;
                        }
                    }

                    return true;
                }

            case 6:
                {
                    if (!cursor.TryReadUnsigned(additional, out var tag))
                    {
                        return false;
                    }

                    // Tags wrap a single item (dates, COSE structures); the inner item is the value.
                    return ReadItem(cursor, path, emit, cancellationToken)
                        && emit(Join(path, "tag"), tag.ToString(CultureInfo.InvariantCulture));
                }

            default:
                return emit(Derive(path, "simple"), FormatSimple(additional));
        }
    }

    private static string FormatSimple(int value) => value switch
    {
        20 => "20 (false)",
        21 => "21 (true)",
        22 => "22 (null)",
        23 => "23 (undefined)",
        _ => value.ToString(CultureInfo.InvariantCulture),
    };

    private static bool TryReadMapKey(Cursor cursor, out string key)
    {
        key = string.Empty;
        if (!cursor.TryReadByte(out var initial))
        {
            return false;
        }

        var major = initial >> 5;
        var additional = initial & 0x1F;
        switch (major)
        {
            case 3:
                if (!TryReadLength(cursor, additional, out var length))
                {
                    return false;
                }

                var bytes = cursor.ReadPrefix(length, MaxTextPreview, out var truncated);
                key = Utf8.IsValid(bytes)
                    ? TextEscaping.Escape(Encoding.UTF8.GetString(bytes))
                    : HexFormatting.Format(bytes, MaxBytesPreview);
                if (truncated)
                {
                    key += "...";
                }

                return true;
            case 0:
                if (!cursor.TryReadUnsigned(additional, out var number))
                {
                    return false;
                }

                key = string.Create(CultureInfo.InvariantCulture, $"#{number}");
                return true;
            default:
                // Non-text keys do not appear in C2PA assertions; skip the whole key so the walk stays aligned.
                return SkipItem(cursor, initial, additional);
        }
    }

    private static bool SkipItem(Cursor cursor, byte initial, int additional)
    {
        var major = initial >> 5;
        switch (major)
        {
            case 0:
            case 1:
                return cursor.TryReadUnsigned(additional, out _);
            case 2:
            case 3:
                {
                    if (!TryReadLength(cursor, additional, out var length))
                    {
                        return false;
                    }

                    cursor.Skip(length);
                    return true;
                }

            case 4:
                {
                    if (!TryReadLength(cursor, additional, out var count))
                    {
                        return false;
                    }

                    for (var index = 0; index < count; index++)
                    {
                        if (!cursor.TryReadByte(out var next) || !SkipItem(cursor, next, next & 0x1F))
                        {
                            return false;
                        }
                    }

                    return true;
                }

            case 5:
                {
                    if (!TryReadLength(cursor, additional, out var count))
                    {
                        return false;
                    }

                    for (var index = 0; index < count * 2; index++)
                    {
                        if (!cursor.TryReadByte(out var next) || !SkipItem(cursor, next, next & 0x1F))
                        {
                            return false;
                        }
                    }

                    return true;
                }

            case 6:
                if (!cursor.TryReadUnsigned(additional, out _))
                {
                    return false;
                }

                return cursor.TryReadByte(out var tagged) && SkipItem(cursor, tagged, tagged & 0x1F);
            default:
                return true;
        }
    }

    private static bool TryReadLength(Cursor cursor, int additional, out int length)
    {
        length = 0;
        if (!cursor.TryReadUnsigned(additional, out var value) || value > int.MaxValue)
        {
            return false;
        }

        length = (int)value;
        return true;
    }

    private static string TextDecodingDisplay(ReadOnlySpan<byte> bytes) =>
        TextDecoding.Escaped(bytes, Encoding.Latin1);

    private static string Derive(string path, string kind) =>
        path.Length == 0 ? kind : path;

    private static string Join(string path, string key) =>
        path.Length == 0 ? key : string.Create(CultureInfo.InvariantCulture, $"{path}.{key}");

    private static string Index(string path, int index) =>
        string.Create(CultureInfo.InvariantCulture, $"{path}[{index}]");

    /// <summary>
    /// Mutable byte cursor. It is a class (not a struct) so the recursive walker shares one
    /// position instead of copying it on every call.
    /// </summary>
    private sealed class Cursor(byte[] data)
    {
        private readonly byte[] _data = data;
        private int _position;

        public bool TryReadByte(out byte value)
        {
            if (_position >= _data.Length)
            {
                value = 0;
                return false;
            }

            value = _data[_position++];
            return true;
        }

        public bool TryReadUnsigned(int additional, out ulong value)
        {
            value = 0;
            var count = additional switch
            {
                < 24 => 0,
                24 => 1,
                25 => 2,
                26 => 4,
                27 => 8,
                _ => -1,
            };

            if (count < 0)
            {
                return false;
            }

            if (count == 0)
            {
                value = (uint)additional;
                return true;
            }

            if (_position + count > _data.Length)
            {
                return false;
            }

            var span = _data.AsSpan(_position, count);
            value = count switch
            {
                1 => span[0],
                2 => BinaryPrimitives.ReadUInt16BigEndian(span),
                4 => BinaryPrimitives.ReadUInt32BigEndian(span),
                _ => BinaryPrimitives.ReadUInt64BigEndian(span),
            };
            _position += count;
            return true;
        }

        /// <summary>
        /// Copies at most <paramref name="maxBytes"/> from a value of <paramref name="count"/> bytes and
        /// advances past the rest without allocating it.
        /// </summary>
        public byte[] ReadPrefix(int count, int maxBytes, out bool truncated)
        {
            var take = Math.Min(count, Math.Min(maxBytes, _data.Length - _position));
            truncated = take < count;
            var slice = _data.AsSpan(_position, take).ToArray();
            var remaining = count - take;
            _position = (int)Math.Min(_data.Length, (long)_position + take + remaining);
            return slice;
        }

        /// <summary>Advances past <paramref name="count"/> bytes without materializing them.</summary>
        public void Skip(int count) =>
            _position = (int)Math.Min(_data.Length, (long)_position + Math.Max(0, count));
    }
}
