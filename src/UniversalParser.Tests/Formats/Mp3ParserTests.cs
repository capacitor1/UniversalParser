using System.Buffers.Binary;
using System.Text;
using UniversalParser.Core.Binary;
using UniversalParser.Core.Formats.Mp3;
using UniversalParser.Core.Model;
using UniversalParser.Core.Parsing;
using UniversalParser.Core.Validation;

namespace UniversalParser.Tests.Formats;

/// <summary>
/// MPEG audio regression coverage: frame-header math for all version/layer combinations, the ID3v2
/// / ID3v1 / APEv2 boundaries, the frame chain, and the VBR header slot.
/// </summary>
public sealed class Mp3ParserTests
{
    [Theory]
    [InlineData(3, 1, 9, 44100, 0, 417)]  // MPEG-1 Layer III, 128 kbit/s, 44.1 kHz
    [InlineData(3, 2, 8, 44100, 0, 417)]  // MPEG-1 Layer II,  128 kbit/s
    [InlineData(3, 3, 8, 44100, 0, 276)]  // MPEG-1 Layer I,   256 kbit/s (12 slots x 23 bytes)
    [InlineData(2, 1, 8, 22050, 0, 208)]  // MPEG-2 Layer III, 64 kbit/s
    [InlineData(0, 1, 8, 11025, 0, 417)]  // MPEG-2.5 Layer III, 64 kbit/s (72 bytes per 576 samples)
    public void FrameLengthFollowsTheSpecification(int version, int layer, int bitrateIndex, int samplingFrequency, int padding, int expected)
    {
        var bitrate = Mp3Constants.GetBitrate(version, layer, bitrateIndex);
        var frameLength = Mp3Constants.GetFrameLength(version, layer, bitrate, samplingFrequency, padding);

        Assert.Equal(expected, frameLength);
    }

    [Fact]
    public void SamplesPerFrameDependsOnVersionAndLayer()
    {
        Assert.Equal(1152, Mp3Constants.GetSamplesPerFrame(3, 1));
        Assert.Equal(576, Mp3Constants.GetSamplesPerFrame(2, 1));
        Assert.Equal(576, Mp3Constants.GetSamplesPerFrame(0, 1));
        Assert.Equal(1152, Mp3Constants.GetSamplesPerFrame(3, 2));
        Assert.Equal(384, Mp3Constants.GetSamplesPerFrame(3, 3));
    }

    [Fact]
    public void BareFrameSequenceDetectsAndWalksEveryFrame()
    {
        var frames = BuildFrames(20, bitrateIndex: 9, samplingIndex: 0);
        using var source = new MemorySource(frames);
        var engine = new ParserEngine(ParserRegistry.CreateDefault());
        var document = engine.Parse(source, "bare.mp3");

        Assert.Equal("mp3", document.Parser.Id);
        Assert.Equal(ProbeConfidence.Strong, document.Probe.Confidence);
        Assert.Empty(NodeTreeValidator.Validate(document.Root, source.Length, requirePayloadCoverage: true));
        Assert.DoesNotContain(document.Root.Children, static child => child.Name.StartsWith("ID3v2", StringComparison.Ordinal));

        var audio = Assert.Single(document.Root.Children, static child => child.Name == "AudioFrames");
        Assert.Equal(20, audio.Children.Length);
        Assert.Equal(new SourceRange(0, frames.Length), audio.Range);

        var fields = engine.ParseNode(source, document, audio.Children[0]).Fields;
        Assert.Contains(fields, static field => field.Key == "Version" && field.Value == "3 (MPEG 1)");
        Assert.Contains(fields, static field => field.Key == "Layer" && field.Value == "1 (Layer III)");
        Assert.Contains(fields, static field => field.Key == "Bitrate" && field.Value == "128 kbit/s");
        Assert.Contains(fields, static field => field.Key == "Sampling frequency" && field.Value == "44100 Hz");
        Assert.Contains(fields, static field => field.Key == "<SamplesPerFrame>" && field.Value == "1152");
        Assert.DoesNotContain(fields, static field => field.Kind == FieldKind.Note);
    }

    [Fact]
    public void Id3v2AndId3v1BoundariesAreExcludedFromTheFrameChain()
    {
        var tag = BuildId3v2Tag();
        var frames = BuildFrames(8, bitrateIndex: 9, samplingIndex: 0);
        var trailer = BuildId3v1("Title", "Artist", "Album", year: "2026", genre: 17);
        using var source = new MemorySource(Concat(tag, frames, trailer));
        var engine = new ParserEngine(ParserRegistry.CreateDefault());
        var document = engine.Parse(source, "tagged.mp3");

        Assert.Empty(NodeTreeValidator.Validate(document.Root, source.Length, requirePayloadCoverage: true));

        var id3v2 = Assert.Single(document.Root.Children, static child => child.Name.StartsWith("ID3v2", StringComparison.Ordinal));
        Assert.Equal(new SourceRange(0, tag.Length), id3v2.Range);
        var tagFields = engine.ParseNode(source, document, id3v2).Fields;
        Assert.Contains(tagFields, static field => field.Key == "tag.file_identifier" && field.Value == "ID3");
        Assert.Contains(tagFields, static field => field.Key == "tag.frame[0].frame_id" && field.Value == "TIT2");

        var audio = Assert.Single(document.Root.Children, static child => child.Name == "AudioFrames");
        Assert.Equal(tag.Length, audio.Range.Offset);
        Assert.Equal(8, audio.Children.Length);

        var id3v1 = Assert.Single(document.Root.Children, static child => child.Name == "ID3v1");
        Assert.Equal(new SourceRange(tag.Length + frames.Length, 128), id3v1.Range);
        var v1Fields = engine.ParseNode(source, document, id3v1).Fields;
        Assert.Contains(v1Fields, static field => field.Key == "Title" && field.Value == "Title");
        Assert.Contains(v1Fields, static field => field.Key == "Artist" && field.Value == "Artist");
        Assert.Contains(v1Fields, static field => field.Key == "Genre" && field.Value == "17 (Rock)");
    }

    [Fact]
    public void VbrHeaderFrameIsNamedAndItsTotalsAreRead()
    {
        var frames = BuildFrames(6, bitrateIndex: 11, samplingIndex: 1, sideInformation: 32);
        var xing = BuildXingHeader(frames, frameStart: 0, offset: 4 + 32, frames1: 5);
        using var source = new MemorySource(frames);
        var engine = new ParserEngine(ParserRegistry.CreateDefault());
        var document = engine.Parse(source, "vbr.mp3");

        var audio = Assert.Single(document.Root.Children, static child => child.Name == "AudioFrames");
        Assert.StartsWith("VbrHeader", audio.Children[0].Name, StringComparison.Ordinal);

        var fields = engine.ParseNode(source, document, audio.Children[0]).Fields;
        Assert.Contains(fields, static field => field.Key == "Marker" && field.Value == "Xing");
        Assert.Contains(fields, static field => field.Key == "Frames" && field.Value == "5");
        Assert.Contains(fields, static field => field.Key == "<TableOfContentsLength>" && field.Value == "100");
        _ = xing;
    }

    [Fact]
    public void GarbageBetweenFramesStaysVisibleAndTheChainResumes()
    {
        var first = BuildFrames(3, bitrateIndex: 9, samplingIndex: 0);
        var junk = new byte[64];
        junk.AsSpan().Fill(0x11);
        var last = BuildFrames(3, bitrateIndex: 9, samplingIndex: 0);
        using var source = new MemorySource(Concat(first, junk, last));
        var engine = new ParserEngine(ParserRegistry.CreateDefault());
        var document = engine.Parse(source, "damaged.mp3");

        Assert.Empty(NodeTreeValidator.Validate(document.Root, source.Length, requirePayloadCoverage: true));
        var audio = Assert.Single(document.Root.Children, static child => child.Name == "AudioFrames");
        var unparsed = Assert.Single(audio.Children, static child => child.Name == "<unparsed data>");
        Assert.Equal(new SourceRange(first.Length, junk.Length), unparsed.Range);
        Assert.Contains(document.Diagnostics, static diagnostic => diagnostic.Code == DiagnosticCodes.InvalidSignature);
    }

    [Fact]
    public void TruncatedFinalFrameIsReportedInsteadOfInvented()
    {
        var frames = BuildFrames(2, bitrateIndex: 9, samplingIndex: 0);
        var truncated = frames[..(frames.Length - 10)];
        using var source = new MemorySource(truncated);
        var engine = new ParserEngine(ParserRegistry.CreateDefault());
        var document = engine.Parse(source, "truncated.mp3");

        Assert.Empty(NodeTreeValidator.Validate(document.Root, source.Length, requirePayloadCoverage: true));
        Assert.Contains(document.Diagnostics, static diagnostic => diagnostic.Code == DiagnosticCodes.TruncatedPayload);
    }

    [Fact]
    public void ApeTrailerIsRecognisedAfterTheAudio()
    {
        var frames = BuildFrames(4, bitrateIndex: 9, samplingIndex: 0);
        var ape = BuildApeTag();
        using var source = new MemorySource(Concat(frames, ape));
        var engine = new ParserEngine(ParserRegistry.CreateDefault());
        var document = engine.Parse(source, "ape.mp3");

        Assert.Empty(NodeTreeValidator.Validate(document.Root, source.Length, requirePayloadCoverage: true));
        var audio = Assert.Single(document.Root.Children, static child => child.Name == "AudioFrames");
        Assert.Equal(frames.Length, audio.Range.End);
        var trailer = Assert.Single(document.Root.Children, static child => child.Name == "APEv2"); var fields = engine.ParseNode(source, document, trailer).Fields;
        Assert.Contains(fields, static field => field.Key == "Preamble" && field.Value == "APETAGEX");
        Assert.Contains(fields, static field => field.Key == "ItemCount" && field.Value == "1");
    }

    [Fact]
    public void NonAudioDataFallsBackToRaw()
    {
        var bytes = new byte[512];
        bytes.AsSpan().Fill(0x42);
        using var source = new MemorySource(bytes);
        var engine = new ParserEngine(ParserRegistry.CreateDefault());
        var document = engine.Parse(source, "notaudio.bin");

        Assert.Equal("raw", document.Parser.Id);
    }

    // ---- sample builders -------------------------------------------------------------------

    /// <summary>Builds repeated MPEG-1 Layer III frames with a valid 4-byte header each.</summary>
    private static byte[] BuildFrames(
        int count,
        int bitrateIndex,
        int samplingIndex,
        int sideInformation = 32,
        int version = 3,
        int layer = 1,
        int channelMode = 0)
    {
        var header = BuildHeader(version, layer, bitrateIndex, samplingIndex, padding: 0, channelMode);
        var bitrate = Mp3Constants.GetBitrate(version, layer, bitrateIndex);
        var sampling = Mp3Constants.GetSamplingFrequency(version, samplingIndex);
        var length = Mp3Constants.GetFrameLength(version, layer, bitrate, sampling, 0);
        var result = new byte[length * count];
        for (var index = 0; index < count; index++)
        {
            header.CopyTo(result, index * length);
            // A non-zero side-information slot keeps the frame from looking like an empty VBR header.
            result[index * length + 4] = (byte)(sideInformation & 0xFF);
        }

        return result;
    }

    private static byte[] BuildHeader(
        int version,
        int layer,
        int bitrateIndex,
        int samplingIndex,
        int padding,
        int channelMode)
    {
        var bits = 0x7FFu << 21;
        bits |= (uint)version << 19;
        bits |= (uint)layer << 17;
        bits |= 1u << 16;                  // protection bit 1 = no CRC
        bits |= (uint)bitrateIndex << 12;
        bits |= (uint)samplingIndex << 10;
        bits |= (uint)padding << 9;
        bits |= (uint)channelMode << 6;
        var header = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(header, bits);
        return header;
    }

    /// <summary>Writes a Xing header into the first frame's side-information slot.</summary>
    private static byte[] BuildXingHeader(byte[] frames, int frameStart, int offset, uint frames1)
    {
        var position = frameStart + offset;
        Encoding.ASCII.GetBytes("Xing").CopyTo(frames, position);
        BinaryPrimitives.WriteUInt32BigEndian(frames.AsSpan(position + 4), 0x000F);
        BinaryPrimitives.WriteUInt32BigEndian(frames.AsSpan(position + 8), frames1);
        BinaryPrimitives.WriteUInt32BigEndian(frames.AsSpan(position + 12), (uint)frames.Length);
        // The 100-byte TOC and the 4-byte quality field stay zero, which is a valid TOC.
        return frames;
    }

    private static byte[] BuildId3v2Tag()
    {
        // One TIT2 frame with a Latin-1 "Tone" text payload plus 32 bytes of padding.
        var text = Encoding.Latin1.GetBytes("Tone");
        var frame = new byte[10 + 1 + text.Length];
        Encoding.ASCII.GetBytes("TIT2").CopyTo(frame, 0);
        BinaryPrimitives.WriteUInt32BigEndian(frame.AsSpan(4), (uint)(1 + text.Length));
        frame[10] = 0;
        text.CopyTo(frame, 11);

        var padding = new byte[32];
        var body = Concat(frame, padding);
        var tag = new byte[10 + body.Length];
        Encoding.ASCII.GetBytes("ID3").CopyTo(tag, 0);
        tag[3] = 3;                          // ID3v2.3
        tag[4] = 0;
        tag[5] = 0;
        WriteSyncSafe(tag.AsSpan(6, 4), body.Length);
        body.CopyTo(tag, 10);
        return tag;
    }

    private static byte[] BuildId3v1(string title, string artist, string album, string year, byte genre)
    {
        var tag = new byte[128];
        Encoding.ASCII.GetBytes("TAG").CopyTo(tag, 0);
        WriteFixedAscii(tag.AsSpan(3, 30), title);
        WriteFixedAscii(tag.AsSpan(33, 30), artist);
        WriteFixedAscii(tag.AsSpan(63, 30), album);
        WriteFixedAscii(tag.AsSpan(93, 4), year);
        tag[127] = genre;
        return tag;
    }

    private static byte[] BuildApeTag()
    {
        // One item ("Artist" = "Tone"), then the 32-byte APEv2 footer.
        var keyValue = Encoding.ASCII.GetBytes("Artist\0Tone");
        var item = new byte[8 + keyValue.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(item, (uint)keyValue.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(item.AsSpan(4), 0);
        keyValue.CopyTo(item, 8);

        var footer = new byte[32];
        Encoding.ASCII.GetBytes("APETAGEX").CopyTo(footer, 0);
        BinaryPrimitives.WriteUInt32LittleEndian(footer.AsSpan(8), 2000);
        BinaryPrimitives.WriteUInt32LittleEndian(footer.AsSpan(12), (uint)(item.Length + 32));
        BinaryPrimitives.WriteUInt32LittleEndian(footer.AsSpan(16), 1);
        return Concat(item, footer);
    }

    private static void WriteSyncSafe(Span<byte> destination, int value)
    {
        for (var index = 3; index >= 0; index--)
        {
            destination[index] = (byte)(value & 0x7F);
            value >>= 7;
        }
    }

    private static void WriteFixedAscii(Span<byte> destination, string value)
    {
        var bytes = Encoding.ASCII.GetBytes(value);
        bytes.AsSpan(0, Math.Min(bytes.Length, destination.Length)).CopyTo(destination);
    }

    private static byte[] Concat(params byte[][] parts)
    {
        var total = parts.Sum(static part => part.Length);
        var result = new byte[total];
        var offset = 0;
        foreach (var part in parts)
        {
            part.CopyTo(result, offset);
            offset += part.Length;
        }

        return result;
    }
}
