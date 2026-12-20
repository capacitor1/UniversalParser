using System.Buffers.Binary;
using UniversalParser.Core.Binary;
using UniversalParser.Core.Parsing;

namespace UniversalParser.Core.Formats.Mp3;

/// <summary>
/// Recognises the optional VBR header that replaces the audio samples in the first MPEG frame:
/// LAME/Xing <c>Xing</c>/<c>Info</c> (ISO/IEC 11172-3 §2.4.3.4 side-information slot) and Fraunhofer
/// <c>VBRI</c> (fixed 32 bytes after the header). Only the declared totals are read; the seek table
/// is reported as a length.
/// </summary>
internal static class Mp3VbrHeader
{
    public enum Kind
    {
        None,
        Xing,
        Info,
        Vbri,
    }

    /// <summary>Locates a VBR header marker inside the first frame, without reading the payload.</summary>
    public static Kind Detect(IRandomAccessSource source, in Mp3FrameHeader header, long frameEnd)
    {
        ArgumentNullException.ThrowIfNull(source);

        // Xing/Info sits immediately after the side information; VBRI sits 32 bytes after the header.
        var xingOffset = header.Offset + Mp3Constants.FrameHeaderLength + header.SideInformationLength;
        if (xingOffset + 4 <= frameEnd && TryMatch(source, xingOffset, Mp3Constants.XingIdentifier))
        {
            return Kind.Xing;
        }

        if (xingOffset + 4 <= frameEnd && TryMatch(source, xingOffset, Mp3Constants.InfoIdentifier))
        {
            return Kind.Info;
        }

        var vbriOffset = header.Offset + Mp3Constants.FrameHeaderLength + 32;
        return vbriOffset + 4 <= frameEnd && TryMatch(source, vbriOffset, Mp3Constants.VbriIdentifier)
            ? Kind.Vbri
            : Kind.None;
    }

    /// <summary>Reads the VBR header fields for one frame node.</summary>
    public static void Parse(
        IRandomAccessSource source,
        in Mp3FrameHeader header,
        long frameEnd,
        FieldList fields,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(fields);

        var xingOffset = header.Offset + Mp3Constants.FrameHeaderLength + header.SideInformationLength;
        if (xingOffset + 8 <= frameEnd)
        {
            Span<byte> marker = stackalloc byte[4];
            if (SourceRead.ReadAtMost(source, xingOffset, marker) == marker.Length)
            {
                if (marker.SequenceEqual(Mp3Constants.XingIdentifier) || marker.SequenceEqual(Mp3Constants.InfoIdentifier))
                {
                    ParseXing(source, xingOffset, frameEnd, fields, cancellationToken);
                    return;
                }
            }
        }

        var vbriOffset = header.Offset + Mp3Constants.FrameHeaderLength + 32;
        if (vbriOffset + 4 <= frameEnd && TryMatch(source, vbriOffset, Mp3Constants.VbriIdentifier))
        {
            ParseVbri(source, vbriOffset, frameEnd, fields);
        }
    }

    private static void ParseXing(
        IRandomAccessSource source,
        long markerOffset,
        long frameEnd,
        FieldList fields,
        CancellationToken cancellationToken)
    {
        // Marker (4) + flags (4); the optional fields follow in a fixed order.
        if (markerOffset + 8 > frameEnd)
        {
            return;
        }

        Span<byte> head = stackalloc byte[8];
        if (SourceRead.ReadAtMost(source, markerOffset, head) < head.Length)
        {
            return;
        }

        var marker = System.Text.Encoding.Latin1.GetString(head[..4]);
        var flags = BinaryPrimitives.ReadUInt32BigEndian(head[4..]);
        fields.Raw("Marker", marker, new SourceRange(markerOffset, 4));
        fields.Raw("Flags", $"0x{flags:X8}", new SourceRange(markerOffset + 4, 4));

        var cursor = markerOffset + 8;
        var hasFrames = (flags & 0x0001) != 0;
        var hasBytes = (flags & 0x0002) != 0;
        var hasToc = (flags & 0x0004) != 0;
        var hasQuality = (flags & 0x0008) != 0;

        if (hasFrames)
        {
            cursor = ReadUInt32(source, cursor, frameEnd, "Frames", fields, cancellationToken);
        }

        if (hasBytes)
        {
            cursor = ReadUInt32(source, cursor, frameEnd, "Bytes", fields, cancellationToken);
        }

        if (hasToc)
        {
            if (cursor + 100 <= frameEnd)
            {
                fields.Derived("<TableOfContentsLength>", 100, new SourceRange(cursor, 100));
                cursor += 100;
            }
        }

        if (hasQuality)
        {
            _ = ReadUInt32(source, cursor, frameEnd, "Quality", fields, cancellationToken);
        }
    }

    private static long ReadUInt32(
        IRandomAccessSource source,
        long offset,
        long frameEnd,
        string key,
        FieldList fields,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (offset + 4 > frameEnd)
        {
            return frameEnd;
        }

        Span<byte> value = stackalloc byte[4];
        if (SourceRead.ReadAtMost(source, offset, value) < value.Length)
        {
            return frameEnd;
        }

        fields.Raw(key, BinaryPrimitives.ReadUInt32BigEndian(value), new SourceRange(offset, 4));
        return offset + 4;
    }

    private static void ParseVbri(IRandomAccessSource source, long markerOffset, long frameEnd, FieldList fields)
    {
        // VBRI: marker (4), version (u16), delay (u16), quality (u16), bytes (u32), frames (u32),
        // then the TOC entry count and scale.
        const int VbriHeaderLength = 26;
        if (markerOffset + VbriHeaderLength > frameEnd)
        {
            return;
        }

        Span<byte> value = stackalloc byte[VbriHeaderLength];
        if (SourceRead.ReadAtMost(source, markerOffset, value) < value.Length)
        {
            return;
        }

        fields.Raw("Marker", "VBRI", new SourceRange(markerOffset, 4));
        fields.Raw("Version", BinaryPrimitives.ReadUInt16BigEndian(value[4..]), new SourceRange(markerOffset + 4, 2));
        fields.Raw("Delay", BinaryPrimitives.ReadUInt16BigEndian(value[6..]), new SourceRange(markerOffset + 6, 2));
        fields.Raw("Quality", BinaryPrimitives.ReadUInt16BigEndian(value[8..]), new SourceRange(markerOffset + 8, 2));
        fields.Raw("Bytes", BinaryPrimitives.ReadUInt32BigEndian(value[10..]), new SourceRange(markerOffset + 10, 4));
        fields.Raw("Frames", BinaryPrimitives.ReadUInt32BigEndian(value[14..]), new SourceRange(markerOffset + 14, 4));
        fields.Raw(
            "TableOfContentsEntryCount",
            BinaryPrimitives.ReadUInt16BigEndian(value[18..]),
            new SourceRange(markerOffset + 18, 2));
        fields.Raw(
            "TableOfContentsScale",
            BinaryPrimitives.ReadUInt16BigEndian(value[20..]),
            new SourceRange(markerOffset + 20, 2));
    }

    private static bool TryMatch(IRandomAccessSource source, long offset, ReadOnlySpan<byte> signature)
    {
        Span<byte> buffer = stackalloc byte[4];
        var span = buffer[..signature.Length];
        return SourceRead.ReadAtMost(source, offset, span) == span.Length && span.SequenceEqual(signature);
    }
}
