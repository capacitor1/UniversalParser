using UniversalParser.Core.Binary;
using UniversalParser.Core.Parsing;

namespace UniversalParser.Core.Formats.BluRay;

/// <summary>
/// Shared probe for the two BDMV navigation files. Recognition needs the four ASCII letters plus four
/// ASCII version digits, so a payload that merely starts with the tag does not claim the format.
/// </summary>
internal static class BluRayProbe
{
    public static ProbeResult Check(
        IRandomAccessSource source,
        ReadOnlySpan<byte> tag,
        string label,
        string partialReason)
    {
        if (source.Length == 0)
        {
            return ProbeResult.NoMatch;
        }

        Span<byte> raw = stackalloc byte[8];
        var count = (int)Math.Min(source.Length, 8);
        var read = SourceRead.ReadAtMost(source, 0, raw[..count]);
        if (read == 0)
        {
            return ProbeResult.NoMatch;
        }

        if (read < 4)
        {
            // A prefix of the four-letter tag is all we can judge; report it as a weak candidate.
            var prefix = read;
            return raw[..prefix].SequenceEqual(tag[..prefix])
                ? ProbeResult.Weak(partialReason)
                : ProbeResult.NoMatch;
        }

        if (!raw[..4].SequenceEqual(tag))
        {
            return ProbeResult.NoMatch;
        }

        if (read < 8)
        {
            return ProbeResult.Weak(partialReason);
        }

        for (var index = 4; index < 8; index++)
        {
            if (raw[index] is < (byte)'0' or > (byte)'9')
            {
                return ProbeResult.NoMatch;
            }
        }

        return ProbeResult.Strong($"{label} type indicator with a four-digit version.");
    }
}
