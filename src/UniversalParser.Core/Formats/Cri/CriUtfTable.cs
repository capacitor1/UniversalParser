using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Globalization;
using UniversalParser.Core.Binary;
using UniversalParser.Core.Model;
using UniversalParser.Core.Parsing;

namespace UniversalParser.Core.Formats.Cri;

/// <summary>
/// CRI <c>@UTF</c> table reader (the database format behind CPK, ACB/ACF and USM headers).
/// Only the header, column schema and string pool are materialized; rows are read cell by cell,
/// so a table with tens of thousands of rows costs one small read per row.
/// </summary>
internal sealed class CriUtfTable
{
    private const int HeaderLength = 0x20;
    private const int SchemaEntryLength = 5;

    private readonly ParseContext _context;
    private readonly byte[] _strings;

    private CriUtfTable(
        ParseContext context,
        long offset,
        long tableLength,
        ushort version,
        long rowsStart,
        long stringsStart,
        long dataStart,
        string name,
        int rowWidth,
        long rowCount,
        ImmutableArray<CriUtfColumn> columns,
        byte[] strings)
    {
        _context = context;
        Offset = offset;
        TableLength = tableLength;
        Version = version;
        RowsStart = rowsStart;
        StringsStart = stringsStart;
        DataStart = dataStart;
        Name = name;
        RowWidth = rowWidth;
        RowCount = rowCount;
        Columns = columns;
        _strings = strings;
    }

    public long Offset { get; }
    public long TableLength { get; }
    public ushort Version { get; }
    public long RowsStart { get; }
    public long StringsStart { get; }
    public long DataStart { get; }
    public string Name { get; }
    public int RowWidth { get; }
    public long RowCount { get; }
    public ImmutableArray<CriUtfColumn> Columns { get; }

    /// <summary>
    /// Reads a table header plus schema. The row section stays on the source; only the schema and
    /// the string pool are copied, both bounded by <see cref="ParseLimits"/>.
    /// </summary>
    public static bool TryRead(
        ParseContext context,
        long offset,
        long limit,
        out CriUtfTable? table,
        out string? error)
    {
        ArgumentNullException.ThrowIfNull(context);
        table = null;
        error = null;

        if (limit - offset < HeaderLength)
        {
            error = "The @UTF header is truncated.";
            return false;
        }

        Span<byte> header = stackalloc byte[HeaderLength];
        if (SourceRead.ReadAtMost(context.Source, offset, header) < header.Length)
        {
            error = "The @UTF header could not be read.";
            return false;
        }

        if (!header[..4].SequenceEqual(CriUtfConstants.Signature))
        {
            error = "The table does not start with the '@UTF' magic.";
            return false;
        }

        var tableLength = (long)BinaryPrimitives.ReadUInt32BigEndian(header[4..]) + 8;
        if (tableLength < HeaderLength || offset + tableLength > limit)
        {
            error = string.Create(
                CultureInfo.InvariantCulture,
                $"The table declares {tableLength} byte(s), which exceeds its parent chunk.");
            return false;
        }

        var version = BinaryPrimitives.ReadUInt16BigEndian(header[8..]);
        if (version is not (0 or 1))
        {
            error = string.Create(CultureInfo.InvariantCulture, $"Unsupported @UTF version {version}.");
            return false;
        }

        var rowsStart = offset + 8 + BinaryPrimitives.ReadUInt16BigEndian(header[0x0A..]);
        var stringsStart = offset + 8 + BinaryPrimitives.ReadUInt32BigEndian(header[0x0C..]);
        var dataStart = offset + 8 + BinaryPrimitives.ReadUInt32BigEndian(header[0x10..]);
        var nameOffset = BinaryPrimitives.ReadUInt32BigEndian(header[0x14..]);
        var columnCount = BinaryPrimitives.ReadUInt16BigEndian(header[0x18..]);
        var rowWidth = BinaryPrimitives.ReadUInt16BigEndian(header[0x1A..]);
        var rowCount = BinaryPrimitives.ReadUInt32BigEndian(header[0x1C..]);

        // Sections must be ordered schema < rows < strings < data and fit inside the table.
        var tableEnd = offset + tableLength;
        if (rowsStart < offset + HeaderLength
            || rowsStart > stringsStart
            || stringsStart > dataStart
            || dataStart > tableEnd)
        {
            error = "The @UTF section offsets are not in the documented order.";
            return false;
        }

        if (columnCount == 0)
        {
            error = "The @UTF table has no columns.";
            return false;
        }

        // Schema and string pool sizes come from the table itself. Reading is bounded by
        // ParseLimits (D-008): when a section exceeds the configured budget the readable prefix is
        // kept and the caller reports it, instead of refusing the whole table.
        var schemaLength = rowsStart - (offset + HeaderLength);
        var stringsLength = dataStart - stringsStart;

        var schemaRead = (int)Math.Min(schemaLength, Math.Min(context.Limits.MaxBlobBytes, int.MaxValue));
        var schemaBytes = new byte[schemaRead];
        if (SourceRead.ReadAtMost(context.Source, offset + HeaderLength, schemaBytes) < schemaBytes.Length)
        {
            error = "The @UTF schema section could not be read.";
            return false;
        }

        var stringsRead = (int)Math.Min(stringsLength, Math.Min(context.Limits.MaxStringBytes, int.MaxValue));
        var stringBytes = new byte[stringsRead];
        if (stringsRead > 0
            && SourceRead.ReadAtMost(context.Source, stringsStart, stringBytes) < stringBytes.Length)
        {
            error = "The @UTF string section could not be read.";
            return false;
        }

        if (nameOffset >= stringBytes.Length)
        {
            error = "The @UTF table name offset is outside the string pool.";
            return false;
        }

        var name = ReadString(stringBytes, (int)nameOffset);
        var columns = ImmutableArray.CreateBuilder<CriUtfColumn>(columnCount);
        var schemaPosition = 0;
        var rowOffset = 0;
        for (var index = 0; index < columnCount; index++)
        {
            context.ThrowIfCancellationRequested();
            if (schemaPosition + SchemaEntryLength > schemaBytes.Length)
            {
                error = "The @UTF schema ends inside a column entry.";
                return false;
            }

            var info = schemaBytes[schemaPosition];
            var columnNameOffset = BinaryPrimitives.ReadUInt32BigEndian(schemaBytes.AsSpan(schemaPosition + 1));
            schemaPosition += SchemaEntryLength;

            var flags = (byte)(info & 0xF0);
            var type = (CriUtfType)(info & 0x0F);
            if ((flags & CriUtfConstants.FlagName) == 0 || (flags & CriUtfConstants.FlagUndefined) != 0)
            {
                error = string.Create(CultureInfo.InvariantCulture, $"Unsupported @UTF column flags 0x{flags:X2}.");
                return false;
            }

            if (columnNameOffset >= stringBytes.Length)
            {
                error = "A @UTF column name offset is outside the string pool.";
                return false;
            }

            var columnName = ReadString(stringBytes, (int)columnNameOffset);
            var valueSize = CriUtfConstants.ValueSize(type);
            if (valueSize <= 0)
            {
                error = string.Create(CultureInfo.InvariantCulture, $"Unsupported @UTF column type 0x{(int)type:X2}.");
                return false;
            }

            var inRow = false;
            var hasConstant = false;
            var constant = default(CriUtfValue);
            if ((flags & CriUtfConstants.FlagDefault) != 0)
            {
                if (schemaPosition + valueSize > schemaBytes.Length)
                {
                    error = "A @UTF constant value extends past the schema section.";
                    return false;
                }

                constant = ReadValue(stringBytes, schemaBytes.AsSpan(schemaPosition, valueSize), type);
                hasConstant = true;
                schemaPosition += valueSize;
            }
            else if ((flags & CriUtfConstants.FlagRow) != 0)
            {
                inRow = true;
                rowOffset += valueSize;
            }

            columns.Add(new CriUtfColumn(
                columnName,
                type,
                inRow ? rowOffset - valueSize : 0,
                inRow,
                hasConstant,
                constant));
        }

        table = new CriUtfTable(
            context,
            offset,
            tableLength,
            version,
            rowsStart,
            stringsStart,
            dataStart,
            name,
            rowWidth,
            rowCount,
            columns.ToImmutable(),
            stringBytes);
        return true;
    }

    /// <summary>Reads one cell. Row cells are fetched from the source; constants come from the schema.</summary>
    public CriUtfValue ReadCell(long row, CriUtfColumn column)
    {
        ArgumentNullException.ThrowIfNull(column);
        if (column.HasConstant)
        {
            return column.Constant;
        }

        if (!column.InRow || row < 0 || row >= RowCount)
        {
            return default;
        }

        var size = CriUtfConstants.ValueSize(column.Type);
        var offset = RowsStart + (row * RowWidth) + column.RowOffset;
        Span<byte> buffer = stackalloc byte[16];
        if (size <= 0 || size > buffer.Length)
        {
            return default;
        }

        var span = buffer[..size];
        return SourceRead.ReadAtMost(_context.Source, offset, span) == size
            ? ReadValue(_strings, span, column.Type)
            : default;
    }

    /// <summary>Finds a column by its schema name; returns null when absent.</summary>
    public CriUtfColumn? FindColumn(string name)
    {
        foreach (var column in Columns)
        {
            if (string.Equals(column.Name, name, StringComparison.Ordinal))
            {
                return column;
            }
        }

        return null;
    }

    /// <summary>Formats one cell for display; strings resolve through the string pool.</summary>
    public string Format(CriUtfValue value) => CriUtfFormatting.FormatValue(value, _strings);

    /// <summary>Absolute source range of the variable-length data a cell points at.</summary>
    public SourceRange DataRange(CriUtfValue value) =>
        new(DataStart + value.DataOffset, value.DataLength);

    private static CriUtfValue ReadValue(byte[] strings, ReadOnlySpan<byte> bytes, CriUtfType type)
    {
        switch (type)
        {
            case CriUtfType.UInt8:
                return CriUtfValue.FromNumber(type, bytes[0]);
            case CriUtfType.SInt8:
                return CriUtfValue.FromNumber(type, unchecked((ulong)(sbyte)bytes[0]));
            case CriUtfType.UInt16:
                return CriUtfValue.FromNumber(type, BinaryPrimitives.ReadUInt16BigEndian(bytes));
            case CriUtfType.SInt16:
                return CriUtfValue.FromNumber(type, unchecked((ulong)BinaryPrimitives.ReadInt16BigEndian(bytes)));
            case CriUtfType.UInt32:
                return CriUtfValue.FromNumber(type, BinaryPrimitives.ReadUInt32BigEndian(bytes));
            case CriUtfType.SInt32:
                return CriUtfValue.FromNumber(type, unchecked((ulong)BinaryPrimitives.ReadInt32BigEndian(bytes)));
            case CriUtfType.UInt64:
                return CriUtfValue.FromNumber(type, BinaryPrimitives.ReadUInt64BigEndian(bytes));
            case CriUtfType.SInt64:
                return CriUtfValue.FromNumber(type, unchecked((ulong)BinaryPrimitives.ReadInt64BigEndian(bytes)));
            case CriUtfType.Single:
                return CriUtfValue.FromNumber(type, BinaryPrimitives.ReadUInt32BigEndian(bytes));
            case CriUtfType.Double:
                return CriUtfValue.FromNumber(type, BinaryPrimitives.ReadUInt64BigEndian(bytes));
            case CriUtfType.String:
                {
                    var textOffset = BinaryPrimitives.ReadUInt32BigEndian(bytes);
                    return textOffset < strings.Length
                        ? CriUtfValue.FromString(textOffset)
                        : default;
                }

            case CriUtfType.Data:
                {
                    // Variable-length data is an (offset, size) pair into the data section.
                    var dataOffset = BinaryPrimitives.ReadUInt32BigEndian(bytes);
                    var dataLength = BinaryPrimitives.ReadUInt32BigEndian(bytes[4..]);
                    return CriUtfValue.FromData(dataOffset, dataLength);
                }

            case CriUtfType.UInt128:
                return CriUtfValue.FromGuid(bytes);

            default:
                return default;
        }
    }

    internal static string ReadString(ReadOnlySpan<byte> pool, int offset)
    {
        if (offset < 0 || offset >= pool.Length)
        {
            return string.Empty;
        }

        var remaining = pool[offset..];
        var terminator = remaining.IndexOf((byte)0);
        var slice = terminator < 0 ? remaining : remaining[..terminator];
        return CriUtfFormatting.FormatText(slice);
    }

    /// <summary>Resolves a string cell through the pool.</summary>
    public string ResolveString(CriUtfValue value) => ReadString(_strings, (int)value.TextOffset);
}

/// <summary>One column of a @UTF schema, including its resolved constant when the table stores one.</summary>
internal sealed record CriUtfColumn(
    string Name,
    CriUtfType Type,
    int RowOffset,
    bool InRow,
    bool HasConstant,
    CriUtfValue Constant);

internal enum CriUtfType
{
    UInt8 = 0x00,
    SInt8 = 0x01,
    UInt16 = 0x02,
    SInt16 = 0x03,
    UInt32 = 0x04,
    SInt32 = 0x05,
    UInt64 = 0x06,
    SInt64 = 0x07,
    Single = 0x08,
    Double = 0x09,
    String = 0x0A,
    Data = 0x0B,
    UInt128 = 0x0C,
}

/// <summary>One @UTF cell value, tagged with the schema type that produced it.</summary>
internal readonly record struct CriUtfValue(
    CriUtfType Type,
    ulong Integer,
    long TextOffset,
    long DataOffset,
    long DataLength,
    bool IsValid)
{
    public static CriUtfValue FromNumber(CriUtfType type, ulong value) =>
        new(type, value, -1, 0, 0, true);

    public static CriUtfValue FromString(long offset) =>
        new(CriUtfType.String, 0, offset, 0, 0, true);

    public static CriUtfValue FromData(uint offset, uint length) =>
        new(CriUtfType.Data, 0, -1, offset, length, true);

    /// <summary>A 128-bit column stays opaque; the formatter shows it as hex.</summary>
    public static CriUtfValue FromGuid(ReadOnlySpan<byte> bytes) =>
        new(CriUtfType.UInt128, 0, -1, 0, 0, bytes.Length == 16);
}

/// <summary>Byte widths and flag masks of the @UTF table format.</summary>
internal static class CriUtfConstants
{
    public const byte FlagName = 0x10;
    public const byte FlagDefault = 0x20;
    public const byte FlagRow = 0x40;
    public const byte FlagUndefined = 0x80;

    public static ReadOnlySpan<byte> Signature => "@UTF"u8;

    /// <summary>Byte width of one value of <paramref name="type"/>, or 0 when the type is unknown.</summary>
    public static int ValueSize(CriUtfType type) => type switch
    {
        CriUtfType.UInt8 or CriUtfType.SInt8 => 1,
        CriUtfType.UInt16 or CriUtfType.SInt16 => 2,
        CriUtfType.UInt32 or CriUtfType.SInt32 or CriUtfType.Single or CriUtfType.String => 4,
        CriUtfType.UInt64 or CriUtfType.SInt64 or CriUtfType.Double or CriUtfType.Data => 8,
        CriUtfType.UInt128 => 16,
        _ => 0,
    };
}
