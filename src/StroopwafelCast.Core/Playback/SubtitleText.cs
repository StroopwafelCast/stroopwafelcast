using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace StroopwafelCast.Core.Playback;

/// <summary>Decodes sidecar subtitle files and turns SubRip into the WebVTT the player reads.</summary>
public static partial class SubtitleText
{
    static SubtitleText() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>
    /// Text of a subtitle file: a BOM wins (UTF-8, UTF-16), then UTF-8 if the bytes are valid UTF-8, else the 8-bit code
    /// page that goes with the file's language (old Russian, Greek, Arabic, Czech… subtitles), else Windows-1252.
    /// </summary>
    public static string Decode(byte[] bytes, string? languageCode)
    {
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF) return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE) return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF) return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);
        try
        {
            return StrictUtf8.GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            return Encoding.GetEncoding(CodePageFor(languageCode)).GetString(bytes);
        }
    }

    /// <summary>The legacy Windows code page for an ISO 639-2/T language.</summary>
    public static int CodePageFor(string? languageCode) => languageCode switch
    {
        "ara" or "fas" or "urd" => 1256,
        "bul" or "rus" or "ukr" or "srp" or "mkd" or "bel" => 1251,
        "ces" or "pol" or "hun" or "slk" or "slv" or "hrv" or "ron" or "bos" or "sqi" => 1250,
        "ell" => 1253,
        "tur" or "aze" => 1254,
        "heb" or "yid" => 1255,
        "est" or "lav" or "lit" => 1257,
        "vie" => 1258,
        "tha" => 874,
        "zho" => 936,
        "kor" => 949,
        "jpn" => 932,
        _ => 1252,
    };

    /// <summary>
    /// SubRip to WebVTT. Tolerates missing cue numbers, "," or "." before milliseconds, extra blank lines and CRLF; keeps
    /// &lt;i&gt;, &lt;b&gt;, &lt;u&gt; and drops other tags (&lt;font&gt;, ASS overrides like {\an8}).
    /// </summary>
    public static string SrtToVtt(string srt)
    {
        var sb = new StringBuilder("WEBVTT\n\n");
        var lines = srt.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n');
        var i = 0;
        while (i < lines.Length)
        {
            var match = TimingRegex().Match(lines[i]);
            if (!match.Success)
            {
                i++;
                continue;
            }
            var start = Time(match.Groups["start"].Value);
            var end = Time(match.Groups["end"].Value);
            i++;
            var text = new List<string>();
            while (i < lines.Length && lines[i].Trim().Length > 0 && !TimingRegex().IsMatch(lines[i]))
            {
                text.Add(CleanLine(lines[i]));
                i++;
            }
            // A cue number on the last text line belongs to the next cue (files without blank lines between cues).
            if (text.Count > 1 && i < lines.Length && TimingRegex().IsMatch(lines[i]) && CueNumberRegex().IsMatch(text[^1]))
                text.RemoveAt(text.Count - 1);
            var body = string.Join('\n', text.Where(t => t.Length > 0));
            if (body.Length == 0 || end <= start) continue;
            sb.Append(Format(start)).Append(" --> ").Append(Format(end)).Append('\n').Append(body).Append("\n\n");
        }
        return sb.ToString();
    }

    private static string CleanLine(string line)
    {
        var s = AssOverrideRegex().Replace(line.Trim(), "");
        s = OtherTagRegex().Replace(s, "");
        // Escape what WebVTT treats as markup, keeping the allowed tags.
        s = s.Replace("&", "&amp;", StringComparison.Ordinal);
        s = LessThanRegex().Replace(s, "&lt;");
        return s;
    }

    private static TimeSpan Time(string value)
    {
        var parts = value.Replace(',', '.').Split(':');
        var seconds = double.Parse(parts[^1], CultureInfo.InvariantCulture);
        var minutes = int.Parse(parts[^2], CultureInfo.InvariantCulture);
        var hours = parts.Length > 2 ? int.Parse(parts[^3], CultureInfo.InvariantCulture) : 0;
        return TimeSpan.FromHours(hours) + TimeSpan.FromMinutes(minutes) + TimeSpan.FromSeconds(seconds);
    }

    private static string Format(TimeSpan t) =>
        string.Create(CultureInfo.InvariantCulture, $"{(int)t.TotalHours:00}:{t.Minutes:00}:{t.Seconds:00}.{t.Milliseconds:000}");

    [GeneratedRegex(@"^\s*(?<start>(?:\d+:)?\d{1,2}:\d{1,2}[,.]\d{1,3})\s*-->\s*(?<end>(?:\d+:)?\d{1,2}:\d{1,2}[,.]\d{1,3})")]
    private static partial Regex TimingRegex();

    [GeneratedRegex(@"^\d+$")]
    private static partial Regex CueNumberRegex();

    [GeneratedRegex(@"\{\\[^}]*\}")]
    private static partial Regex AssOverrideRegex();

    [GeneratedRegex(@"</?(?!(?:i|b|u)>)[a-zA-Z][^>]*>")]
    private static partial Regex OtherTagRegex();

    [GeneratedRegex(@"<(?!/?(?:i|b|u)>)")]
    private static partial Regex LessThanRegex();
}
