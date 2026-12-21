using System.Buffers.Binary;
using System.Globalization;
using UniversalParser.Core.Binary;
using UniversalParser.Core.Formatting;

namespace UniversalParser.Core.Formats.Clip;

/// <summary>
/// Minimal read-only SQLite 3 reader for the database embedded in <c>CHNKSQLi</c>. It walks the page
/// B-trees directly from the source, so the database stays a byte range and only the rows a caller
/// asks for are decoded.
/// </summary>
/// <remarks>
/// Deliberately not a general SQLite engine: read-only, no WAL, no collation, and a record whose
/// payload continues into overflow pages is reported as truncated instead of being stitched back
/// together. Every page access is bounds-checked against the payload length, so a corrupt page
/// pointer cannot make the reader leave the database image.
/// </remarks>
internal sealed class ClipSqliteDatabase
{
    private const int HeaderLength = 100;
    private const int PageOneHeaderOffset = HeaderLength;

    private static ReadOnlySpan<byte> Magic => "SQLite format 3\0"u8;

    private readonly IRandomAccessSource _source;
    private readonly long _base;
    private readonly int _page;
    private readonly byte[] _pageBuffer;
    private readonly byte[] _recordBuffer;

    private ClipSqliteDatabase(
        IRandomAccessSource source,
        long baseOffset,
        int pageSize,
        int usableSize,
        int pageCount,
        int textEncoding,
        uint schemaCookie,
        uint schemaFormat,
        uint userVersion,
        uint applicationId,
        uint fileChangeCounter,
        uint sqliteVersion,
        uint freelistTrunk,
        uint freelistCount)
    {
        _source = source;
        _base = baseOffset;
        _page = pageSize;
        _pageBuffer = new byte[pageSize];
        _recordBuffer = new byte[pageSize];
        UsableSize = usableSize;
        PageCount = pageCount;
        TextEncoding = textEncoding;
        SchemaCookie = schemaCookie;
        SchemaFormat = schemaFormat;
        UserVersion = userVersion;
        ApplicationId = applicationId;
        FileChangeCounter = fileChangeCounter;
        SqliteVersion = sqliteVersion;
        FreelistTrunk = freelistTrunk;
        FreelistCount = freelistCount;
    }

    public int PageSize => _page;
    public int UsableSize { get; }
    public int PageCount { get; }
    public int TextEncoding { get; }
    public uint SchemaCookie { get; }
    public uint SchemaFormat { get; }
    public uint UserVersion { get; }
    public uint ApplicationId { get; }
    public uint FileChangeCounter { get; }
    public uint SqliteVersion { get; }
    public uint FreelistTrunk { get; }
    public uint FreelistCount { get; }

    /// <summary>SQLite writes <c>1</c> for UTF-8, <c>2</c> for UTF-16LE and <c>3</c> for UTF-16BE.</summary>
    public string EncodingName => TextEncoding switch
    {
        1 => "UTF-8",
        2 => "UTF-16LE",
        3 => "UTF-16BE",
        _ => "unspecified",
    };

    /// <summary>Total bytes the declared page count claims.</summary>
    public long DeclaredByteLength => (long)PageCount * PageSize;

    /// <summary>Reads and validates the 100-byte database header.</summary>
    public static bool TryOpen(
        IRandomAccessSource source,
        long baseOffset,
        long payloadLength,
        out ClipSqliteDatabase? database,
        out string? error)
    {
        ArgumentNullException.ThrowIfNull(source);
        database = null;
        error = null;

        if (payloadLength < HeaderLength
            || baseOffset < 0
            || baseOffset > source.Length - HeaderLength)
        {
            error = "The payload is shorter than the 100-byte SQLite header.";
            return false;
        }

        Span<byte> header = stackalloc byte[HeaderLength];
        if (SourceRead.ReadAtMost(source, baseOffset, header) < header.Length)
        {
            error = "The SQLite header could not be read.";
            return false;
        }

        if (!header[..Magic.Length].SequenceEqual(Magic))
        {
            error = "The payload does not start with the SQLite file header.";
            return false;
        }

        // A page size of 1 encodes 65536, which does not fit in the 16-bit field.
        int pageSize = BinaryPrimitives.ReadUInt16BigEndian(header[16..]);
        if (pageSize == 1)
        {
            pageSize = 65536;
        }

        if (pageSize < 512 || pageSize > 65536 || (pageSize & (pageSize - 1)) != 0)
        {
            error = string.Create(CultureInfo.InvariantCulture, $"Page size {pageSize} is not a power of two in 512..65536.");
            return false;
        }

        var usable = pageSize - header[20];
        if (usable < 480)
        {
            error = string.Create(CultureInfo.InvariantCulture, $"Reserved bytes leave {usable} usable bytes per page.");
            return false;
        }

        var declaredPages = BinaryPrimitives.ReadUInt32BigEndian(header[28..]);
        if (declaredPages == 0)
        {
            error = "The database declares zero pages.";
            return false;
        }

        // A declared count beyond the payload is a truncated database; clamp to the bytes present.
        var presentPages = ((payloadLength - HeaderLength) / pageSize) + 1;
        var pageCount = (int)Math.Min(declaredPages, (uint)Math.Max(1, Math.Min(presentPages, int.MaxValue)));

        database = new ClipSqliteDatabase(
            source,
            baseOffset,
            pageSize,
            usable,
            pageCount,
            (int)Math.Min(BinaryPrimitives.ReadUInt32BigEndian(header[56..]), 3u),
            BinaryPrimitives.ReadUInt32BigEndian(header[40..]),
            BinaryPrimitives.ReadUInt32BigEndian(header[44..]),
            BinaryPrimitives.ReadUInt32BigEndian(header[60..]),
            BinaryPrimitives.ReadUInt32BigEndian(header[68..]),
            BinaryPrimitives.ReadUInt32BigEndian(header[24..]),
            BinaryPrimitives.ReadUInt32BigEndian(header[96..]),
            BinaryPrimitives.ReadUInt32BigEndian(header[32..]),
            BinaryPrimitives.ReadUInt32BigEndian(header[36..]));
        return true;
    }

    /// <summary>
    /// Reads the <c>sqlite_master</c> rows: one entry per schema object with type, name, root page and
    /// SQL text. This is the entry point every other table read depends on.
    /// </summary>
    public bool TryReadSchema(List<ClipSchemaObject> objects, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(objects);
        objects.Clear();

        return TryWalkTable(
            1,
            (_, values, _) =>
            {
                if (values.Count < 5)
                {
                    return true;
                }

                objects.Add(new ClipSchemaObject(
                    DecodeText(values[0]),
                    DecodeText(values[1]),
                    values[3].Kind == ClipSqliteKind.Integer ? values[3].Integer : 0,
                    DecodeText(values[4])));
                return true;
            },
            cancellationToken);
    }

    /// <summary>
    /// Enumerates the rows of one table b-tree. The callback returns false to stop early, which keeps a
    /// single-row read cheap on a table with thousands of rows.
    /// </summary>
    public bool TryWalkTable(int rootPage, RowVisitor onRow, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(onRow);
        if (rootPage <= 0 || rootPage > PageCount)
        {
            return false;
        }

        var values = new List<ClipSqliteValue>(32);
        var stack = new Stack<int>();
        stack.Push(rootPage);

        // A corrupt pointer could revisit a page or fan out; both are bounded by the page count.
        var visits = 0L;
        var visitBudget = ((long)PageCount * 2) + 16;
        var rowIndex = 0L;

        while (stack.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (++visits > visitBudget)
            {
                return false;
            }

            var pageNumber = stack.Pop();
            if (!TryReadPage(pageNumber))
            {
                continue;
            }

            var header = pageNumber == 1 ? PageOneHeaderOffset : 0;
            var type = _pageBuffer[header];
            var cellCount = BinaryPrimitives.ReadUInt16BigEndian(_pageBuffer.AsSpan(header + 3));

            if (type == 0x02 || type == 0x05)
            {
                var pointerStart = header + 12;
                if (pointerStart + (cellCount * 2) > PageSize)
                {
                    continue;
                }

                // The rightmost child is stored in the header; the others are the cell pointers.
                var children = new List<int>(cellCount + 1);
                for (var index = 0; index < cellCount; index++)
                {
                    var pointer = BinaryPrimitives.ReadUInt16BigEndian(_pageBuffer.AsSpan(pointerStart + (index * 2)));
                    if (pointer > 0 && pointer <= PageSize - 4)
                    {
                        children.Add((int)Math.Min(
                            BinaryPrimitives.ReadUInt32BigEndian(_pageBuffer.AsSpan(pointer)),
                            int.MaxValue));
                    }
                }

                children.Add((int)Math.Min(
                    BinaryPrimitives.ReadUInt32BigEndian(_pageBuffer.AsSpan(header + 8)),
                    int.MaxValue));

                // Reverse so the stack pops them in ascending page order, matching the rowid order.
                for (var index = children.Count - 1; index >= 0; index--)
                {
                    if (children[index] > 0)
                    {
                        stack.Push(children[index]);
                    }
                }

                continue;
            }

            if (type != 0x0D)
            {
                // Index leaves (0x0A) carry no rowid and are not walked here.
                continue;
            }

            var leafPointerStart = header + 8;
            if (leafPointerStart + (cellCount * 2) > PageSize)
            {
                continue;
            }

            for (var index = 0; index < cellCount; index++)
            {
                var pointer = BinaryPrimitives.ReadUInt16BigEndian(_pageBuffer.AsSpan(leafPointerStart + (index * 2)));
                if (pointer == 0 || pointer >= PageSize)
                {
                    continue;
                }

                if (!TryReadLeafRecord(pointer, out var recordLength, out var overflowed)
                    || !TryDecodeRecord(_recordBuffer.AsSpan(0, recordLength), values))
                {
                    continue;
                }

                rowIndex++;
                if (!onRow(rowIndex, values, overflowed))
                {
                    return true;
                }
            }
        }

        return true;
    }

    /// <summary>
    /// Copies one leaf cell's local record into the record buffer. The page buffer is reused for the
    /// next page, so the record must be detached before the walk continues.
    /// </summary>
    private bool TryReadLeafRecord(int cellOffset, out int recordLength, out bool overflowed)
    {
        recordLength = 0;
        overflowed = false;

        var position = cellOffset;
        if (!TryVarint(_pageBuffer, ref position, out var totalLength) || totalLength < 0)
        {
            return false;
        }

        // A table leaf stores the rowid between the payload length and the record.
        if (!TryVarint(_pageBuffer, ref position, out _))
        {
            return false;
        }

        var local = LocalPayloadSize(totalLength);
        if (position + local > PageSize)
        {
            local = Math.Max(0, PageSize - position);
            overflowed = true;
        }

        overflowed |= local < totalLength;
        var take = (int)Math.Min(local, PageSize - position);
        _pageBuffer.AsSpan(position, take).CopyTo(_recordBuffer);
        recordLength = take;
        return true;
    }

    /// <summary>
    /// Local payload length per the file-format rules: a record larger than the page keeps a computed
    /// prefix and the remainder lives in overflow pages.
    /// </summary>
    private long LocalPayloadSize(long totalLength)
    {
        var maxLocal = UsableSize - 35;
        if (totalLength <= maxLocal)
        {
            return totalLength;
        }

        var minLocal = ((UsableSize - 12) * 32 / 255) - 23;
        var local = minLocal + ((totalLength - minLocal) % (UsableSize - 4));
        return local > maxLocal ? minLocal : local;
    }

    private bool TryReadPage(int pageNumber)
    {
        if (pageNumber <= 0 || pageNumber > PageCount)
        {
            return false;
        }

        var offset = _base + ((long)(pageNumber - 1) * _page);
        if (offset < 0 || offset > _source.Length - _page)
        {
            return false;
        }

        return SourceRead.ReadAtMost(_source, offset, _pageBuffer) == _page;
    }

    /// <summary>Decodes a record into one value per column.</summary>
    public static bool TryDecodeRecord(ReadOnlySpan<byte> record, List<ClipSqliteValue> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        values.Clear();

        var offset = 0;
        if (!TryVarint(record, ref offset, out var headerLength)
            || headerLength <= 0
            || headerLength > record.Length)
        {
            return false;
        }

        var headerEnd = (int)headerLength;
        var bodyOffset = headerEnd;
        while (offset < headerEnd)
        {
            if (!TryVarint(record, ref offset, out var serial))
            {
                return false;
            }

            values.Add(TryReadValue(record, ref bodyOffset, serial, out var value)
                ? value
                : ClipSqliteValue.Unreadable(serial));
        }

        return true;
    }

    private static bool TryReadValue(ReadOnlySpan<byte> record, ref int bodyOffset, long serial, out ClipSqliteValue value)
    {
        value = ClipSqliteValue.Null;
        switch (serial)
        {
            case 0:
                value = ClipSqliteValue.Null;
                return true;
            case 8:
                value = ClipSqliteValue.FromInteger(0);
                return true;
            case 9:
                value = ClipSqliteValue.FromInteger(1);
                return true;
            case >= 1 and <= 6:
                {
                    var width = serial switch { 1 => 1, 2 => 2, 3 => 3, 4 => 4, 5 => 6, _ => 8 };
                    if (bodyOffset + width > record.Length)
                    {
                        return false;
                    }

                    long number = 0;
                    for (var index = 0; index < width; index++)
                    {
                        number = (number << 8) | record[bodyOffset + index];
                    }

                    // Integers are big-endian two's complement; sign-extend from the stored width.
                    var shift = 64 - (width * 8);
                    if (shift != 0)
                    {
                        number = (number << shift) >> shift;
                    }

                    bodyOffset += width;
                    value = ClipSqliteValue.FromInteger(number);
                    return true;
                }

            case 7:
                {
                    if (bodyOffset + 8 > record.Length)
                    {
                        return false;
                    }

                    var bits = BinaryPrimitives.ReadUInt64BigEndian(record[bodyOffset..]);
                    bodyOffset += 8;
                    value = ClipSqliteValue.FromReal(BitConverter.UInt64BitsToDouble(bits));
                    return true;
                }

            default:
                {
                    if (serial < 12)
                    {
                        return false;
                    }

                    var isText = (serial & 1) == 1;
                    var length = (serial - (isText ? 13 : 12)) / 2;
                    if (length < 0 || length > int.MaxValue || bodyOffset + length > record.Length)
                    {
                        return false;
                    }

                    var bytes = record.Slice(bodyOffset, (int)length).ToArray();
                    bodyOffset += (int)length;
                    value = isText ? ClipSqliteValue.FromText(bytes) : ClipSqliteValue.FromBlob(bytes);
                    return true;
                }
        }
    }

    /// <summary>Decodes a text value with the database encoding.</summary>
    public string DecodeText(ClipSqliteValue value)
    {
        if (value.Kind != ClipSqliteKind.Text || value.Bytes is null)
        {
            return string.Empty;
        }

        var encoding = TextEncoding switch
        {
            2 => TextEncodings.StrictUtf16Le,
            3 => TextEncodings.StrictUtf16Be,
            _ => TextEncodings.StrictUtf8,
        };

        return TextDecoding.Display(value.Bytes, encoding);
    }

    /// <summary>Decodes a SQLite varint; <paramref name="offset"/> advances past it.</summary>
    internal static bool TryVarint(ReadOnlySpan<byte> buffer, ref int offset, out long value)
    {
        value = 0;
        for (var index = 0; index < 9; index++)
        {
            if (offset >= buffer.Length)
            {
                return false;
            }

            var current = buffer[offset++];
            if (index == 8)
            {
                // The ninth byte contributes all eight bits, not seven.
                value = (value << 8) | current;
                return true;
            }

            value = (value << 7) | (long)(current & 0x7F);
            if ((current & 0x80) == 0)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Row callback: row number, decoded values, and whether the record spilled to overflow.</summary>
    internal delegate bool RowVisitor(long rowIndex, List<ClipSqliteValue> values, bool overflowed);
}

/// <summary>One <c>sqlite_master</c> row.</summary>
internal readonly record struct ClipSchemaObject(string Type, string Name, long RootPage, string Sql)
{
    public bool IsTable => Type == "table";

    public bool IsIndex => Type == "index";

    public bool IsTrigger => Type == "trigger";

    public bool IsView => Type == "view";
}

/// <summary>One decoded SQLite value; text and blob bytes are kept so the caller picks the encoding.</summary>
internal readonly struct ClipSqliteValue
{
    private ClipSqliteValue(ClipSqliteKind kind, long integer, double real, byte[]? bytes, long serialType)
    {
        Kind = kind;
        Integer = integer;
        Real = real;
        Bytes = bytes;
        SerialType = serialType;
    }

    public ClipSqliteKind Kind { get; }
    public long Integer { get; }
    public double Real { get; }
    public byte[]? Bytes { get; }
    public long SerialType { get; }

    public static ClipSqliteValue Null => new(ClipSqliteKind.Null, 0, 0, null, 0);

    public static ClipSqliteValue FromInteger(long value) => new(ClipSqliteKind.Integer, value, 0, null, 0);

    public static ClipSqliteValue FromReal(double value) => new(ClipSqliteKind.Real, 0, value, null, 0);

    public static ClipSqliteValue FromText(byte[] value) => new(ClipSqliteKind.Text, 0, 0, value, 0);

    public static ClipSqliteValue FromBlob(byte[] value) => new(ClipSqliteKind.Blob, 0, 0, value, 0);

    public static ClipSqliteValue Unreadable(long serialType) => new(ClipSqliteKind.Unreadable, 0, 0, null, serialType);
}

internal enum ClipSqliteKind
{
    Null,
    Integer,
    Real,
    Text,
    Blob,
    Unreadable,
}
