using System.Text;
using StroopwafelCast.Api.Infrastructure;
using StroopwafelCast.Core.Data;
using StroopwafelCast.Core.Configuration;
using StroopwafelCast.Core.Entities;
using StroopwafelCast.Core.LiveTv;
using StroopwafelCast.Core.LiveTv.Xtream;
using StroopwafelCast.Core.LiveTv.Hls;
using StroopwafelCast.Core.LiveTv.Tuners;
using StroopwafelCast.Core.Radio;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.EntityFrameworkCore;
using StroopwafelCast.Core.IO;

namespace StroopwafelCast.Api.Endpoints;

/// <summary>
/// Every channel plays through StroopwafelCast: the browser never fetches a stream itself (no CORS, headers it can't send,
/// HTTP streams on an HTTPS page, provider URLs with credentials in them), and <see cref="LiveStreamHub"/> makes all
/// devices watching a channel share one upstream stream. Playlists are rewritten so every URI in them comes back here;
/// everything else (segments, keys, init sections, subtitles) is relayed as is. Anonymous: the token in the URL is the
/// permission.
/// </summary>
public static class LiveTvProxyEndpoint
{
    /// <summary>Upstream types relayed as they are; anything else is sent as octet-stream (never HTML or script).</summary>
    private static readonly string[] RelayedTypes = ["video/", "audio/", "text/vtt", "application/mp4", "application/octet-stream", "image/"];

    public static void MapLiveTvProxy(this IEndpointRouteBuilder api)
    {
        api.MapGet("/livetv/proxy/{token}/{**rest}", ProxyAsync).AllowAnonymous().ExcludeFromDescription();
    }

    private static async Task<IResult> ProxyAsync(
        string token, HttpContext http, LiveProxyTokens tokens, IDbContextFactory<StroopwafelCastDbContext> dbFactory,
        LiveStreamHub hub, TunerHub tuners, RadioHub radio, PlaylistHub playlists, ISecretProtector secrets, IHostApplicationLifetime lifetime)
    {
        if (RawRest(http, token) is not { } rest) return TypedResults.NotFound();
        var target = tokens.Resolve(token, rest, out var error);
        if (target is null)
            return error == ProxyTokenError.Expired
                ? TypedResults.Problem(statusCode: StatusCodes.Status410Gone, title: "This stream link has expired.")
                : TypedResults.NotFound();
        // A radio station: our own HLS, from its conversion folder.
        if (target.Url.Scheme == "radio") return await ServeHls(http, radio.FileFor, target.ChannelId, target.Url, asleep: radio.IsAsleep);
        // A converted playlist channel (raw MPEG-TS, HLS browsers can't decode): our own HLS too.
        if (target.Url.Scheme == "live") return await ServeHls(http, playlists.FileFor, target.ChannelId, target.Url, playlists.TextFor);

        await using var db = await dbFactory.CreateDbContextAsync(http.RequestAborted);
        var row = await db.TvChannels.AsNoTracking().Where(c => c.Id == target.ChannelId && !c.Hidden)
            .Select(c => new { c.Id, c.Name, c.StreamUrl, c.UserAgent, c.Referrer, c.M3uSourceId, c.TunerSourceId, Kind = c.SniffedKind ?? c.Kind })
            .FirstOrDefaultAsync(http.RequestAborted);
        if (row is null) return TypedResults.NotFound();
        if (row.TunerSourceId is not null) return await ServeHls(http, tuners.FileFor, row.Id, target.Url, tuners.TextFor);
        var source = await db.M3uSources.AsNoTracking().FirstOrDefaultAsync(s => s.Id == row.M3uSourceId, http.RequestAborted);
        if (source is null) return TypedResults.NotFound();
        // Being recorded: it plays from the recording's conversion now (one upstream connection); the player asks again.
        if (playlists.IsHeld(row.Id))
            return TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: "This channel is being recorded: load it again.");
        var channel = new { row.Id, row.Name, row.StreamUrl, UserAgent = row.UserAgent ?? source.UserAgent, Referrer = row.Referrer ?? source.Referrer, row.M3uSourceId };
        // The channel's own stream (an Xtream link as the account's URL) is the entry: a playlist, or a reason to convert.
        var isEntry = XtreamSources.StreamUrl(source, row.StreamUrl, row.Kind, secrets) is { } entryUrl
                      && Uri.TryCreate(entryUrl, UriKind.Absolute, out var entry) && entry.AbsoluteUri == target.Url.AbsoluteUri;

        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(http.RequestAborted, lifetime.ApplicationStopping);
        LiveFetch fetch;
        try
        {
            // "bytes=0-" is the whole file: answered in full (allowed for a range request), it shares the download.
            var range = http.Request.Headers.Range is { Count: > 0 } r && r.ToString() is var asked && asked != "bytes=0-" ? asked : null;
            fetch = await hub.GetAsync(new LiveUpstream(channel.Id, channel.Name, channel.UserAgent, channel.Referrer, channel.M3uSourceId, source.AtHome == true),
                target.Url, range, isEntry, Viewer(http), cancel.Token);
        }
        catch (OperationCanceledException)
        {
            return TypedResults.Empty; // the player went away
        }

        switch (fetch)
        {
            case LiveFetch.Failed failed:
                return TypedResults.Problem(statusCode: failed.Status, title: failed.Title);

            case LiveFetch.Retry retry:
                // Raw MPEG-TS, or HLS only in codecs browsers can't decode: converted from now on (the player asks for
                // the channel again). Only while the link is the one that was looked at.
                var same = db.TvChannels.Where(c => c.Id == channel.Id && c.StreamUrl == channel.StreamUrl);
                if (retry.Ts) await same.ExecuteUpdateAsync(u => u.SetProperty(c => c.SniffedKind, (ChannelKind?)ChannelKind.Ts), cancel.Token);
                if (retry.Convert) await same.ExecuteUpdateAsync(u => u.SetProperty(c => c.Convert, true), cancel.Token);
                hub.End(channel.Id, retry.Ts ? "it's raw MPEG-TS: converted from now on" : "browsers can't decode it: converted from now on");
                return TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: "This channel plays converted from now on: load it again.");

            case LiveFetch.Playlist playlist:
                SetSafetyHeaders(http.Response);
                http.Response.ContentType = "application/vnd.apple.mpegurl";
                http.Response.Headers.CacheControl = "no-store";
                var rewritten = HlsRewriter.Rewrite(playlist.Text, playlist.FinalUri, uri => tokens.UrlFor(channel.Id, uri) ?? uri.AbsoluteUri);
                try
                {
                    await http.Response.WriteAsync(rewritten, cancel.Token);
                }
                catch (Exception ex) when (IsGone(ex))
                {
                }
                return TypedResults.Empty;

            case LiveFetch.Body body:
                SetSafetyHeaders(http.Response);
                http.Response.StatusCode = body.Status;
                var type = body.ContentType;
                http.Response.ContentType = type is not null && RelayedTypes.Any(t => type.StartsWith(t, StringComparison.Ordinal)) ? type : "application/octet-stream";
                http.Response.Headers.CacheControl = "no-store";
                if (body.Length is { } length) http.Response.ContentLength = length;
                if (body.ContentRange is { } contentRange) http.Response.Headers.ContentRange = contentRange;
                if (body.AcceptRanges is { } acceptRanges) http.Response.Headers.AcceptRanges = acceptRanges;
                try
                {
                    await body.Content.CopyToAsync(http.Response.Body, cancel.Token);
                }
                catch (Exception ex) when (IsGone(ex))
                {
                    // The player went away, or the upstream dropped mid-segment: cut the response short (the player retries).
                    http.Abort();
                }
                return TypedResults.Empty;

            default:
                throw new InvalidOperationException("Unknown fetch result.");
        }
    }

    /// <summary>
    /// HLS we make (a tuner channel, a radio station): the playlist and its segments, from the conversion folder. Gone
    /// (404) when the stream stopped: the player asks for play info again and gets the reason. A viewer whose sleep
    /// timer ran out (<paramref name="asleep"/>, radio) gets the playlist as finished, so its player stops at the end.
    /// <paramref name="textFor"/> makes the files of the subtitle track (<see cref="LiveSubtitles"/>).
    /// </summary>
    private static async Task<IResult> ServeHls(HttpContext http, Func<Guid, string, string, string?> fileFor, Guid id, Uri target,
        Func<Guid, string, string, CancellationToken, Task<string?>>? textFor = null, Func<string, bool>? asleep = null)
    {
        var name = Path.GetFileName(target.AbsolutePath);
        if (textFor is not null && (name is LiveSubtitles.MasterName or LiveSubtitles.PlaylistName || name.EndsWith(".vtt", StringComparison.Ordinal)))
        {
            string? made;
            try
            {
                made = await textFor(id, name, Viewer(http), http.RequestAborted);
            }
            catch (OperationCanceledException)
            {
                return TypedResults.Empty; // the player went away
            }
            if (made is null) return TypedResults.NotFound();
            SetSafetyHeaders(http.Response);
            var isVtt = name.EndsWith(".vtt", StringComparison.Ordinal);
            http.Response.Headers.CacheControl = isVtt ? "private, max-age=1800" : "no-store";
            return TypedResults.Text(isVtt ? made : WithViewer(http, made), isVtt ? "text/vtt" : PlaylistType, Encoding.UTF8);
        }
        if (fileFor(id, name, Viewer(http)) is not { } path) return TypedResults.NotFound();
        SetSafetyHeaders(http.Response);
        if (name != HlsFfmpeg.PlaylistName)
        {
            http.Response.Headers.CacheControl = "private, max-age=1800"; // names are unique per stream
            return new SharedFileResult(path, "video/mp2t", enableRangeProcessing: true);
        }
        // The playlist changes every segment.
        http.Response.Headers.CacheControl = "no-store";
        string text;
        try
        {
            text = await SharedFile.ReadAllTextAsync(path, http.RequestAborted);
        }
        catch (IOException)
        {
            return TypedResults.NotFound();
        }
        text = WithViewer(http, text);
        if (asleep?.Invoke(Viewer(http)) == true && !text.Contains("#EXT-X-ENDLIST", StringComparison.Ordinal))
            text = text.TrimEnd('\n') + "\n#EXT-X-ENDLIST\n";
        return TypedResults.Text(text, PlaylistType);
    }

    private const string PlaylistType = "application/vnd.apple.mpegurl";

    /// <summary>One of our playlists with the player's id on every link in it, so every request tells who it is.</summary>
    private static string WithViewer(HttpContext http, string playlist)
    {
        var viewer = http.Request.Query["viewer"].ToString();
        if (!IsPlayerId(viewer)) return playlist;
        return string.Join('\n', playlist.Split('\n').Select(line =>
            line.Length == 0 ? line
            : line[0] != '#' ? $"{line}?viewer={viewer}"
            : line.Replace($"URI=\"{LiveSubtitles.PlaylistName}\"", $"URI=\"{LiveSubtitles.PlaylistName}?viewer={viewer}\"", StringComparison.Ordinal)));
    }

    private static bool IsGone(Exception ex) =>
        ex is OperationCanceledException or IOException or Microsoft.AspNetCore.Connections.ConnectionResetException;

    /// <summary>
    /// Tells viewers apart (only kept in memory while a channel streams): the player's own id when it sends one
    /// (<c>?viewer=</c>, tuner channels), else address and user agent.
    /// </summary>
    public static string Viewer(HttpContext http, string? playerId = null)
    {
        playerId ??= http.Request.Query["viewer"].ToString();
        if (IsPlayerId(playerId)) return "p:" + playerId;
        var agent = http.Request.Headers.UserAgent.ToString();
        return $"{http.Connection.RemoteIpAddress}|{(agent.Length > 200 ? agent[..200] : agent)}";
    }

    public static bool IsPlayerId(string? id) =>
        id is { Length: >= 8 and <= 64 } && id.All(c => char.IsAsciiLetterOrDigit(c) || c == '-');

    /// <summary>Nothing relayed can run as a page of ours, whatever the upstream sends.</summary>
    private static void SetSafetyHeaders(HttpResponse response)
    {
        response.Headers.XContentTypeOptions = "nosniff";
        response.Headers.ContentSecurityPolicy = "sandbox";
    }

    /// <summary>
    /// The part after the token, exactly as the client sent it (path and query): the request target before ASP.NET
    /// decoded it, so escapes like %2F in an upstream path survive.
    /// </summary>
    private static string? RawRest(HttpContext http, string token)
    {
        var raw = http.Features.Get<IHttpRequestFeature>()?.RawTarget;
        if (string.IsNullOrEmpty(raw)) raw = http.Request.PathBase.ToUriComponent() + http.Request.Path.ToUriComponent() + http.Request.QueryString.ToUriComponent();
        if (!raw.StartsWith('/') && Uri.TryCreate(raw, UriKind.Absolute, out var absolute)) raw = absolute.PathAndQuery; // absolute-form
        var start = raw.IndexOf(LiveProxyTokens.RoutePrefix, StringComparison.Ordinal);
        if (start < 0) return null;
        var afterPrefix = raw[(start + LiveProxyTokens.RoutePrefix.Length)..];
        if (!afterPrefix.StartsWith(token + "/", StringComparison.Ordinal)) return null;
        return afterPrefix[(token.Length + 1)..];
    }
}
