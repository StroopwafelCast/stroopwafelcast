using System.Text;

namespace StroopwafelCast.Core.LiveTv.Tuners.Si;

/// <summary>
/// DVB strings (EN 300 468 Annex A): the first byte picks the character table. Without one it's the default table
/// (ISO/IEC 6937, with non-spacing accents before the letter); 0x01–0x0B are ISO 8859-5…15, 0x10 + two bytes any ISO
/// 8859 part, 0x11 UCS-2, 0x15 UTF-8. Control codes: 0x86/0x87 (emphasis) are dropped, 0x8A is a line break.
/// </summary>
public static class DvbText
{
    static DvbText() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    public static string Decode(ReadOnlySpan<byte> bytes)
    {
        if (bytes.IsEmpty) return "";
        var first = bytes[0];
        string text;
        if (first >= 0x20)
        {
            text = Iso6937(bytes);
        }
        else if (first is >= 0x01 and <= 0x0B)
        {
            text = Part(first + 4).GetString(Clean8(bytes[1..]));
        }
        else if (first == 0x10 && bytes.Length >= 3)
        {
            text = Part(bytes[2]).GetString(Clean8(bytes[3..]));
        }
        else if (first == 0x11)
        {
            text = Clean16(Encoding.BigEndianUnicode.GetString(bytes[1..]));
        }
        else if (first == 0x15)
        {
            text = Clean16(Encoding.UTF8.GetString(bytes[1..]));
        }
        else if (first == 0x1F && bytes.Length >= 2)
        {
            text = Iso6937(bytes[2..]); // encoding_type_id (compression) isn't supported: best effort
        }
        else
        {
            text = Iso6937(bytes[1..]);
        }
        return text.Replace("\0", "").Trim();
    }

    /// <summary>ISO 8859 part n, Latin-1 when this runtime doesn't have it.</summary>
    private static Encoding Part(int n)
    {
        try
        {
            return n is >= 1 and <= 16 ? Encoding.GetEncoding($"iso-8859-{n}") : Encoding.Latin1;
        }
        catch (ArgumentException)
        {
            return Encoding.Latin1;
        }
    }

    /// <summary>Single-byte text without the DVB control codes (0x80–0x9F); 0x8A becomes a line break.</summary>
    private static byte[] Clean8(ReadOnlySpan<byte> bytes)
    {
        var result = new List<byte>(bytes.Length);
        foreach (var b in bytes)
        {
            if (b == 0x8A) result.Add((byte)'\n');
            else if (b is < 0x80 or > 0x9F) result.Add(b);
        }
        return [.. result];
    }

    /// <summary>In two-byte tables the control codes are U+E080–U+E09F.</summary>
    private static string Clean16(string text)
    {
        var sb = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            if (c == '') sb.Append('\n');
            else if (c is < '' or > '') sb.Append(c);
        }
        return sb.ToString();
    }

    // ISO/IEC 6937: 0xC1–0xCF are accents applied to the next letter; the rest of 0xA0–0xFF are single characters.
    private static readonly char[] Combining =
    [
        '\0', '̀', '́', '̂', '̃', '̄', '̆', '̇',
        '̈', '\0', '̊', '̧', '\0', '̋', '̨', '̌',
    ];

    private static readonly string Upper =
        " ¡¢£$¥#§¤‘“«←↑→↓" +
        "°±²³×µ¶·÷’”»¼½¾¿" +
        "\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0" +
        "―¹®©™♪¬¦\0\0\0\0⅛⅜⅝⅞" +
        "ΩÆĐªĦ\0ĲĿŁØŒºÞŦŊŉ" +
        "ĸæđðħıĳŀłøœßþŧŋ­";

    private static string Iso6937(ReadOnlySpan<byte> bytes)
    {
        var sb = new StringBuilder(bytes.Length);
        char pending = '\0';
        foreach (var b in bytes)
        {
            if (b is >= 0xC1 and <= 0xCF)
            {
                pending = Combining[b - 0xC0];
                continue;
            }
            char c;
            if (b == 0x8A) c = '\n';
            else if (b < 0x20 || b is >= 0x7F and <= 0x9F) continue; // control codes, emphasis
            else if (b < 0x7F) c = (char)b;
            else c = Upper[b - 0xA0];
            if (c == '\0') continue;
            sb.Append(c);
            if (pending != '\0')
            {
                sb.Append(pending);
                pending = '\0';
            }
        }
        return sb.ToString().Normalize(NormalizationForm.FormC);
    }
}
