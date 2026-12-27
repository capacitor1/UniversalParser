using System.Buffers;
using System.Collections.Frozen;
using System.Collections.Immutable;
using System.Text;
using UniversalParser.Core.Binary;
using UniversalParser.Core.Formats.Embedded;
using UniversalParser.Core.Model;
using UniversalParser.Core.Parsing;

namespace UniversalParser.Core.Formats.Jpeg;

/// <summary>
/// APP marker numbers describe the envelope, not its contents. Register a handler here when an
/// embedded format is supported; a recognised signature without a handler keeps its body unparsed.
/// Every identifier is dispatched by its signature bytes, never by the APP number, so an Exif, JUMBF
/// or MPF body is recognised in whichever APPn segment carries it.
/// </summary>
internal static class JpegApplicationDispatcher
{
    private static readonly FrozenDictionary<string, ApplicationFormat> Formats = new ApplicationFormat[]
    {
        new("Exif", "Exif metadata", (context, _, fields, data, _) => ParseExif(context, fields, data)),
        new("ICC_PROFILE", "ICC profile", (context, _, fields, data, _) => JpegIccProfile.Parse(context, fields, data)),
        new("MPF", "Multi-Picture Format (CIPA DC-007)", (context, _, fields, data, _) => JpegMultiPicture.Parse(context, fields, data)),
        new("Photoshop 3.0", "Photoshop image resources (8BIM)", (context, _, fields, data, _) => PhotoshopImageResources.ParseList(context, fields, data)),
        new("Adobe", "Adobe application data", NullTerminated: false),
        new(
            "JP",
            "JPEG XT box / JUMBF superbox (ISO/IEC 18477-3, 19566-5)",
            (context, node, fields, data, payload) => JpegJumbf.Parse(context, node!, fields, data, payload),
            NullTerminated: false,
            JpegJumbf.ResolvePacket),
        new("http://ns.adobe.com/xap/1.0/", "Adobe XMP document", (context, _, fields, data, _) => XmpText.Parse(context, fields, data)),
        new("JFIF", "JPEG File Interchange Format"),
        new("JFXX", "JFIF extension"),
    }.ToFrozenDictionary(static format => format.Identifier, StringComparer.Ordinal);

    private static readonly int LongestSignature = Formats.Values.Max(static format => format.Signature.Length);

    /// <summary>
    /// Decides how a segment is represented in the tree. Only registered signatures are inspected
    /// while building the tree; the full Identifier and embedded metadata are read lazily when the
    /// user selects the node.
    /// </summary>
    public static ApplicationMatch Match(ParseContext context, SourceRange payload)
    {
        ArgumentNullException.ThrowIfNull(context);
        context.ThrowIfCancellationRequested();
        var limit = (int)Math.Min(Math.Min(LongestSignature, payload.Length), context.Limits.MaxStringBytes);
        Span<byte> prefix = stackalloc byte[LongestSignature];
        var read = SourceRead.ReadAtMost(context.Source, payload.Offset, prefix[..limit]);
        foreach (var format in Formats.Values)
        {
            if (format.Handler is null || !prefix[..read].StartsWith(format.Signature))
            {
                continue;
            }

            // Payloads with their own framing (JPEG XT) decide between leaf and container in one
            // pass; a recognisable "JP" payload that is not a superbox still becomes a leaf.
            if (format.Resolve is { } resolve)
            {
                return resolve(context, payload);
            }

            return new ApplicationMatch(ApplicationFormatKind.Leaf, null);
        }

        return new ApplicationMatch(ApplicationFormatKind.None, null);
    }

    public static void Parse(ParseContext context, FormatNode node, FieldList fields, SourceRange payload)
    {
        var identifier = ReadIdentifier(context, payload);
        if (identifier.Range.Length > 0)
        {
            var terminated = identifier.Range.Length > identifier.Value.Length;
            var value = JpegFormatting.EscapeText(identifier.Value) + (terminated ? "\\0" : string.Empty);
            fields.Raw("Identifier", value, identifier.Range);
        }

        if (!identifier.Complete)
        {
            if (identifier.LimitReached)
            {
                fields.Warning(
                    DiagnosticCodes.LimitString,
                    $"The APP identifier exceeds the {context.Limits.MaxStringBytes}-byte string limit.",
                    identifier.Range);
            }

            KeepUnparsed(fields, payload);
            return;
        }

        var body = SourceRange.FromBounds(identifier.Range.End, payload.End);
        if (Formats.TryGetValue(identifier.Value, out var format)
            && (format.Resolve is not { } resolve || resolve(context, payload).Kind != ApplicationFormatKind.None))
        {
            fields.Derived("<ApplicationFormat>", format.Description, identifier.Range);
            if (format.Handler is { } handler)
            {
                handler(context, node, fields, new BigEndianReader(context.Source, body.Offset, body.Length), payload);
                return;
            }
        }

        KeepUnparsed(fields, body);
    }

    private static IdentifierRead ReadIdentifier(ParseContext context, SourceRange payload)
    {
        var maximum = Math.Min(payload.Length, context.Limits.MaxStringBytes);
        var bytes = new ArrayBufferWriter<byte>();
        Span<byte> buffer = stackalloc byte[256];
        var consumed = 0L;
        while (consumed < maximum)
        {
            context.ThrowIfCancellationRequested();
            var count = checked((int)Math.Min(buffer.Length, maximum - consumed));
            var read = SourceRead.ReadAtMost(context.Source, payload.Offset + consumed, buffer[..count]);
            if (read == 0)
            {
                break;
            }

            if (consumed == 0)
            {
                foreach (var format in Formats.Values)
                {
                    // Fixed-width signatures: "Adobe" (TN 5116) is followed by a uint16 version, and
                    // "JP" is followed by the JPEG XT packet header. Their leading zero bytes are data,
                    // not string terminators. A short signature is accepted only when its own framing
                    // agrees, so data that merely starts with those two letters keeps its real bytes.
                    if (!format.NullTerminated
                        && buffer[..read].StartsWith(format.Signature)
                        && (format.Resolve is not { } resolve || resolve(context, payload).Kind != ApplicationFormatKind.None))
                    {
                        return new IdentifierRead(
                            format.Identifier, new SourceRange(payload.Offset, format.Signature.Length), true, false);
                    }
                }
            }

            var terminator = buffer[..read].IndexOf((byte)0);
            var textLength = terminator >= 0 ? terminator : read;
            bytes.Write(buffer[..textLength]);
            consumed += textLength;
            if (terminator >= 0)
            {
                return new IdentifierRead(
                    Encoding.Latin1.GetString(bytes.WrittenSpan),
                    new SourceRange(payload.Offset, consumed + 1),
                    true,
                    false);
            }
        }

        return new IdentifierRead(
            Encoding.Latin1.GetString(bytes.WrittenSpan),
            new SourceRange(payload.Offset, consumed),
            false,
            consumed == maximum && maximum < payload.Length);
    }

    private static void ParseExif(ParseContext context, FieldList fields, BigEndianReader data)
    {
        // The common string reader consumed "Exif\0"; Exif adds one more zero before TIFF.
        var remaining = data.CurrentRange;
        if (!data.TryByte(out var padding))
        {
            fields.Warning(DiagnosticCodes.TruncatedPayload, "The Exif header is missing its padding byte.", remaining);
            KeepUnparsed(fields, remaining);
            return;
        }

        if (padding != 0)
        {
            fields.Warning(DiagnosticCodes.InvalidSignature, "The Exif identifier must be followed by a second zero byte.", data.LastRange);
            KeepUnparsed(fields, remaining);
            return;
        }

        fields.Derived("<ExifPayloadLength>", data.Remaining, data.CurrentRange);
        ExifParser.Parse(
            context.Source,
            data.Position,
            data.Remaining,
            context.Limits,
            fields,
            string.Empty,
            context.CancellationToken);
    }

    private static void KeepUnparsed(FieldList fields, SourceRange range) =>
        fields.Derived("<UnparsedLength>", range.Length, range);

    private sealed record ApplicationFormat(
        string Identifier,
        string Description,
        ApplicationHandler? Handler = null,
        bool NullTerminated = true,
        Func<ParseContext, SourceRange, ApplicationMatch>? Resolve = null)
    {
        public byte[] Signature { get; } = Encoding.ASCII.GetBytes(Identifier + (NullTerminated ? "\0" : string.Empty));
    }

    private delegate void ApplicationHandler(
        ParseContext context,
        FormatNode? node,
        FieldList fields,
        BigEndianReader data,
        SourceRange payload);

    private readonly record struct IdentifierRead(string Value, SourceRange Range, bool Complete, bool LimitReached);
}

/// <summary>How one APPn payload is represented in the marker tree.</summary>
internal enum ApplicationFormatKind
{
    /// <summary>No registered identifier; the segment stays <see cref="NodeKind.Unparsed"/>.</summary>
    None,

    /// <summary>Registered identifier parsed as fields on a leaf node.</summary>
    Leaf,

    /// <summary>Registered identifier whose payload is a box stream shown as child nodes.</summary>
    Container,
}

/// <summary>Result of inspecting one APPn payload, with the child nodes for container payloads.</summary>
internal readonly record struct ApplicationMatch(ApplicationFormatKind Kind, ApplicationBoxStream? Boxes);

/// <summary>Child nodes for an APPn payload shown as a container, plus their source range.</summary>
internal sealed record ApplicationBoxStream(SourceRange Range, ImmutableArray<FormatNode> Children);
