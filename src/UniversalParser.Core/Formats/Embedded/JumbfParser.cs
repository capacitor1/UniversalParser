using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using System.Text.Unicode;
using UniversalParser.Core.Binary;
using UniversalParser.Core.Formatting;
using UniversalParser.Core.Model;
using UniversalParser.Core.Parsing;

namespace UniversalParser.Core.Formats.Embedded;

/// <summary>
/// JUMBF (ISO/IEC 19566-5) box framing and content fields. It is shared by every carrier that
/// embeds a JUMBF box stream: the PNG <c>caBX</c> chunk and a JPEG APPn segment whose identifier
/// is <c>JP</c>. Only box headers are read while building the tree, so a multi-megabyte signature
/// box still costs one header read; payload fields are produced on demand.
/// </summary>
internal static class JumbfParser
{
    public const string StableIdPrefix = "jumbf:";

    /// <summary>Box types whose payload layout this parser interprets.</summary>
    private static readonly HashSet<string> InterpretedTypes = new(StringComparer.Ordinal)
    {
        "jumb", "jumd", "cbor", "json", "bfdb", "bidb", "c2sh",
    };

    public static bool IsInterpreted(string type) => InterpretedTypes.Contains(type);

    public static bool TryReadHeader(
        IRandomAccessSource source,
        long offset,
        long limit,
        out JumbfBoxHeader header)
    {
        ArgumentNullException.ThrowIfNull(source);
        header = default;
        if (limit - offset < 8)
        {
            return false;
        }

        Span<byte> prefix = stackalloc byte[8];
        if (SourceRead.ReadAtMost(source, offset, prefix) < prefix.Length)
        {
            return false;
        }

        var size = BinaryPrimitives.ReadUInt32BigEndian(prefix);
        var type = JumbfFormatting.DecodeBoxType(prefix[4..8]);
        if (size == 0)
        {
            // Open-ended box: it fills the rest of its parent, exactly like ISO BMFF.
            header = new JumbfBoxHeader(offset, limit - offset, type, 8, offset + 8, limit, true, true);
            return true;
        }

        if (size == 1)
        {
            if (limit - offset < 16)
            {
                header = new JumbfBoxHeader(offset, limit - offset, type, 8, offset + 8, limit, false, false);
                return true;
            }

            Span<byte> large = stackalloc byte[8];
            if (SourceRead.ReadAtMost(source, offset + 8, large) < large.Length)
            {
                header = new JumbfBoxHeader(offset, limit - offset, type, 16, offset + 16, limit, false, false);
                return true;
            }

            var largeSize = BinaryPrimitives.ReadUInt64BigEndian(large);
            if (largeSize < 16 || largeSize > long.MaxValue)
            {
                header = new JumbfBoxHeader(offset, limit - offset, type, 16, offset + 16, limit, false, false);
                return true;
            }

            var largeEnd = offset + (long)largeSize;
            var largeFits = largeEnd <= limit;
            header = new JumbfBoxHeader(
                offset,
                largeFits ? (long)largeSize : limit - offset,
                type,
                16,
                offset + 16,
                largeFits ? largeEnd : limit,
                largeFits,
                true);
            return true;
        }

        if (size < 8)
        {
            header = new JumbfBoxHeader(offset, Math.Min(8, limit - offset), type, 8, offset + 8, limit, false, false);
            return true;
        }

        var boxEnd = offset + size;
        var fits = boxEnd <= limit;
        header = new JumbfBoxHeader(
            offset,
            fits ? size : limit - offset,
            type,
            8,
            offset + 8,
            fits ? boxEnd : limit,
            fits,
            true);
        return true;
    }

    public static NodeParseResult ParseNode(ParseContext context, FormatNode node, long offset)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(node);

        if (node.Range.Length >= 8
            && TryReadHeader(context.Source, offset, node.Range.End, out var header))
        {
            var fields = context.CreateFieldList();
            AppendBoxFields(context, fields, header, node);
            var title = $"{DescribeType(header.Type)} '{JumbfFormatting.FormatBoxType(header.Type)}'";
            return new NodeParseResult(
                title,
                node.Range,
                node.Range,
                fields.ToImmutable(),
                [.. fields.Diagnostics]);
        }

        var fallback = context.CreateFieldList();
        fallback.Derived("<Length>", node.Range.Length, node.Range);
        return new NodeParseResult(node.Name, node.Range, node.Range, fallback.ToImmutable(), [.. fallback.Diagnostics]);
    }

    private static void AppendBoxFields(
        ParseContext context,
        FieldList fields,
        JumbfBoxHeader header,
        FormatNode node)
    {
        fields.Raw(
            "LBox",
            header.HeaderLength == 16
                ? string.Create(CultureInfo.InvariantCulture, $"1 (XLBox {header.Length})")
                : header.Length.ToString(CultureInfo.InvariantCulture),
            new SourceRange(header.Offset, 4));

        if (!header.IsValidLength)
        {
            fields.Warning(
                DiagnosticCodes.InvalidLength,
                $"JUMBF box '{header.Type}' declares a length smaller than its header.",
                new SourceRange(header.Offset, header.HeaderLength));
            return;
        }

        if (!header.IsComplete)
        {
            fields.Warning(
                DiagnosticCodes.TruncatedPayload,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"JUMBF box '{header.Type}' extends beyond the end of its parent; the range is clamped."),
                node.Range);
        }

        var dataRange = new SourceRange(header.DataOffset, Math.Max(0, header.End - header.DataOffset));
        switch (header.Type)
        {
            case "jumb":
                fields.Derived("<ChildCount>", node.Children.Length, dataRange);
                break;
            case "jumd":
                ParseDescription(context, fields, dataRange);
                break;
            case "cbor":
                ParseCbor(context, fields, dataRange);
                break;
            case "json":
                ParseJson(fields, dataRange);
                break;
            case "bfdb":
                ParseEmbeddedFileDescription(context, fields, dataRange);
                break;
            case "bidb":
                fields.Derived("<EmbeddedFileDataLength>", dataRange.Length, dataRange);
                break;
            case "c2sh":
                fields.Derived("<SaltLength>", dataRange.Length, dataRange);
                break;
            default:
                // Unknown box type: the payload really is unidentified data.
                fields.Derived("<UnparsedLength>", dataRange.Length, dataRange);
                fields.Note("Unknown JUMBF box type; the payload is not interpreted.", dataRange);
                break;
        }
    }

    private static void ParseDescription(ParseContext context, FieldList fields, SourceRange dataRange)
    {
        if (dataRange.Length < 17)
        {
            fields.Warning(
                DiagnosticCodes.TruncatedPayload,
                "The JUMBF description box is shorter than its UUID and toggle byte.",
                dataRange);
            return;
        }

        Span<byte> uuid = stackalloc byte[16];
        if (SourceRead.ReadAtMost(context.Source, dataRange.Offset, uuid) < uuid.Length)
        {
            fields.Warning(DiagnosticCodes.TruncatedPayload, "The JUMBF description UUID is truncated.", dataRange);
            return;
        }

        var typeText = JumbfFormatting.FormatTypeUuid(uuid);
        fields.Raw("Type", typeText, new SourceRange(dataRange.Offset, 16));
        fields.Derived("<TypeName>", JumbfFormatting.DescribeTypeUuid(uuid), new SourceRange(dataRange.Offset, 16));

        var reader = new BigEndianReader(context.Source, dataRange.Offset + 16, dataRange.Length - 16);
        if (!reader.TryByte(out var toggles))
        {
            return;
        }

        fields.Raw("Toggles", JumbfFormatting.FormatToggles(toggles), reader.LastRange);

        if ((toggles & 0x02) != 0)
        {
            ReadLabel(context, fields, reader);
        }

        if ((toggles & 0x04) != 0)
        {
            if (reader.TryUInt32BE(out var id))
            {
                fields.Raw("ID", $"0x{id:X8}", reader.LastRange);
            }
        }

        if ((toggles & 0x08) != 0)
        {
            Span<byte> signature = stackalloc byte[32];
            if (reader.TryReadBytes(signature))
            {
                fields.Raw("Signature", HexFormatting.Format(signature, 32), reader.LastRange);
            }
        }

        if ((toggles & 0x10) != 0)
        {
            ParsePrivateField(context, fields, reader);
        }

        if (reader.Remaining > 0)
        {
            fields.Derived("<UnparsedLength>", reader.Remaining, reader.CurrentRange);
            fields.Note(
                "Bytes remain after the fields declared by the toggle mask; they are not interpreted.",
                reader.CurrentRange);
            reader.SkipRemaining();
        }
    }

    private static void ReadLabel(ParseContext context, FieldList fields, BigEndianReader reader)
    {
        // The label is NUL-terminated UTF-8 and may not contain control characters.
        if (!reader.TryReadNullTerminated(
                context.Limits.MaxStringBytes,
                out var bytes,
                out var range,
                out var exceeded))
        {
            fields.Warning(
                exceeded ? DiagnosticCodes.LimitString : DiagnosticCodes.InvalidLength,
                exceeded
                    ? "'Label' exceeds the configured string limit before its null terminator."
                    : "'Label' is not terminated by a null byte.",
                range);
            reader.SkipRemaining();
            return;
        }

        if (!Utf8.IsValid(bytes))
        {
            fields.Warning(DiagnosticCodes.InvalidEncoding, "The JUMBF label is not valid UTF-8.", range);
        }

        fields.Raw("Label", TextDecoding.Display(bytes, Encoding.UTF8) + "\\0", range);
    }

    private static void ParsePrivateField(ParseContext context, FieldList fields, BigEndianReader reader)
    {
        // The private field is one complete box; C2PA uses it for the optional c2sh salt.
        var privateStart = reader.Position;
        if (!TryReadHeader(context.Source, privateStart, privateStart + reader.Remaining, out var header))
        {
            fields.Derived("<UnparsedLength>", reader.Remaining, reader.CurrentRange);
            fields.Note("The JUMBF private field is too short to hold a box header.", reader.CurrentRange);
            reader.SkipRemaining();
            return;
        }

        var privateRange = new SourceRange(header.Offset, header.End - header.Offset);
        fields.Raw(
            "Private",
            $"{JumbfFormatting.FormatBoxType(header.Type)} ({header.Length} byte(s))",
            privateRange);

        if (!header.IsValidLength || !header.IsComplete)
        {
            fields.Warning(
                DiagnosticCodes.TruncatedPayload,
                "The JUMBF private box extends beyond the description box.",
                privateRange);
            reader.SkipRemaining();
            return;
        }

        if (header.Type == "c2sh")
        {
            fields.Derived(
                "<Salt>",
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"{header.Length - header.HeaderLength} byte(s)"),
                new SourceRange(header.DataOffset, header.End - header.DataOffset));
        }

        reader.Skip(header.End - reader.Position);
    }

    private static void ParseCbor(ParseContext context, FieldList fields, SourceRange dataRange)
    {
        if (dataRange.Length == 0)
        {
            fields.Derived("<PayloadLength>", 0, dataRange);
            return;
        }

        var limit = (int)Math.Min(dataRange.Length, Math.Min(context.Limits.MaxBlobBytes, int.MaxValue));
        var bytes = new byte[limit];
        var read = SourceRead.ReadAtMost(context.Source, dataRange.Offset, bytes);
        if (read < bytes.Length)
        {
            Array.Resize(ref bytes, read);
        }

        if (limit < dataRange.Length)
        {
            fields.Warning(
                DiagnosticCodes.LimitBlob,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"The CBOR payload is {dataRange.Length} byte(s); only the first {limit} are read."),
                dataRange);
        }

        if (!CborSummary.LooksLikeCbor(bytes))
        {
            fields.Derived("<PayloadLength>", dataRange.Length, dataRange);
            fields.Warning(DiagnosticCodes.InvalidEncoding, "The CBOR payload does not start with a valid data item.", dataRange);
            return;
        }

        // No private record cap: every scalar in the CBOR payload becomes a derived field. The walk is
        // data-driven and cancellable, so the payload size alone bounds the work.
        var summary = new List<Field>();
        var ok = CborSummary.TrySummarize(
            bytes,
            (key, value) =>
            {
                summary.Add(Field.Derived(string.Create(CultureInfo.InvariantCulture, $"<CBOR:{key}>"), value, dataRange));
                return true;
            },
            context.CancellationToken);

        if (!ok)
        {
            fields.Warning(
                DiagnosticCodes.InvalidEncoding,
                "The CBOR payload ends inside a data item.",
                dataRange);
        }

        fields.Derived("<PayloadLength>", dataRange.Length, dataRange);
        foreach (var field in summary)
        {
            fields.Derived(field.Key, field.Value, dataRange);
        }
    }

    private static void ParseJson(FieldList fields, SourceRange dataRange)
    {
        // JSON assertions are plain UTF-8 text; the parser shows the text and does not model the schema.
        fields.Derived("<PayloadLength>", dataRange.Length, dataRange);
        if (dataRange.Length > 0)
        {
            fields.Derived("<JSON>", "text payload; select Export Raw for the full document", dataRange);
        }
    }

    private static void ParseEmbeddedFileDescription(ParseContext context, FieldList fields, SourceRange dataRange)
    {
        if (dataRange.Length == 0)
        {
            fields.Derived("<PayloadLength>", 0, dataRange);
            return;
        }

        var reader = new BigEndianReader(context.Source, dataRange.Offset, dataRange.Length);
        if (!reader.TryByte(out var flags))
        {
            return;
        }

        fields.Raw("Control", JumbfFormatting.FormatEmbeddedFileControl(flags), reader.LastRange);

        if (!reader.TryReadNullTerminated(
                context.Limits.MaxStringBytes,
                out var mediaType,
                out var mediaRange,
                out var exceeded))
        {
            fields.Warning(
                exceeded ? DiagnosticCodes.LimitString : DiagnosticCodes.InvalidLength,
                exceeded
                    ? "'Media Type' exceeds the configured string limit before its null terminator."
                    : "'Media Type' is not terminated by a null byte.",
                mediaRange);
            reader.SkipRemaining();
            return;
        }

        fields.Raw("Media Type", TextDecoding.Display(mediaType, Encoding.UTF8) + "\\0", mediaRange);

        // The optional file name is present only when the control byte says so.
        if ((flags & 0x01) != 0 && reader.Remaining > 0)
        {
            if (reader.TryReadNullTerminated(
                    context.Limits.MaxStringBytes,
                    out var fileName,
                    out var nameRange,
                    out var nameExceeded))
            {
                fields.Raw("File Name", TextDecoding.Display(fileName, Encoding.UTF8) + "\\0", nameRange);
            }
            else
            {
                fields.Warning(
                    nameExceeded ? DiagnosticCodes.LimitString : DiagnosticCodes.InvalidLength,
                    "'File Name' is not terminated by a null byte.",
                    nameRange);
            }
        }

        if (reader.Remaining > 0)
        {
            fields.Derived("<UnparsedLength>", reader.Remaining, reader.CurrentRange);
            reader.SkipRemaining();
        }
    }

    public static string FormatStableId(long offset) =>
        string.Create(CultureInfo.InvariantCulture, $"{StableIdPrefix}{offset}");

    public static bool TryGetOffset(string? stableId, out long offset)
    {
        offset = 0;
        return stableId is not null
            && stableId.StartsWith(StableIdPrefix, StringComparison.Ordinal)
            && long.TryParse(
                stableId.AsSpan(StableIdPrefix.Length),
                NumberStyles.Integer,
                CultureInfo.InvariantCulture,
                out offset);
    }

    /// <summary>Official box type name shown in the title.</summary>
    public static string DescribeType(string type) => type switch
    {
        "jumb" => "JUMBF Superbox",
        "jumd" => "JUMBF Description Box",
        "cbor" => "CBORContentBox",
        "json" => "JSONContentBox",
        "xml" => "XMLContentBox",
        "uuid" => "UUIDContentBox",
        "jp2c" => "CodestreamContentBox",
        "bfdb" => "EmbeddedFileDescriptionBox",
        "bidb" => "EmbeddedFileDataBox",
        "c2sh" => "C2PASaltBox",
        _ => "UnknownJumbfBox",
    };

    /// <summary>
    /// Frames the box stream in <c>[start, end)</c>. When <paramref name="incompleteIsContinuation"/>
    /// is set, a box that continues past <paramref name="end"/> is not reported as an error: the
    /// carrier (a JPEG XT packet) tells us the remainder follows in later packets.
    /// </summary>
    public static ImmutableArray<FormatNode> BuildBoxes(
        ParseContext context,
        long start,
        long end,
        string formatId,
        bool incompleteIsContinuation = false)
    {
        ArgumentNullException.ThrowIfNull(context);
        var builder = ImmutableArray.CreateBuilder<FormatNode>();
        var position = start;

        // Nesting depth is not capped: the loop is data-driven (each level consumes at least an
        // 8-byte header) and every read is cancellable, so a hostile chain cannot stall the parser.
        while (position + 8 <= end)
        {
            context.ThrowIfCancellationRequested();

            if (!TryReadHeader(context.Source, position, end, out var header))
            {
                context.Diagnostics.Warning(
                    DiagnosticCodes.TruncatedHeader,
                    "A JUMBF box header could not be read.",
                    SourceRange.FromBounds(position, end));
                builder.Add(new FormatNode(
                    "<unparsed data>",
                    NodeKind.Unparsed,
                    SourceRange.FromBounds(position, end),
                    formatId: formatId));
                return builder.ToImmutable();
            }

            if (!header.IsValidLength)
            {
                context.Diagnostics.Warning(
                    DiagnosticCodes.InvalidLength,
                    $"JUMBF box '{header.Type}' declares a length smaller than its header.",
                    SourceRange.FromBounds(position, Math.Min(end, position + 8)));
                builder.Add(new FormatNode(
                    header.Type,
                    NodeKind.Unparsed,
                    SourceRange.FromBounds(position, Math.Min(end, position + 8)),
                    formatId: formatId,
                    stableId: FormatStableId(position)));
                position = Math.Min(end, position + 8);
                continue;
            }

            if (!header.IsComplete && !incompleteIsContinuation)
            {
                context.Diagnostics.Warning(
                    DiagnosticCodes.TruncatedPayload,
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"JUMBF box '{header.Type}' extends beyond its parent; the range is clamped to the parent end."),
                    SourceRange.FromBounds(position, header.End));
            }

            var children = ImmutableArray<FormatNode>.Empty;
            var kind = NodeKind.Leaf;
            if (header.Type == "jumb")
            {
                kind = NodeKind.Container;
                if (header.DataOffset < header.End)
                {
                    children = BuildBoxes(context, header.DataOffset, header.End, formatId, incompleteIsContinuation);
                }
            }
            else if (!IsInterpreted(header.Type))
            {
                kind = NodeKind.Unparsed;
            }

            builder.Add(new FormatNode(
                header.Type,
                kind,
                SourceRange.FromBounds(position, header.End),
                new SourceRange(header.DataOffset, Math.Max(0, header.End - header.DataOffset)),
                children,
                formatId,
                FormatStableId(position)));

            if (!header.IsComplete)
            {
                return builder.ToImmutable();
            }

            position = header.End;
        }

        if (position < end)
        {
            context.Diagnostics.Warning(
                DiagnosticCodes.TruncatedHeader,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"{end - position} trailing byte(s) cannot form a JUMBF box header."),
                SourceRange.FromBounds(position, end));
            builder.Add(new FormatNode(
                "<trailing data>",
                NodeKind.Unparsed,
                SourceRange.FromBounds(position, end),
                formatId: formatId));
        }

        return builder.ToImmutable();
    }
}

/// <summary>One parsed JUMBF box prefix.</summary>
internal readonly record struct JumbfBoxHeader(
    long Offset,
    long Length,
    string Type,
    int HeaderLength,
    long DataOffset,
    long End,
    bool IsComplete,
    bool IsValidLength);
