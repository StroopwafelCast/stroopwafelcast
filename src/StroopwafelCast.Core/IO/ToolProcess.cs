using System.Diagnostics;
using System.Text;

namespace StroopwafelCast.Core.IO;

/// <summary>Starting the tools (ffmpeg, ffprobe, welle-cli).</summary>
public static class ToolProcess
{
    static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    /// <summary>
    /// Their text is UTF-8 (ffprobe's JSON with titles and tags, subtitles as WebVTT, log lines): read it so on Windows
    /// too, where a redirected stream is otherwise read in the console's code page. Only the redirected streams (an
    /// encoding on one that isn't redirected makes Start throw); raw bytes through BaseStream are unaffected.
    /// </summary>
    public static ProcessStartInfo Utf8(this ProcessStartInfo psi)
    {
        if (psi.RedirectStandardOutput) psi.StandardOutputEncoding = Utf8NoBom;
        if (psi.RedirectStandardError) psi.StandardErrorEncoding = Utf8NoBom;
        return psi;
    }
}
