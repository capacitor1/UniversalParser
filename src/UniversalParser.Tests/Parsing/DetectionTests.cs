using System.Buffers.Binary;
using UniversalParser.Core.Binary;
using UniversalParser.Core.Model;
using UniversalParser.Core.Parsing;
using UniversalParser.Core.Validation;

namespace UniversalParser.Tests.Parsing;

/// <summary>
/// Detection-order coverage: the probe priority ladder, the widened ISO BMFF leading-box acceptance,
/// and the MPEG audio false-sync guard. Samples are built in memory so no fixture is required.
/// </summary>
public sealed class DetectionTests
{
    private static readonly ParserRegistry Registry = ParserRegistry.CreateDefault();

    [Fact]
    public void ProbeOrderIsSignatureFirst()
    {
        var order = Registry.ProbeOrder;

        // Descending priority is the only ordering rule.
        for (var index = 1; index < order.Length; index++)
        {
            Assert.True(
                order[index - 1].ProbePriority >= order[index].ProbePriority,
                $"{order[index - 1].Id} must not be probed after {order[index].Id}.");
        }

        // The fallback is never probed.
        Assert.DoesNotContain(order, static parser => parser.IsFallback);

        // The full-width GUID signature is the strongest evidence available, so it runs first.
        Assert.Equal("asf", order[0].Id);

        // Every plain signature probe runs before every structural scanner.
        var signatureFormats = new[] { "asf", "fbx", "blend", "png", "gif", "ivf", "mdmp", "fsb5", "clip", "mpls", "clpi", "pck", "bnk", "gguf", "ebml", "riff" };
        var structuralFormats = new[] { "isobmff", "mp3", "markup", "nbt", "protobuf" };
        var lastSignature = signatureFormats.Max(id => IndexOf(order, id));
        var firstStructural = structuralFormats.Min(id => IndexOf(order, id));
        Assert.True(
            lastSignature < firstStructural,
            "A structural probe must not run before a plain signature probe.");
    }

    [Fact]
    public void IsoBmffMediaDataFirstFileIsDetected()
    {
        // 'mdat' before any 'ftyp' is what streamed cinema files and some muxers write. It used to
        // fall through to Raw because only ftyp/styp/moov/moof were accepted.
        var detection = Detect(Box("mdat", new byte[16]));
        Assert.Equal("isobmff", detection.Parser.Id);
        Assert.Equal(ProbeConfidence.Strong, detection.Probe.Confidence);
    }

    [Fact]
    public void IsoBmffSegmentIndexFirstFileIsDetected()
    {
        var detection = Detect(Box("sidx", new byte[24]));
        Assert.Equal("isobmff", detection.Parser.Id);
    }

    [Fact]
    public void IsoBmffMetadataFirstFileIsDetected()
    {
        // HEIF/AVIF may open with 'meta' before 'ftyp'.
        var detection = Detect(Box("meta", new byte[16]));
        Assert.Equal("isobmff", detection.Parser.Id);
    }

    [Fact]
    public void IsoBmffFtypFileIsDetected()
    {
        var detection = Detect(Box("ftyp", Payload("isom")));
        Assert.Equal("isobmff", detection.Parser.Id);
        Assert.Equal(ProbeConfidence.Strong, detection.Probe.Confidence);
    }

    [Fact]
    public void Mp3ProbeAcceptsAChainOfLayer3Frames()
    {
        var file = BuildMp3Frames(frames: 4, header: [0xFF, 0xFB, 0x90, 0x00], frameLength: 417);
        var detection = Detect(file);
        Assert.Equal("mp3", detection.Parser.Id);
        Assert.Equal(ProbeConfidence.Strong, detection.Probe.Confidence);
    }

    [Fact]
    public void Mp3ProbeRejectsIncoherentFrameChain()
    {
        // Headers agree on version and layer but not on sampling frequency, so they cannot belong to
        // one stream. This is the shape a FLAC frame sync followed by unrelated data produces.
        var first = new byte[] { 0xFF, 0xFB, 0x90, 0x00 }; // MPEG-1 Layer III, 44.1 kHz
        var second = new byte[] { 0xFF, 0xFB, 0x94, 0x00 }; // MPEG-1 Layer III, 32 kHz
        var file = new byte[417 * 4];
        for (var index = 0; index < 4; index++)
        {
            (index % 2 == 0 ? first : second).CopyTo(file, index * 417);
        }

        var detection = Detect(file);
        Assert.NotEqual("mp3", detection.Parser.Id);
    }

    [Fact]
    public void Mp3ProbeRejectsSingleFrameFollowedBySilence()
    {
        var file = new byte[417 * 4];
        new byte[] { 0xFF, 0xFB, 0x90, 0x00 }.CopyTo(file, 0);
        var detection = Detect(file);
        Assert.NotEqual("mp3", detection.Parser.Id);
    }

    [Fact]
    public void Id3TagWithoutAudioFramesIsNotAStrongMp3Match()
    {
        // A lone ID3v2 header with no frame chain: the tag only proves "ID3 metadata", not a codec.
        var file = new byte[64];
        "ID3"u8.CopyTo(file);
        file[3] = 4;
        var detection = Detect(file);
        Assert.NotEqual(ProbeConfidence.Strong, detection.Probe.Confidence);
    }

    [Fact]
    public void DetectionCarriesProbeEvidence()
    {
        var detection = Detect(Box("ftyp", Payload("isom")));
        Assert.False(string.IsNullOrWhiteSpace(detection.Probe.Reason));
    }

    [Fact]
    public void Id3DumpParsesAsTagAndTrailerOnly()
    {
        // A tag-only "ID3 dump" must not fall back to Raw: the tag is the whole file, so the tree is
        // exactly one selectable tag node and nothing else.
        var detection = Detect(Id3TagOnly());
        Assert.Equal("mp3", detection.Parser.Id);
        Assert.Equal(ProbeConfidence.Weak, detection.Probe.Confidence);

        var document = ParseDocument(Id3TagOnly());
        Assert.Equal("mp3", document.Parser.Id);
        var child = Assert.Single(document.Root.Children);
        Assert.Equal("ID3v2", child.Name);
        Assert.Empty(document.Diagnostics);
    }

    [Fact]
    public void Id3FollowedByUnknownDataKeepsTagAndTrailingData()
    {
        // Tag + bytes that are not MPEG audio: exactly two nodes, so the tag stays selectable and the
        // unexplained range is still visible instead of disappearing.
        var file = Id3TagOnly().Concat(new byte[512]).ToArray();
        var detection = Detect(file);
        Assert.Equal("mp3", detection.Parser.Id);
        Assert.Equal(ProbeConfidence.Weak, detection.Probe.Confidence);

        var document = ParseDocument(file);
        Assert.Equal(
            ["ID3v2", "<trailing data>"],
            document.Root.Children.Select(static node => node.Name));
        Assert.Equal(
            document.Root.Range.Length,
            document.Root.Children.Sum(static node => node.Range.Length));
    }

    [Fact]
    public void Id3DumpKeepsTrailerTagWhenPresent()
    {
        // A tag plus a trailing ID3v1 block is a legitimate tag dump: tag and trailer, no junk node.
        var file = Id3TagOnly().Concat(Id3v1()).ToArray();
        var document = ParseDocument(file);
        Assert.Equal(
            ["ID3v2", "ID3v1"],
            document.Root.Children.Select(static node => node.Name));
    }

    [Fact]
    public void Id3JunkAndTrailerStayOrderedAndCoverTheFile()
    {
        // Tag, unreadable bytes, then a trailer tag: the nodes must be sorted by offset and together
        // account for every byte, so the root hides nothing.
        var junk = new byte[300];
        for (var index = 0; index < junk.Length; index++)
        {
            junk[index] = (byte)((index * 37) + 11);
        }

        var file = Id3TagOnly().Concat(junk).Concat(Id3v1()).ToArray();
        var document = ParseDocument(file);

        Assert.Equal(
            ["ID3v2", "<trailing data>", "ID3v1"],
            document.Root.Children.Select(static node => node.Name));
        Assert.Empty(NodeTreeValidator.Validate(document.Root, file.Length, requirePayloadCoverage: true));
    }

    [Fact]
    public void MalformedId3StillFallsBackToRaw()
    {
        // "ID3" with an implausible version byte is not a tag, so nothing may claim it.
        var file = new byte[64];
        "ID3"u8.CopyTo(file);
        file[3] = 0xFF;
        Assert.Equal("raw", Detect(file).Parser.Id);
    }

    private static ParseDocument ParseDocument(byte[] file)
    {
        using var source = new MemorySource(file);
        return new ParserEngine(Registry).Parse(source, "sample.bin");
    }

    /// <summary>A well-formed ID3v2.4 tag header with an empty payload.</summary>
    private static byte[] Id3TagOnly()
    {
        var file = new byte[10];
        "ID3"u8.CopyTo(file);
        file[3] = 4;
        return file;
    }

    private static byte[] Id3v1()
    {
        var tag = new byte[128];
        "TAG"u8.CopyTo(tag);
        return tag;
    }

    private static DetectionResult Detect(byte[] file)
    {
        using var source = new MemorySource(file);
        return Registry.Detect(source, ParseLimits.Default);
    }

    private static int IndexOf(IReadOnlyList<IFormatParser> order, string id)
    {
        for (var index = 0; index < order.Count; index++)
        {
            if (string.Equals(order[index].Id, id, StringComparison.Ordinal))
            {
                return index;
            }
        }

        throw new InvalidOperationException($"Parser '{id}' is not registered.");
    }

    private static byte[] Box(string type, byte[] payload)
    {
        var size = 8 + payload.Length;
        var file = new byte[size];
        BinaryPrimitives.WriteUInt32BigEndian(file, (uint)size);
        System.Text.Encoding.ASCII.GetBytes(type).CopyTo(file, 4);
        payload.CopyTo(file, 8);
        return file;
    }

    private static byte[] Payload(string value)
    {
        var payload = new byte[16];
        System.Text.Encoding.ASCII.GetBytes(value).CopyTo(payload, 0);
        return payload;
    }

    private static byte[] BuildMp3Frames(int frames, byte[] header, int frameLength)
    {
        var file = new byte[frames * frameLength];
        for (var index = 0; index < frames; index++)
        {
            header.CopyTo(file, index * frameLength);
        }

        return file;
    }
}
