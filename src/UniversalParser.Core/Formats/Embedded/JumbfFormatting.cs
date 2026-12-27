using System.Globalization;
using System.Text;
using UniversalParser.Core.Model;

namespace UniversalParser.Core.Formats.Embedded;

/// <summary>
/// Display helpers for JUMBF (ISO/IEC 19566-5) box names, description-box toggles and embedded-file
/// control bytes. They are shared by every carrier that embeds a JUMBF box stream, so PNG
/// <c>caBX</c> and an identifier-dispatched JPEG APPn format the same fields identically.
/// </summary>
internal static class JumbfFormatting
{
    /// <summary>Four-character box type decoded as Latin-1; the caller validates the byte count.</summary>
    public static string DecodeBoxType(ReadOnlySpan<byte> bytes) => Encoding.Latin1.GetString(bytes);

    /// <summary>Printable box type or <c>\xNN</c> escapes; never changes case or trims.</summary>
    public static string FormatBoxType(string type) => RawIdentifier.FormatText(type);

    /// <summary>
    /// Formats a JUMBF type UUID as <c>xxxxxxxx-xxxx-xxxx-xxxx-xxxxxxxxxxxx</c>. The box stores the
    /// 16 bytes in big-endian order, which is also the canonical textual order.
    /// </summary>
    public static string FormatTypeUuid(ReadOnlySpan<byte> uuid) =>
        string.Create(36, uuid.ToArray(), static (destination, source) =>
        {
            var written = 0;
            for (var index = 0; index < source.Length; index++)
            {
                if (index is 4 or 6 or 8 or 10)
                {
                    destination[written++] = '-';
                }

                source[index].TryFormat(destination[written..], out _, "x2", CultureInfo.InvariantCulture);
                written += 2;
            }
        });

    /// <summary>
    /// Maps the four-character ASCII prefix of a JUMBF type UUID to its name. C2PA and JUMBF types
    /// share the suffix <c>0011-0010-8000-00AA00389B71</c>, so the prefix is the identity.
    /// </summary>
    public static string DescribeTypeUuid(ReadOnlySpan<byte> uuid)
    {
        if (uuid.Length != 16)
        {
            return "invalid UUID length";
        }

        var prefix = Encoding.Latin1.GetString(uuid[..4]);
        var known = prefix switch
        {
            "c2pa" => "C2PA Manifest Store",
            "c2ma" => "C2PA Manifest",
            "c2cm" => "C2PA Manifest (component)",
            "c2um" => "C2PA Manifest (update)",
            "c2as" => "C2PA Assertion Store",
            "c2cl" => "C2PA Claim",
            "c2cs" => "C2PA Claim Signature",
            "c2db" => "C2PA Data Box Store",
            "cbor" => "CBOR Content",
            "json" => "JSON Content",
            "c2sh" => "C2PA Salt",
            _ => null,
        };

        return known ?? $"{RawIdentifier.FormatBytes(uuid[..4])} (private type)";
    }

    /// <summary>
    /// JUMBF description-box toggle mask, ISO/IEC 19566-5 A.3. Bits are listed low to high because
    /// the specification documents them as <c>xxxxxx11</c> (requestable + label).
    /// </summary>
    public static string FormatToggles(byte toggles)
    {
        var builder = new StringBuilder(48);
        builder.Append(toggles.ToString(CultureInfo.InvariantCulture));
        var names = new List<string>(5);
        if ((toggles & 0x01) != 0)
        {
            names.Add("Requestable");
        }

        if ((toggles & 0x02) != 0)
        {
            names.Add("Label");
        }

        if ((toggles & 0x04) != 0)
        {
            names.Add("ID");
        }

        if ((toggles & 0x08) != 0)
        {
            names.Add("Signature");
        }

        if ((toggles & 0x10) != 0)
        {
            names.Add("Private field");
        }

        if (names.Count > 0)
        {
            builder.Append(" (").Append(string.Join(" | ", names)).Append(')');
        }

        return builder.ToString();
    }

    /// <summary>Control byte of the JUMBF embedded-file description box (ISO/IEC 19566-5 B.4).</summary>
    public static string FormatEmbeddedFileControl(byte flags)
    {
        var builder = new StringBuilder(40);
        builder.Append(flags.ToString(CultureInfo.InvariantCulture));
        var names = new List<string>(2);
        if ((flags & 0x01) != 0)
        {
            names.Add("file name present");
        }

        if ((flags & 0x02) != 0)
        {
            names.Add("external reference");
        }

        if (names.Count > 0)
        {
            builder.Append(" (").Append(string.Join(" | ", names)).Append(')');
        }

        return builder.ToString();
    }
}
