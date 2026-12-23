using System.Globalization;
using UniversalParser.Core.Model;
using UniversalParser.Core.Parsing;

#pragma warning disable IDE0060 // Uniform box-parser signature keeps the dispatcher simple.

namespace UniversalParser.Core.Formats.IsoBmff.Boxes;

/// <summary>
/// Nero chapter list ('chpl'). The layout is a Nero extension rather than part of
/// ISO/IEC 14496-12: version/flags, a 32-bit reserved field that only version 1 carries, a
/// one-byte chapter count, then one (start_time, title_length, title) record per chapter.
/// Start times are in 100-nanosecond units.
/// </summary>
internal static class ChapterBoxes
{
    private const double TicksPerSecond = 10_000_000.0;

    public static string Chpl(
        ParseContext context,
        FormatNode node,
        IsoBmffBoxHeader header,
        IsoBmffBoxReader data,
        FieldList fields)
    {
        const string title = "ChapterList 'chpl'";
        if (!data.TryFullBox(out var version, out _))
        {
            return title;
        }

        if (version > 1)
        {
            // Only version 0 (no reserved field) and version 1 are documented; a later layout
            // cannot be guessed without producing wrong chapter boundaries.
            fields.Warning(
                DiagnosticCodes.UnsupportedVersion,
                $"Unsupported chpl version {version}.",
                data.CurrentRange);
            data.SkipRemaining();
            return title;
        }

        if (version == 1)
        {
            // Version 1 inserts four reserved bytes between the flags and the count, which is
            // why a fixed nine-byte header fails on every version 0 file.
            data.TryUInt32("reserved", out _);
        }

        // The count and each title length are one byte; reading them as 32-bit values walks
        // past the box end on every real file.
        if (!data.TryByte("chapter_count", out var declared))
        {
            return title;
        }

        var rows = IsoBmffFieldHelpers.RowLimit(context, declared, header.Type, fields);
        for (var index = 0; index < rows; index++)
        {
            context.ThrowIfCancellationRequested();
            var prefix = string.Create(CultureInfo.InvariantCulture, $"chapter[{index}]");
            if (!data.TryUInt64(string.Create(CultureInfo.InvariantCulture, $"{prefix}.start_time"), out var start))
            {
                break;
            }

            fields.Derived(
                string.Create(CultureInfo.InvariantCulture, $"{prefix}.<start_time_seconds>"),
                (start / TicksPerSecond).ToString("F3", CultureInfo.InvariantCulture));

            if (!data.TryByte(string.Create(CultureInfo.InvariantCulture, $"{prefix}.title_length"), out var titleLength))
            {
                break;
            }

            var text = data.ReadBlock(titleLength, titleLength, out _);
            fields.Raw(
                string.Create(CultureInfo.InvariantCulture, $"{prefix}.title"),
                IsoBmffFormatting.DisplayPredictedText(text));
        }

        data.RequireEmpty("chapter list");
        return title;
    }
}
