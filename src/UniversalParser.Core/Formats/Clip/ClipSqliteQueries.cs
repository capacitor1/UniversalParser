using System.Globalization;
using UniversalParser.Core.Parsing;

namespace UniversalParser.Core.Formats.Clip;

/// <summary>
/// The few database reads that belong on the database chunk node: row counts and the document
/// dimensions a reader opens the file to see. Everything else stays available by opening the embedded
/// database itself.
/// </summary>
internal static class ClipSqliteQueries
{
    /// <summary>Reads one single-row table as display pairs; null when the table is absent.</summary>
    public static List<KeyValuePair<string, string>>? TryReadSingleRow(
        ParseContext context,
        ClipSqliteDatabase database,
        List<ClipSchemaObject> schema,
        string tableName)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(database);
        ArgumentNullException.ThrowIfNull(schema);

        var table = schema.FirstOrDefault(entry => entry.IsTable && entry.Name == tableName);
        if (table.Name is null || table.RootPage <= 0)
        {
            return null;
        }

        var columns = ReadColumnNames(table.Sql);
        if (columns.Count == 0)
        {
            return null;
        }

        var result = new List<KeyValuePair<string, string>>();
        var found = false;
        database.TryWalkTable(
            (int)Math.Min(table.RootPage, int.MaxValue),
            (_, values, _) =>
            {
                // Only the first row is shown; Project and Canvas hold exactly one.
                for (var index = 0; index < columns.Count && index < values.Count; index++)
                {
                    var name = columns[index];
                    if (!IsInteresting(name))
                    {
                        continue;
                    }

                    result.Add(new KeyValuePair<string, string>(
                        string.Create(CultureInfo.InvariantCulture, $"<{name}>"),
                        Describe(database, values[index])));
                }

                found = true;
                return false;
            },
            context.CancellationToken);

        return found ? result : null;
    }

    /// <summary>Counts the rows of one table, bounded by the record limit.</summary>
    public static int CountRows(
        ParseContext context,
        ClipSqliteDatabase database,
        List<ClipSchemaObject> schema,
        string tableName)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(database);
        ArgumentNullException.ThrowIfNull(schema);

        var table = schema.FirstOrDefault(entry => entry.IsTable && entry.Name == tableName);
        if (table.Name is null || table.RootPage <= 0)
        {
            return -1;
        }

        var total = 0;
        database.TryWalkTable(
            (int)Math.Min(table.RootPage, int.MaxValue),
            (_, _, _) =>
            {
                total++;
                return total < context.Limits.MaxDataLines;
            },
            context.CancellationToken);

        return total;
    }

    /// <summary>
    /// Column names taken from a table's <c>CREATE TABLE</c> text. The schema text is the only place
    /// the names appear, and a positional read would break as soon as CSP adds a column.
    /// </summary>
    private static List<string> ReadColumnNames(string sql)
    {
        var names = new List<string>();
        var open = sql.IndexOf('(', StringComparison.Ordinal);
        var close = sql.LastIndexOf(')');
        if (open < 0 || close <= open)
        {
            return names;
        }

        foreach (var part in SplitTopLevel(sql[(open + 1)..close]))
        {
            var definition = part.Trim();
            if (definition.Length == 0)
            {
                continue;
            }

            var upper = definition.ToUpperInvariant();
            if (upper.StartsWith("PRIMARY KEY", StringComparison.Ordinal)
                || upper.StartsWith("UNIQUE", StringComparison.Ordinal)
                || upper.StartsWith("CHECK", StringComparison.Ordinal)
                || upper.StartsWith("FOREIGN KEY", StringComparison.Ordinal)
                || upper.StartsWith("CONSTRAINT", StringComparison.Ordinal))
            {
                continue;
            }

            var separator = definition.IndexOfAny([' ', '\t', '\r', '\n']);
            var column = separator < 0 ? definition : definition[..separator];
            names.Add(column.Trim('"', '\'', '[', ']'));
        }

        return names;
    }

    /// <summary>Splits a column list on commas that are not inside parentheses or quotes.</summary>
    private static IEnumerable<string> SplitTopLevel(string body)
    {
        var depth = 0;
        var quote = '\0';
        var start = 0;
        for (var index = 0; index < body.Length; index++)
        {
            var character = body[index];
            if (quote != '\0')
            {
                if (character == quote)
                {
                    quote = '\0';
                }

                continue;
            }

            switch (character)
            {
                case '\'' or '"' or '[':
                    quote = character == '[' ? ']' : character;
                    break;
                case '(':
                    depth++;
                    break;
                case ')':
                    depth = Math.Max(0, depth - 1);
                    break;
                case ',' when depth == 0:
                    yield return body[start..index];
                    start = index + 1;
                    break;
            }
        }

        if (start < body.Length)
        {
            yield return body[start..];
        }
    }

    /// <summary>Only the columns a reader opens the file to see; everything else stays in the database.</summary>
    private static bool IsInteresting(string column) => column switch
    {
        "CanvasWidth" or "CanvasHeight" or "CanvasResolution" or "CanvasChannelBytes"
            or "CanvasDefaultChannelOrder" or "CanvasCurrentLayer" or "CanvasUnit"
            or "CanvasDoublePage" or "CanvasWorkTime" => true,
        "ProjectName" or "ProjectInternalVersion" or "ProjectCanvas" or "ProjectItemBank"
            or "ProjectCutBank" or "ProjectRootCanvasNode" => true,
        "ImageWidth" or "ImageHeight" or "ImageType" => true,
        _ => false,
    };

    private static string Describe(ClipSqliteDatabase database, ClipSqliteValue value) => value.Kind switch
    {
        ClipSqliteKind.Null => "NULL",
        ClipSqliteKind.Integer => value.Integer.ToString(CultureInfo.InvariantCulture),
        ClipSqliteKind.Real => value.Real.ToString("0.####", CultureInfo.InvariantCulture),
        ClipSqliteKind.Text => database.DecodeText(value),
        ClipSqliteKind.Blob => string.Create(CultureInfo.InvariantCulture, $"{value.Bytes?.Length ?? 0} byte(s)"),
        _ => "unreadable",
    };
}
