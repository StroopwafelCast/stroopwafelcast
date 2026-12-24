using System.Text;

namespace StroopwafelCast.Core.Radio.Dab;

/// <summary>Labels and texts, in one of DAB's character sets (ETSI TS 101 756, clause 5.2 and annex C).</summary>
public static class DabText
{
    // The complete EBU Latin set. \0 where it has none; \u0082 is its "end of a word that may be broken here".
    private const string EbuLatin =
        "\0ĘĮŲĂĖĎȘȚĊ\n\u000BĠĹŻŃąęįųăėďșțċŇĚġĺż\u0082" +
        " !\"#ł%&'()*+,-./0123456789:;<=>?" +
        "@ABCDEFGHIJKLMNOPQRSTUVWXYZ[Ů]Ł_" +
        "Ąabcdefghijklmnopqrstuvwxyz«ů»ĽĦ" +
        "áàéèíìóòúùÑÇŞß¡Ÿâäêëîïôöûüñçşğıÿ" +
        "ĶŅ©ĢĞěňőŐ€£$ĀĒĪŪķņĻģļİńűŰ¿ľ°āēīū" +
        "ÁÀÉÈÍÌÓÒÚÙŘČŠŽÐĿÂÄÊËÎÏÔÖÛÜřčšžđŀ" +
        "ÃÅÆŒŷÝÕØÞŊŔĆŚŹŤðãåæœŵýõøþŋŕćśźťħ";

    /// <param name="charset">0: EBU Latin, 6: UCS-2 (big endian), 15: UTF-8.</param>
    public static string Decode(ReadOnlySpan<byte> bytes, int charset)
    {
        var text = charset switch
        {
            6 => Encoding.BigEndianUnicode.GetString(bytes[..(bytes.Length & ~1)]),
            15 => Encoding.UTF8.GetString(bytes),
            _ => Latin(bytes),
        };
        var clean = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            if (c == '\n') clean.Append(' ');
            else if (!char.IsControl(c)) clean.Append(c);
        }
        return clean.ToString().Trim();
    }

    private static string Latin(ReadOnlySpan<byte> bytes)
    {
        var text = new StringBuilder(bytes.Length);
        foreach (var b in bytes) text.Append(EbuLatin[b]);
        return text.ToString();
    }

    /// <summary>EBU Latin, for the transmitter; characters it doesn't have become a question mark.</summary>
    public static byte[] ToLatin(string text) => [.. text.Select(c => EbuLatin.IndexOf(c) is var at and >= 0 ? (byte)at : (byte)'?')];
}
