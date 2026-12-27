using System.Buffers.Binary;
using System.Collections.Immutable;
using UniversalParser.Core.Binary;
using UniversalParser.Core.Formats.Embedded;
using UniversalParser.Core.Model;
using UniversalParser.Core.Parsing;

namespace UniversalParser.Core.Formats.Jpeg;

/// <summary>
/// The <c>JP</c> identifier of an APPn segment: the JPEG XT box file format (
/// ISO/IEC 18477-3).
/// </summary>
/// <remarks>
/// Every packet begins with <c>JP</c>, a 16-bit box instance number <c>En</c>, a 32-bit packet
/// sequence number <c>Z</c> (1-based), and then a repeated copy of the box header. A JUMBF superbox
/// (ISO/IEC 19566-5) — the container a C2PA manifest store travels in — is one such box, so
/// recognition requires a readable <c>jumb</c> box header. Requiring the box header is what keeps an
/// arbitrary payload that merely starts with the letters <c>JP</c> from being claimed as JPEG XT.
/// <para>
/// Packets are never joined across marker segments: a segment is a block, and the parser stays inside
/// the block it is given. The first packet of a superbox becomes a container whose children are the
/// JUMBF boxes found in that packet. Continuation packets are leaves that report the same framing and
/// keep their fragment as <c>&lt;UnparsedLength&gt;</c>, because joining them would mean reading
/// outside this block.
/// </para>
/// </remarks>
internal static class JpegJumbf
{
    /// <summary><c>JP</c>(2) + <c>En</c>(2) + <c>Z</c>(4) precede the repeated box header.</summary>
    private const int BoxOffset = 8;

    /// <summary>A packet shorter than this cannot hold the framing and a box header.</summary>
    private const int MinimumPacketLength = BoxOffset + 8;

    /// <summary>
    /// Dispatch decision for the <c>JP</c> identifier: a first packet with readable
    /// <c>jumb</c> children becomes a container, any other JPEG XT packet stays a leaf, and a payload
    /// that only shares the two letters is not claimed at all.
    /// </summary>
    public static ApplicationMatch ResolvePacket(ParseContext context, SourceRange payload)
    {
        var packet = TryRecognize(context, payload);
        if (packet is null)
        {
            return new ApplicationMatch(ApplicationFormatKind.None, null);
        }

        if (packet.Value.Sequence != 1)
        {
            return new ApplicationMatch(ApplicationFormatKind.Leaf, null);
        }

        var boxRange = SourceRange.FromBounds(packet.Value.BoxStart, payload.End);
        var children = JumbfParser.BuildBoxes(
            context,
            boxRange.Offset,
            boxRange.End,
            JpegParser.IdValue,
            incompleteIsContinuation: true);
        return children.IsEmpty
            ? new ApplicationMatch(ApplicationFormatKind.Leaf, null)
            : new ApplicationMatch(ApplicationFormatKind.Container, new ApplicationBoxStream(boxRange, children));
    }

    /// <summary>
    /// Checks the JPEG XT framing without building anything: a readable <c>jumb</c> box header must
    /// follow <c>JP</c>+<c>En</c>+<c>Z</c>. Used as the dispatch guard for the two-letter identifier.
    /// </summary>
    public static bool IsJpegXtPacket(ParseContext context, SourceRange payload) =>
        TryRecognize(context, payload) is not null;

    /// <summary>
    /// Checks the JPEG XT framing and returns the packet header when the payload is a JUMBF superbox
    /// packet. Returns <c>null</c> for any other payload, including non-JUMBF JPEG XT boxes.
    /// </summary>
    public static JpegXtPacket? TryRecognize(ParseContext context, SourceRange payload)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (payload.Length < MinimumPacketLength)
        {
            return null;
        }

        Span<byte> header = stackalloc byte[BoxOffset];
        if (SourceRead.ReadAtMost(context.Source, payload.Offset, header) < header.Length)
        {
            return null;
        }

        var boxStart = payload.Offset + BoxOffset;
        if (!JumbfParser.TryReadHeader(context.Source, boxStart, payload.End, out var box)
            || !box.IsValidLength
            || box.Type != "jumb")
        {
            return null;
        }

        var instance = BinaryPrimitives.ReadUInt16BigEndian(header[2..4]);
        var sequence = BinaryPrimitives.ReadUInt32BigEndian(header[4..8]);
        return new JpegXtPacket(instance, sequence, boxStart);
    }

    public static void Parse(
        ParseContext context,
        FormatNode node,
        FieldList fields,
        BigEndianReader data,
        SourceRange payload)
    {
        var packet = TryRecognize(context, payload);
        if (packet is null)
        {
            // Registered identifier, but the framing after it does not hold a JUMBF superbox.
            fields.Derived("<UnparsedLength>", data.Remaining, data.CurrentRange);
            data.SkipRemaining();
            return;
        }

        // The identifier starts the payload, so En and Z keep their exact offsets there.
        var frame = packet.Value;
        fields.Raw("En", frame.Instance, new SourceRange(payload.Offset + 2, 2));
        fields.Raw("Z", frame.Sequence, new SourceRange(payload.Offset + 4, 4));

        // The box header was validated by TryRecognize; read it again for the clamped extent so a
        // continuation packet can show how many bytes of the open box this fragment carries.
        _ = JumbfParser.TryReadHeader(context.Source, frame.BoxStart, payload.End, out var box);
        var boxDataLength = Math.Max(0, box.End - box.DataOffset);
        if (frame.Sequence != 1)
        {
            // A continuation packet: the payload is a fragment of the box opened by packet one, so
            // only the repeated framing is new information here.
            fields.Raw("LBox", ReadDeclaredLength(context, box.Offset), new SourceRange(box.Offset, 4));
            fields.Raw("TBox", JumbfFormatting.FormatBoxType(box.Type), new SourceRange(box.Offset + 4, 4));
            fields.Derived("<UnparsedLength>", boxDataLength, new SourceRange(box.DataOffset, boxDataLength));
            data.SkipRemaining();
            return;
        }

        // The tree phase framed the superbox children for the first packet only.
        fields.Derived("<JumbfBoxCount>", node.Children.Length, node.Range);
        fields.Derived("<DescriptionBoxCount>", CountDescriptionBoxes(node.Children), node.Range);
        data.SkipRemaining();
    }

    /// <summary>
    /// Declared box length as it appears in the packet: <c>1</c> when an eight-byte <c>XLBox</c>
    /// follows, which is how a box larger than 4 GiB is framed. The clamped range is not shown here
    /// because the packet only carries a fragment.
    /// </summary>
    private static string ReadDeclaredLength(ParseContext context, long offset)
    {
        Span<byte> prefix = stackalloc byte[16];
        var read = SourceRead.ReadAtMost(context.Source, offset, prefix);
        if (read < 4)
        {
            return "truncated";
        }

        var length = BinaryPrimitives.ReadUInt32BigEndian(prefix);
        if (length != 1)
        {
            return length.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        if (read < 12)
        {
            return "1 (XLBox truncated)";
        }

        var large = BinaryPrimitives.ReadUInt64BigEndian(prefix[8..]);
        return string.Create(
            System.Globalization.CultureInfo.InvariantCulture,
            $"1 (XLBox {large})");
    }

    private static int CountDescriptionBoxes(ImmutableArray<FormatNode> boxes)
    {
        var count = 0;
        foreach (var box in boxes)
        {
            if (box.Name == "jumd")
            {
                count++;
            }

            count += CountDescriptionBoxes(box.Children);
        }

        return count;
    }

    /// <summary>JPEG XT packet framing of one APPn segment.</summary>
    public readonly record struct JpegXtPacket(ushort Instance, uint Sequence, long BoxStart);
}
