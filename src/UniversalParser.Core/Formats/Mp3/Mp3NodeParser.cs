using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Globalization;
using UniversalParser.Core.Binary;
using UniversalParser.Core.Formats.Embedded;
using UniversalParser.Core.Model;
using UniversalParser.Core.Parsing;

namespace UniversalParser.Core.Formats.Mp3;

/// <summary>
/// Re-reads one MPEG audio node on demand: the root summary, one frame header, the leading ID3v2
/// tag (shared <see cref="Id3Parser"/>), or a trailing ID3v1/APEv2 tag. Audio payloads are never
/// decoded; frames report their header fields and length only.
/// </summary>
internal static class Mp3NodeParser
{
    public static NodeParseResult Parse(ParseContext context, FormatNode node)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(node);

        if (node.StableId == "mp3-root")
        {
            return ParseRoot(node);
        }

        if (node.StableId == "mp3:id3v2")
        {
            return ParseId3v2(context, node);
        }

        if (node.StableId == "mp3:audio")
        {
            return ParseAudioGroup(node);
        }

        if (node.StableId?.StartsWith("mp3:frame:", StringComparison.Ordinal) == true
            || node.StableId?.StartsWith("mp3:vbr:", StringComparison.Ordinal) == true)
        {
            return ParseFrame(context, node);
        }

        if (node.StableId?.StartsWith("mp3:trailer:", StringComparison.Ordinal) == true)
        {
            return ParseTrailer(context, node);
        }

        var fields = context.CreateFieldList();
        fields.Derived("<Length>", node.Range.Length, node.Range);
        return Result(node, fields);
    }

    private static NodeParseResult ParseRoot(FormatNode node)
    {
        var fields = new FieldList(int.MaxValue);
        fields.Derived("<FileSize>", node.Range.Length, node.Range);

        var audio = node.Children.FirstOrDefault(static child => child.StableId == "mp3:audio");
        if (audio is not null)
        {
            fields.Derived("<FrameCount>", audio.Children.Length, audio.Range);
            fields.Derived("<AudioDataLength>", audio.Range.Length, audio.Range);
        }
        else
        {
            fields.Derived("<FrameCount>", 0, node.Range);
        }

        var id3v2 = node.Children.FirstOrDefault(static child => child.StableId == "mp3:id3v2");
        if (id3v2 is not null)
        {
            fields.Derived("<Id3v2Length>", id3v2.Range.Length, id3v2.Range);
        }

        var trailer = node.Children.FirstOrDefault(
            static child => child.StableId?.StartsWith("mp3:trailer:", StringComparison.Ordinal) == true);
        if (trailer is not null)
        {
            fields.Derived("<TrailerTag>", trailer.Name, trailer.Range);
            fields.Derived("<TrailerTagLength>", trailer.Range.Length, trailer.Range);
        }

        return Result(node, fields);
    }

    private static NodeParseResult ParseId3v2(ParseContext context, FormatNode node)
    {
        var fields = context.CreateFieldList();
        if (!Mp3TagLocator.TryReadId3v2(context.Source, node.Range.Offset, out var tag))
        {
            fields.Warning(DiagnosticCodes.InvalidSignature, "The ID3v2 tag header could not be read.", node.Range);
            return Result(node, fields);
        }

        // The shared ID3 parser owns the tag header and every frame; it is bounded by ParseLimits
        // and yields one flat field list, which is exactly what a leaf tag node needs. Its scope
        // prefix is a plain name, not a dotted path segment.
        Id3Parser.Parse(
            context.Source,
            tag.Offset,
            node.Range.Length,
            context.Limits,
            fields,
            "tag",
            context.CancellationToken);

        fields.Derived("<TagPayloadLength>", tag.PayloadLength, new SourceRange(tag.Offset + 6, 4));
        fields.Derived("<TagFooterPresent>", tag.HasFooter ? "yes" : "no", node.Range);

        return Result(node, fields, "ID3v2 'ID3'");
    }

    private static NodeParseResult ParseAudioGroup(FormatNode node)
    {
        var fields = new FieldList(int.MaxValue);
        fields.Derived("<FrameCount>", node.Children.Length, node.Range);
        fields.Derived("<AudioDataLength>", node.Range.Length, node.Range);
        return Result(node, fields, "AudioFrames");
    }

    private static NodeParseResult ParseFrame(ParseContext context, FormatNode node)
    {
        var fields = context.CreateFieldList();
        if (!Mp3FrameHeader.TryRead(context.Source, node.Range.Offset, node.Range.End, out var header))
        {
            fields.Warning(
                DiagnosticCodes.InvalidSignature,
                "The MPEG audio frame header could not be read.",
                node.Range);
            return Result(node, fields);
        }

        var headerRange = new SourceRange(node.Range.Offset, Mp3Constants.FrameHeaderLength);
        fields.Raw("Version", Mp3FrameHeader.FormatVersion(header.Version), headerRange);
        fields.Raw("Layer", Mp3FrameHeader.FormatLayer(header.Layer), headerRange);
        fields.Raw("Protection bit", header.HasCrc ? "0 (CRC protected)" : "1 (Not protected)", headerRange);
        fields.Raw("Bitrate index", header.BitrateIndex, headerRange);
        fields.Raw(
            "Bitrate",
            header.BitrateKbps > 0
                ? string.Create(CultureInfo.InvariantCulture, $"{header.BitrateKbps} kbit/s")
                : "free format",
            headerRange);
        fields.Raw("Sampling frequency index", header.SamplingIndex, headerRange);
        fields.Raw(
            "Sampling frequency",
            header.SamplingFrequency > 0
                ? string.Create(CultureInfo.InvariantCulture, $"{header.SamplingFrequency} Hz")
                : "reserved",
            headerRange);
        fields.Raw("Padding bit", header.Padding ? 1 : 0, headerRange);
        fields.Raw("Private bit", header.IsPrivate ? 1 : 0, headerRange);
        fields.Raw("Channel mode", Mp3FrameHeader.FormatChannelMode(header.ChannelMode), headerRange);
        fields.Raw(
            "Mode extension",
            Mp3FrameHeader.FormatModeExtension(header.Layer, header.ChannelMode, header.ModeExtension),
            headerRange);
        fields.Raw("Copyright", header.Copyright ? "1 (Protected)" : "0 (Not protected)", headerRange);
        fields.Raw("Original", header.Original ? "1 (Original media)" : "0 (Copy of original media)", headerRange);
        fields.Raw("Emphasis", Mp3FrameHeader.FormatEmphasis(header.Emphasis), headerRange);

        fields.Derived("<FrameLength>", node.Range.Length, node.Range);
        fields.Derived("<SamplesPerFrame>", header.SamplesPerFrame, node.Range);
        if (header.FrameDurationSeconds > 0)
        {
            fields.Derived(
                "<FrameDurationSeconds>",
                header.FrameDurationSeconds.ToString("R", CultureInfo.InvariantCulture),
                node.Range);
        }

        var isVbr = node.StableId?.StartsWith("mp3:vbr:", StringComparison.Ordinal) == true;
        if (isVbr)
        {
            Mp3VbrHeader.Parse(
                context.Source,
                header,
                node.Range.End,
                fields,
                context.CancellationToken);
        }

        var title = isVbr
            ? string.Create(CultureInfo.InvariantCulture, $"VbrHeader '0x{node.Range.Offset:X}'")
            : node.Name;
        return Result(node, fields, title);
    }

    private static NodeParseResult ParseTrailer(ParseContext context, FormatNode node)
    {
        var fields = context.CreateFieldList();
        var kind = node.StableId?.Contains("Id3v1Extended", StringComparison.Ordinal) == true
            ? Mp3TagLocator.TagKind.Id3v1Extended
            : node.StableId?.Contains("Ape", StringComparison.Ordinal) == true
                ? Mp3TagLocator.TagKind.Ape
                : Mp3TagLocator.TagKind.Id3v1;

        fields.Derived("<TagLength>", node.Range.Length, node.Range);
        switch (kind)
        {
            case Mp3TagLocator.TagKind.Id3v1:
                ParseId3v1(context, node, fields);
                break;
            case Mp3TagLocator.TagKind.Id3v1Extended:
                ParseId3v1Extended(context, node, fields);
                break;
            case Mp3TagLocator.TagKind.Ape:
                ParseApe(context, node, fields);
                break;
        }

        return Result(node, fields, $"{Mp3TagLocator.Describe(kind)} 'TAG'");
    }

    /// <summary>ID3v1 / ID3v1.1 fixed 128-byte layout.</summary>
    private static void ParseId3v1(ParseContext context, FormatNode node, FieldList fields)
    {
        if (node.Range.Length < Mp3Constants.Id3v1Length)
        {
            fields.Warning(DiagnosticCodes.TruncatedPayload, "The ID3v1 tag is shorter than 128 bytes.", node.Range);
            return;
        }

        Span<byte> fixedBytes = stackalloc byte[Mp3Constants.Id3v1Length];
        if (SourceRead.ReadAtMost(context.Source, node.Range.Offset, fixedBytes) < fixedBytes.Length)
        {
            fields.Warning(DiagnosticCodes.TruncatedPayload, "The ID3v1 tag is truncated.", node.Range);
            return;
        }

        fields.Raw("Title", Mp3Formatting.FormatFixedText(fixedBytes[3..33]), new SourceRange(node.Range.Offset + 3, 30));
        fields.Raw("Artist", Mp3Formatting.FormatFixedText(fixedBytes[33..63]), new SourceRange(node.Range.Offset + 33, 30));
        fields.Raw("Album", Mp3Formatting.FormatFixedText(fixedBytes[63..93]), new SourceRange(node.Range.Offset + 63, 30));
        fields.Raw("Year", Mp3Formatting.FormatFixedText(fixedBytes[93..97]), new SourceRange(node.Range.Offset + 93, 4));
        fields.Raw("Comment", Mp3Formatting.FormatFixedText(fixedBytes[97..127]), new SourceRange(node.Range.Offset + 97, 30));

        // ID3v1.1 reuses the last two comment bytes for track number and a zero marker.
        if (fixedBytes[125] == 0 && fixedBytes[126] != 0)
        {
            fields.Raw("Track", fixedBytes[126], new SourceRange(node.Range.Offset + 126, 1));
        }

        fields.Raw("Genre", Mp3Formatting.FormatGenre(fixedBytes[127]), new SourceRange(node.Range.Offset + 127, 1));
    }

    private static void ParseId3v1Extended(ParseContext context, FormatNode node, FieldList fields)
    {
        if (node.Range.Length < Mp3Constants.Id3v1ExtendedLength)
        {
            fields.Warning(DiagnosticCodes.TruncatedPayload, "The ID3v1 extended tag is shorter than 227 bytes.", node.Range);
            return;
        }

        Span<byte> fixedBytes = stackalloc byte[Mp3Constants.Id3v1ExtendedLength];
        if (SourceRead.ReadAtMost(context.Source, node.Range.Offset, fixedBytes) < fixedBytes.Length)
        {
            fields.Warning(DiagnosticCodes.TruncatedPayload, "The ID3v1 extended tag is truncated.", node.Range);
            return;
        }

        // "TAG+" (4) + title (60) + artist (60) + album (60) + speed (1) + genre (60) ...
        fields.Raw("Title", Mp3Formatting.FormatFixedText(fixedBytes[4..64]), new SourceRange(node.Range.Offset + 4, 60));
        fields.Raw("Artist", Mp3Formatting.FormatFixedText(fixedBytes[64..124]), new SourceRange(node.Range.Offset + 64, 60));
        fields.Raw("Album", Mp3Formatting.FormatFixedText(fixedBytes[124..184]), new SourceRange(node.Range.Offset + 124, 60));
        fields.Raw("Speed", fixedBytes[184], new SourceRange(node.Range.Offset + 184, 1));
        fields.Raw("Genre", Mp3Formatting.FormatFixedText(fixedBytes[185..245]), new SourceRange(node.Range.Offset + 185, 60));
    }

    private static void ParseApe(ParseContext context, FormatNode node, FieldList fields)
    {
        // APEv2 tags store little-endian sizes and a length-prefixed key/value list.
        var reader = new SourceReader(context.Source, node.Range.Offset, node.Range.Length);
        var headerLength = node.Range.Length >= Mp3Constants.ApeFooterLength + 32 && IsApeHeader(context, node)
            ? 32
            : 0;
        if (headerLength > 0)
        {
            reader.Skip(headerLength);
        }

        Span<byte> footer = stackalloc byte[Mp3Constants.ApeFooterLength];
        if (SourceRead.ReadAtMost(
                context.Source,
                node.Range.End - Mp3Constants.ApeFooterLength,
                footer) < footer.Length)
        {
            fields.Warning(DiagnosticCodes.TruncatedPayload, "The APEv2 footer is truncated.", node.Range);
            return;
        }

        fields.Raw("Preamble", Mp3Formatting.FormatText(footer[..8]), new SourceRange(node.Range.End - 32, 8));
        fields.Raw(
            "Version",
            BinaryPrimitives.ReadUInt32LittleEndian(footer[8..]),
            new SourceRange(node.Range.End - 24, 4));
        fields.Raw(
            "TagSize",
            BinaryPrimitives.ReadUInt32LittleEndian(footer[12..]),
            new SourceRange(node.Range.End - 20, 4));
        fields.Raw(
            "ItemCount",
            BinaryPrimitives.ReadUInt32LittleEndian(footer[16..]),
            new SourceRange(node.Range.End - 16, 4));
        fields.Raw(
            "Flags",
            string.Create(
                CultureInfo.InvariantCulture,
                $"0x{BinaryPrimitives.ReadUInt32LittleEndian(footer[20..]):X8}"),
            new SourceRange(node.Range.End - 12, 4));

        // APEv2 stores its own item count; read every declared item. The loop is bounded by the
        // tag's physical size, so no private cap is needed.
        var itemCount = BinaryPrimitives.ReadUInt32LittleEndian(footer[16..]);
        var cursor = reader.Position;
        var valueLength = node.Range.End - Mp3Constants.ApeFooterLength;
        var items = new List<string>();
        Span<byte> sizes = stackalloc byte[8];
        Span<byte> keyBuffer = stackalloc byte[64];
        for (var index = 0u; index < itemCount; index++)
        {
            context.ThrowIfCancellationRequested();
            if (cursor + 8 > valueLength)
            {
                fields.Warning(
                    DiagnosticCodes.TruncatedPayload,
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"APEv2 declares {itemCount} item(s) but only {items.Count} fit inside the tag."),
                    node.Range);
                break;
            }

            if (SourceRead.ReadAtMost(context.Source, node.Range.Offset + cursor, sizes) < sizes.Length)
            {
                break;
            }

            var length = BinaryPrimitives.ReadUInt32LittleEndian(sizes);
            var flagsValue = BinaryPrimitives.ReadUInt32LittleEndian(sizes[4..]);
            cursor += 8;
            if (cursor + length > valueLength)
            {
                break;
            }

            var keyLength = (int)Math.Min(length, 64);
            if (SourceRead.ReadAtMost(context.Source, node.Range.Offset + cursor, keyBuffer[..keyLength]) < keyLength)
            {
                break;
            }

            var separator = keyBuffer[..keyLength].IndexOf((byte)0);
            var keyText = separator > 0
                ? Mp3Formatting.FormatText(keyBuffer[..separator])
                : string.Empty;
            items.Add(string.Create(
                CultureInfo.InvariantCulture,
                $"{keyText} ({(length - Math.Max(0, separator + 1))} byte(s), flags 0x{flagsValue:X8})"));
            cursor += length;
        }

        fields.Derived("<ItemCount>", items.Count, node.Range);
        for (var index = 0; index < items.Count; index++)
        {
            fields.Derived(string.Create(CultureInfo.InvariantCulture, $"<Item[{index}]>"), items[index], node.Range);
        }
    }

    private static bool IsApeHeader(ParseContext context, FormatNode node)
    {
        Span<byte> signature = stackalloc byte[8];
        return SourceRead.ReadAtMost(context.Source, node.Range.Offset, signature) == signature.Length
            && signature.SequenceEqual(Mp3Constants.ApeIdentifier);
    }

    private static NodeParseResult Result(FormatNode node, FieldList fields, string? title = null) =>
        new(
            title ?? node.Name,
            node.Range,
            node.Range,
            fields.ToImmutable(),
            [.. fields.Diagnostics]);
}
