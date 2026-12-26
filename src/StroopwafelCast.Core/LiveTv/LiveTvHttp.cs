using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using StroopwafelCast.Core.Configuration;
using StroopwafelCast.Core.Network;

namespace StroopwafelCast.Core.LiveTv;

/// <summary>Something about a playlist or guide the admin should see as the source's error.</summary>
public sealed class LiveTvException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// HTTP for playlists, guides and proxied streams. Redirects are followed here rather than by the handler: the final
/// URL is the base for a playlist's relative URIs, the handler refuses https→http hops that IPTV links do take, and a
/// test's fake handler would never follow them.
/// </summary>
public static partial class LiveTvHttp
{
    [GeneratedRegex(@"\b(https?|rtmp|rtsp)://([^/\s'""<>]+)[^\s'""<>]*", RegexOptions.IgnoreCase)]
    private static partial Regex UrlPattern();

    /// <summary>
    /// Text with every URL cut to its host ("http://host/…"): provider URLs carry accounts and passwords (Xtream's
    /// <c>/live/user/password/1.ts</c>), and ffmpeg's errors quote them.
    /// </summary>
    public static string Redact(string text) => UrlPattern().Replace(text, m => $"{m.Groups[1].Value}://{HostOnly(m.Groups[2].Value)}/…");

    private static string HostOnly(string authority) => authority.LastIndexOf('@') is var at and >= 0 ? authority[(at + 1)..] : authority;

    public const string ClientName = "livetv";
    public const string StreamClientName = "livetv-stream";
    public const int MaxRedirects = 5;

    /// <summary>
    /// Sends a GET, following up to 5 redirects; returns the last response (headers only) and its URL. With a
    /// <paramref name="login"/>, a 401 from the first URL's host is answered once (<see cref="HttpChallenge"/>); another
    /// host never gets it. <paramref name="atHome"/>: the source is at home, so it may lead to the home network
    /// (<see cref="SourceHome"/>).
    /// </summary>
    public static async Task<(HttpResponseMessage Response, Uri FinalUri)> GetAsync(
        HttpClient client, Uri url, string? userAgent, string? referrer, CancellationToken ct, Action<HttpRequestMessage>? configure = null,
        HttpLogin? login = null, bool atHome = false)
    {
        var origin = url.GetLeftPart(UriPartial.Authority);
        string? authorization = null;
        var answered = false;
        for (var hop = 0; ; hop++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.TryAddWithoutValidation("User-Agent", AppUserAgent.Or(userAgent));
            if (!string.IsNullOrWhiteSpace(referrer)) request.Headers.TryAddWithoutValidation("Referer", referrer);
            if (authorization is not null) HttpChallenge.Apply(request, authorization);
            configure?.Invoke(request);
            request.MayGoHome(atHome);
            var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            if (response.StatusCode == HttpStatusCode.Unauthorized && login is not null && !answered
                && url.GetLeftPart(UriPartial.Authority) == origin && HttpChallenge.Answer(response, login, url) is { } answer)
            {
                response.Dispose();
                authorization = answer;
                answered = true;
                hop--; // the same request again, with the answer
                continue;
            }
            authorization = null;
            if (IsRedirect(response.StatusCode) && response.Headers.Location is { } location)
            {
                var next = location.IsAbsoluteUri ? location : new Uri(url, location);
                response.Dispose();
                if (hop >= MaxRedirects) throw new LiveTvException($"Too many redirects (more than {MaxRedirects}).");
                if (next.Scheme != Uri.UriSchemeHttp && next.Scheme != Uri.UriSchemeHttps)
                    throw new LiveTvException($"A redirect led to an unsupported address ({next.Scheme}:).");
                url = next;
                continue;
            }
            return (response, url);
        }
    }

    private static bool IsRedirect(HttpStatusCode status) =>
        status is HttpStatusCode.MovedPermanently or HttpStatusCode.Found or HttpStatusCode.SeeOther
            or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect;

    /// <summary>An http(s) URL, else null (then the location is a file path).</summary>
    public static Uri? AsUrl(string location) =>
        Uri.TryCreate(location.Trim(), UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps) ? uri : null;

    /// <summary>Why a location can't be used, or null: an http(s) URL, or an absolute path to a readable file.</summary>
    public static string? ValidateLocation(string? location)
    {
        if (string.IsNullOrWhiteSpace(location)) return "Enter a URL or a file path.";
        var value = location.Trim();
        if (value.Length > 2048) return "That's longer than 2048 characters.";
        if (AsUrl(value) is not null) return null;
        if (Uri.TryCreate(value, UriKind.Absolute, out var other) && other.Scheme != Uri.UriSchemeFile)
            return $"Only http and https URLs are supported, not {other.Scheme}:.";
        if (!Path.IsPathFullyQualified(value)) return "Enter an http(s) URL or an absolute file path.";
        if (Directory.Exists(value)) return "That's a folder; pick the file itself.";
        if (!File.Exists(value)) return "There's no file at that path.";
        try
        {
            using var _ = new FileStream(value, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1);
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return "The server can't read that file.";
        }
    }

    /// <summary>Reads a response body as text, failing past <paramref name="maxBytes"/>.</summary>
    public static async Task<string> ReadTextAsync(Stream body, int maxBytes, CancellationToken ct)
    {
        var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int n;
        while ((n = await body.ReadAsync(chunk, ct)) > 0)
        {
            if (buffer.Length + n > maxBytes) throw new LiveTvException($"It's larger than {maxBytes / (1024 * 1024)} MB.");
            buffer.Write(chunk, 0, n);
        }
        return Decode(buffer.GetBuffer().AsSpan(0, (int)buffer.Length));
    }

    /// <summary>UTF-8 (with or without BOM), else Latin-1 so a stray byte doesn't fail a playlist.</summary>
    public static string Decode(ReadOnlySpan<byte> bytes)
    {
        if (bytes.StartsWith("﻿"u8)) bytes = bytes[3..];
        try
        {
            return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            return Encoding.Latin1.GetString(bytes);
        }
    }

    /// <summary>A short reason for a failed request, for the admin and the player.</summary>
    public static string Describe(Exception ex) => ex switch
    {
        LiveTvException or XmltvException => ex.Message,
        HttpRequestException { InnerException: HomeNetworkException home } =>
            $"{home.Message}, which a source on the internet may not use. Did the source move there? Save it again.",
        HttpRequestException { StatusCode: { } status } => $"The server answered {(int)status}.",
        HttpRequestException h => $"Couldn't connect: {h.Message}",
        TaskCanceledException or TimeoutException => "It took too long to answer.",
        UnauthorizedAccessException => "The server can't read that file.",
        IOException io => $"Couldn't read it: {io.Message}",
        _ => ex.Message,
    };
}
