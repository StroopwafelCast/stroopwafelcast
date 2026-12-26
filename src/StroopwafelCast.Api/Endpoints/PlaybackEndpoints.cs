using System.Globalization;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using StroopwafelCast.Api.Auth;
using StroopwafelCast.Api.Infrastructure;
using StroopwafelCast.Core.Data;
using StroopwafelCast.Core.Discs;
using StroopwafelCast.Core.Entities;
using StroopwafelCast.Core.Playback;
using StroopwafelCast.Core.Playback.Hls;
using StroopwafelCast.Core.Probing;
using StroopwafelCast.Core.Segments;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Server.Kestrel.Core.Features;
using Microsoft.EntityFrameworkCore;
using Microsoft.Net.Http.Headers;

namespace StroopwafelCast.Api.Endpoints;

/// <summary>Playback info, the file itself (direct play), converted streams, subtitles and progress.</summary>
public static class PlaybackEndpoints
{
    public static void MapPlaybackEndpoints(this IEndpointRouteBuilder api)
    {
        api.MapGet("/items/{id:guid}/playback", InfoAsync).WithTags("Playback").RequireAuthorization();
        api.MapPost("/playback/progress", ProgressAsync).WithTags("Playback").RequireAuthorization();
        api.MapPost("/playback/subtitles", ShowSubtitlesAsync).WithTags("Playback").RequireAuthorization();
        api.MapGet("/playback/speedtest", SpeedTestAsync).ExcludeFromDescription().RequireAuthorization();

        var files = api.MapGroup("/files/{id:guid}").WithTags("Playback").RequireAuthorization().RequireFileAccess();
        files.MapGet("/stream", StreamAsync).ExcludeFromDescription();
        files.MapGet("/remux", RemuxAsync).ExcludeFromDescription();
        files.MapPost("/hls", StartHlsAsync);
        api.MapGet("/streams/{stream}/hls/{file}", HlsFile).ExcludeFromDescription().RequireAuthorization();
        api.MapGet("/streams/{stream}", NextPartAsync).ExcludeFromDescription().RequireAuthorization();
        api.MapDelete("/streams/{stream}", StopStreamAsync).WithTags("Playback").RequireAuthorization();
        files.MapGet("/keyframe", KeyframeAsync);
        files.MapGet("/subtitles/{key}", SubtitleStatusAsync);
        files.MapGet("/subtitles/{key}.vtt", SubtitleVttAsync).ExcludeFromDescription();
        files.MapGet("/subtitles/{key}/pictures", SubtitlePicturesAsync);
    }

    // ---- Info --------------------------------------------------------------------------------------

    /// <param name="title">For a disc: the title to play (a DVD's "1:1", title set and PGC; a Blu-ray's "0:121", its playlist); the film when left out.</param>
    /// <param name="angle">For a DVD: the angle (1–9) its angle blocks play; the first when left out.</param>
    private static async Task<Results<Ok<PlaybackInfo>, NotFound, ProblemHttpResult>> InfoAsync(
        Guid id, Guid? fileId, string? title, int? angle, ClaimsPrincipal principal, HttpContext http, StroopwafelCastDbContext db, PlaybackService playback,
        SubtitleService subtitles, Remuxer remuxer, CancellationToken ct)
    {
        DvdTitleRef? discTitle = null;
        if (!string.IsNullOrEmpty(title))
        {
            if (!DvdTitleRef.TryParse(title, out var parsed))
                return TypedResults.Problem(statusCode: StatusCodes.Status400BadRequest, title: "title must look like \"1:1\".");
            discTitle = parsed;
        }
        var item = await db.Items.AsNoTracking().FirstOrDefaultAsync(i => i.Id == id, ct);
        if (item is null) return TypedResults.NotFound();
        if (item.Kind is not (ItemKind.Movie or ItemKind.Episode or ItemKind.Extra or ItemKind.Recording))
            return TypedResults.Problem(statusCode: StatusCodes.Status400BadRequest, title: "Only movies, episodes, extras and recordings can be played.");

        PlaybackSource source;
        try
        {
            source = await playback.ForItemAsync(id, fileId, ct, discTitle, angle ?? 1);
        }
        catch (PlaybackException ex)
        {
            return Problem(ex);
        }

        var files = await db.MediaFiles.AsNoTracking().Where(f => f.ItemId == id && f.MissingSince == null)
            .OrderByDescending(f => f.Size).Select(f => new { f.Id, f.RelativePath }).ToListAsync(ct);
        var series = item.SeriesId is { } sid
            ? await db.Items.AsNoTracking().Where(s => s.Id == sid)
                .Select(s => new { s.Title, s.PrimaryImageId, s.PrimaryImageHash, s.BackdropImageId, s.BackdropImageHash }).FirstOrDefaultAsync(ct)
            : null;
        var userId = principal.GetUserId();
        var showSubtitles = item.Kind == ItemKind.Episode && item.SeriesId is { } showId
            ? ReadChoice(await db.UserItemData.AsNoTracking().Where(d => d.UserId == userId && d.ItemId == showId)
                .Select(d => d.SubtitleChoice).FirstOrDefaultAsync(ct))
            : null;

        PlaybackNext? next = null;
        if (item.Kind == ItemKind.Episode && item.SeriesId is { } seriesId)
        {
            var sorted = EpisodeSequence.Sort(await ItemQueries.EpisodeRefsAsync(db, seriesId, userId, ct));
            var current = sorted.FirstOrDefault(e => e.Id == item.Id);
            if (current is not null && EpisodeSequence.After(sorted, current) is { } after)
            {
                var nextTitle = await db.Items.Where(i => i.Id == after.Id).Select(i => i.Title).FirstAsync(ct);
                next = new PlaybackNext(after.Id, nextTitle, after.Season, after.Episode, after.EpisodeEnd);
            }
        }

        var recording = item.Kind == ItemKind.Recording
            ? await db.Recordings.AsNoTracking().Where(r => r.ItemId == item.Id)
                .Select(r => new PlaybackRecording(r.SubTitle, r.ChannelName, r.ProgrammeStartUtc)).FirstOrDefaultAsync(ct)
            : null;
        var video = source.Video;
        var tracks = await subtitles.ListAsync(source, ct);
        return TypedResults.Ok(new PlaybackInfo(
            item.Id, item.Kind, item.Title, series?.Title, item.SeriesId, item.SeasonNumber, item.EpisodeNumber, item.EpisodeNumberEnd,
            source.File.Id, files.Select(f => new PlaybackFile(f.Id, Path.GetFileName(f.RelativePath))).ToList(),
            source.File.Container, MimeOf(source.File.Container), source.Duration,
            video is null ? null : new PlaybackVideo(video.Index, video.Codec ?? "unknown", video.Profile, video.BitDepth, video.Width, video.Height,
                video.FrameRate, source.File.Hdr, video.DvProfile, CodecStrings.Video(video), source.File.Bitrate,
                video.FieldOrder is "tt" or "bb" or "tb" or "bt", video.CodecTag),
            source.Audio.Select(a => new PlaybackAudio(a.Index, a.Codec ?? "unknown", a.Channels, Languages.FromCode(a.Language)?.Code,
                AudioLabel(a), a.Index == source.DefaultAudio?.Index, CodecStrings.Audio(a), CodecStrings.IsBrowserSafeAudio(a.Codec),
                CodecStrings.CanCopyAudio(a.Codec))).ToList(),
            tracks.Select(t => new PlaybackSubtitle(t.Key, t.IsText, t.External, t.Language?.Code, t.Label, t.Forced, t.IsDefault,
                remuxer.IsAvailable && (t.DiscStream is not null || (source.Disc is null && PlaybackService.CanBurn(source, t))),
                t.DiscStream, source.Disc is null && SubtitleService.Drawable(source, t))).ToList(),
            next,
            ItemQueries.Ref(item.PrimaryImageId, item.PrimaryImageHash) ?? ItemQueries.Ref(series?.PrimaryImageId, series?.PrimaryImageHash),
            ItemQueries.Ref(item.BackdropImageId, item.BackdropImageHash) ?? ItemQueries.Ref(series?.BackdropImageId, series?.BackdropImageHash),
            remuxer.IsAvailable,
            ClientNetwork.Of(http.Connection.RemoteIpAddress),
            source.Chapters.Where(c => source.Duration <= 0 || c.Start < source.Duration)
                .Select(c => new PlaybackChapter(c.Start, c.Title)).ToList(),
            recording,
            source.Disc is { } disc ? new PlaybackDisc(disc.Title.ToString(), disc.IsMain, disc.Angle, disc.Angles) : null,
            showSubtitles,
            FileVersion.Of(source.File.Id, source.File.Size, source.File.ModifiedAt),
            source.BlurayExtra?.ToString()));
    }

    private static SubtitleChoice? ReadChoice(string? json)
    {
        if (json is null) return null;
        try
        {
            return JsonSerializer.Deserialize<SubtitleChoice>(json, JsonSerializerOptions.Web);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    // ---- The show's subtitles ----------------------------------------------------------------------

    /// <summary>
    /// The subtitles picked in an episode, kept on its show (the series' user data) so its next episodes start with
    /// the same, on any device. Only episodes: a film's next one starts with the device's language.
    /// </summary>
    private static async Task<Results<NoContent, NotFound, ProblemHttpResult>> ShowSubtitlesAsync(
        ShowSubtitlesRequest request, ClaimsPrincipal principal, StroopwafelCastDbContext db, CancellationToken ct)
    {
        if (request.Choice is not { } choice) return TypedResults.Problem(statusCode: StatusCodes.Status400BadRequest, title: "Choose the subtitles.");
        if (choice.Language?.Length > 16 || choice.Label?.Length > 256)
            return TypedResults.Problem(statusCode: StatusCodes.Status400BadRequest, title: "The subtitle choice is too long.");
        var item = await db.Items.AsNoTracking().Where(i => i.Id == request.ItemId)
            .Select(i => new { i.Kind, i.SeriesId }).FirstOrDefaultAsync(ct);
        if (item is null) return TypedResults.NotFound();
        if (item.Kind != ItemKind.Episode || item.SeriesId is not { } seriesId)
            return TypedResults.Problem(statusCode: StatusCodes.Status400BadRequest, title: "Only an episode's subtitles are kept for its show.");

        var json = JsonSerializer.Serialize(choice.Off ? new SubtitleChoice(true, null, null, false) : choice, JsonSerializerOptions.Web);
        var userId = principal.GetUserId();
        var now = DateTime.UtcNow;
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO UserItemData (UserId, ItemId, Played, PlayCount, LastPlayedAt, PositionTicks, IsFavorite, SubtitleChoice, UpdatedAt)
            SELECT {userId}, Id, 0, 0, NULL, 0, 0, {json}, {now}
            FROM Items
            WHERE Id = {seriesId}
            ON CONFLICT (UserId, ItemId) DO UPDATE SET SubtitleChoice = excluded.SubtitleChoice, UpdatedAt = excluded.UpdatedAt
            """, ct);
        return TypedResults.NoContent();
    }

    // ---- Speed test --------------------------------------------------------------------------------

    /// <summary>The largest speed-test download (the player's biggest step; a gigabit link takes ~0.13 s).</summary>
    public const int SpeedTestMaxBytes = 16 << 20;

    /// <summary>Random bytes, so no proxy on the way can compress them and fake a faster connection.</summary>
    private static readonly byte[] SpeedTestData = RandomNumberGenerator.GetBytes(1 << 20);

    /// <summary>
    /// <paramref name="bytes"/> random bytes for the player's speed test (web/src/components/player/speed-test.ts):
    /// before a film starts on Auto on a network it doesn't know yet, it times a few of these to pick the starting size.
    /// Nothing is read from disk or converted; the data comes from memory, so the timing is the connection's.
    /// </summary>
    private static async Task<IResult> SpeedTestAsync(int? bytes, HttpContext http, IHostApplicationLifetime lifetime)
    {
        if (bytes is not (> 0 and <= SpeedTestMaxBytes))
            return TypedResults.ValidationProblem(new Dictionary<string, string[]>
            {
                ["bytes"] = [$"A size of 1 to {SpeedTestMaxBytes} bytes."],
            });
        http.Response.ContentType = "application/octet-stream";
        http.Response.ContentLength = bytes;
        http.Response.Headers.CacheControl = "no-store";
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(http.RequestAborted, lifetime.ApplicationStopping);
        try
        {
            for (var left = bytes.Value; left > 0;)
            {
                var n = Math.Min(left, 64 << 10);
                var offset = (bytes.Value - left) % SpeedTestData.Length;
                n = Math.Min(n, SpeedTestData.Length - offset);
                await http.Response.Body.WriteAsync(SpeedTestData.AsMemory(offset, n), cancel.Token);
                left -= n;
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException
            or Microsoft.AspNetCore.Connections.ConnectionResetException)
        {
            // The player's time ran out (its budget ends a slow download) or it went away.
        }
        return TypedResults.Empty;
    }

    /// <summary>"English · Commentary · AC-3 5.1".</summary>
    private static string AudioLabel(ProbeStream a)
    {
        var parts = new List<string> { Languages.FromCode(a.Language)?.Name ?? "Unknown" };
        if (a.Title is { Length: > 0 } title && !title.Equals(parts[0], StringComparison.OrdinalIgnoreCase)) parts.Add(title);
        var codec = a.Codec switch
        {
            "aac" => "AAC",
            "ac3" => "AC-3",
            "eac3" => "E-AC-3",
            "dts" => a.Profile is { Length: > 0 } p && p.StartsWith("DTS-HD", StringComparison.Ordinal) ? p : "DTS",
            "truehd" => "TrueHD",
            "opus" => "Opus",
            "flac" => "FLAC",
            "mp3" => "MP3",
            _ => a.Codec?.ToUpperInvariant(),
        };
        var channels = a.Channels switch
        {
            1 => "mono",
            2 => "stereo",
            6 => "5.1",
            8 => "7.1",
            { } n => $"{n} ch",
            _ => null,
        };
        parts.Add(string.Join(' ', new[] { codec, channels }.Where(x => x is not null)));
        return string.Join(" · ", parts);
    }

    private static string MimeOf(string? container) => container switch
    {
        "mp4" => "video/mp4",
        "mkv" => "video/x-matroska",
        "webm" => "video/webm",
        "mov" => "video/quicktime",
        "avi" => "video/x-msvideo",
        "ts" => "video/mp2t",
        "dvd" => "video/mpeg",
        _ => "application/octet-stream",
    };

    private static ProblemHttpResult Problem(PlaybackException ex) => TypedResults.Problem(
        statusCode: ex.Problem switch
        {
            SourceProblem.Offline => StatusCodes.Status503ServiceUnavailable,
            SourceProblem.Unreadable => StatusCodes.Status422UnprocessableEntity,
            _ => StatusCodes.Status404NotFound,
        },
        title: ex.Message);

    // ---- The file itself ---------------------------------------------------------------------------

    /// <summary>The original file with range requests (direct play). Opening it is bounded: a dead NAS mount can hang.</summary>
    private static async Task<IResult> StreamAsync(Guid id, PlaybackService playback, CancellationToken ct)
    {
        PlaybackSource source;
        try
        {
            source = await playback.ForFileAsync(id, ct);
        }
        catch (PlaybackException ex)
        {
            return Problem(ex);
        }
        if (source.Piped)
            return TypedResults.Problem(statusCode: StatusCodes.Status400BadRequest, title: "A disc isn't played as it is (remux).");
        FileStream stream;
        try
        {
            stream = await Task.Run(() => new FileStream(source.FullPath, new FileStreamOptions
            {
                Mode = FileMode.Open,
                Access = FileAccess.Read,
                Share = FileShare.ReadWrite | FileShare.Delete,
                Options = FileOptions.Asynchronous | FileOptions.SequentialScan,
            }), ct).WaitAsync(TimeSpan.FromSeconds(5), ct);
        }
        catch (TimeoutException)
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status503ServiceUnavailable, title: "The library folder isn't responding.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status404NotFound, title: $"The file can't be opened: {ex.Message}");
        }
        var modified = new DateTimeOffset(source.File.ModifiedAt, TimeSpan.Zero);
        var etag = new EntityTagHeaderValue($"\"{source.File.Size:x}-{source.File.ModifiedAt.Ticks:x}\"");
        return TypedResults.File(stream, MimeOf(source.File.Container), lastModified: modified, entityTag: etag, enableRangeProcessing: true);
    }

    // ---- Converted streams -------------------------------------------------------------------------

    /// <summary>
    /// The file as fragmented MP4 from <paramref name="start"/>: video copied (from a keyframe, see <c>/keyframe</c>) or,
    /// with <c>video=transcode</c>, re-encoded to H.264 from exactly <paramref name="start"/>, fitted into
    /// <paramref name="box"/> ("2560x1440", the screen; Auto) or the <paramref name="quality"/> chosen in the player
    /// ("1440", "1080", "720", "480"), with the picture subtitle <paramref name="burn"/> (a subtitle key) drawn in. The chosen
    /// audio track is copied or converted to stereo AAC. One per player session; no ranges (a seek is a new request).
    /// With <paramref name="chunk"/>, only the first part (that many bytes; <c>X-StroopwafelCast-Stream</c> names the stream for
    /// the next, see <see cref="NextPartAsync"/>).
    /// </summary>
    private static async Task<IResult> RemuxAsync(
        Guid id, double? start, int? audio, bool? aac, string? session, string? video, string? quality, string? box, string? burn, long? chunk,
        string? title, int? angle, HttpContext http, ClaimsPrincipal principal, PlaybackService playback, SubtitleService subtitles, Remuxer remuxer,
        IHostApplicationLifetime lifetime)
    {
        var range = http.Request.Headers.Range.ToString();
        if (range.Length > 0 && !range.StartsWith("bytes=0-", StringComparison.Ordinal))
            return TypedResults.StatusCode(StatusCodes.Status416RangeNotSatisfiable);

        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(http.RequestAborted, lifetime.ApplicationStopping);
        var (request, problem) = await ConversionAsync(id, start, audio, aac, video, quality, box, burn, title, angle, playback, subtitles, cancel.Token);
        if (request is null) return problem!;

        RemuxProcess process;
        try
        {
            process = await remuxer.StartAsync(request, principal.GetUserId(),
                string.IsNullOrWhiteSpace(session) ? "default" : session, App(http), cancel.Token);
        }
        catch (RemuxException ex)
        {
            return Problem(ex);
        }
        catch (OperationCanceledException)
        {
            return TypedResults.Empty;
        }

        if (process.Transcode is { } output)
        {
            http.Response.Headers["X-StroopwafelCast-Transcode"] = output.Encoder switch
            {
                TranscodeEncoder.Nvenc => "nvenc",
                TranscodeEncoder.Vaapi => "vaapi",
                _ => "cpu",
            };
            http.Response.Headers["X-StroopwafelCast-Output"] = $"{output.Width}x{output.Height}";
        }
        http.Response.Headers["X-StroopwafelCast-Stream"] = process.Id;
        await SendPartAsync(process, chunk, http, cancel.Token);
        return TypedResults.Empty;
    }

    /// <summary>What a converted stream's query asks for (<see cref="RemuxAsync"/>), or what's wrong with it.</summary>
    private static async Task<(RemuxRequest? Request, ProblemHttpResult? Problem)> ConversionAsync(
        Guid id, double? start, int? audio, bool? aac, string? video, string? quality, string? box, string? burn, string? title, int? angle,
        PlaybackService playback, SubtitleService subtitles, CancellationToken ct)
    {
        DvdTitleRef? discTitle = null;
        if (!string.IsNullOrEmpty(title))
        {
            if (!DvdTitleRef.TryParse(title, out var parsed))
                return (null, TypedResults.Problem(statusCode: StatusCodes.Status400BadRequest, title: "title must look like \"1:1\"."));
            discTitle = parsed;
        }
        PlaybackSource source;
        try
        {
            source = await playback.ForFileAsync(id, ct, discTitle, angle ?? 1);
        }
        catch (PlaybackException ex)
        {
            return (null, Problem(ex));
        }
        if (source.Disc is not null && (video != "transcode" || (!string.IsNullOrEmpty(burn) && !burn.StartsWith("dvd:", StringComparison.Ordinal))))
            return (null, TypedResults.Problem(statusCode: StatusCodes.Status400BadRequest, title: "A disc is always converted, with only its own subtitles drawn in."));
        var track = audio is { } index ? source.Audio.FirstOrDefault(a => a.Index == index) : source.DefaultAudio;
        if (track is null || source.Video is null)
            return (null, TypedResults.Problem(statusCode: StatusCodes.Status400BadRequest, title: "No such audio track, or no video."));
        var convert = aac == true || !CodecStrings.CanCopyAudio(track.Codec);
        var from = Math.Clamp(start ?? 0, 0, Math.Max(0, source.Duration - 1));

        TranscodeRequest? transcode = null;
        if (video == "transcode")
        {
            int? qualityHeight = quality switch { "1440" => 1440, "1080" => 1080, "720" => 720, "480" => 480, _ => null };
            var (boxWidth, boxHeight) = (qualityHeight is { } h ? TranscodePlan.QualityBox(h) : null) ?? Box(box) ?? (1920, 1080);
            BurnIn? burnIn = null;
            if (!string.IsNullOrEmpty(burn))
            {
                var picked = (await subtitles.ListAsync(source, ct)).FirstOrDefault(t => t.Key == burn);
                burnIn = picked is null ? null : await playback.BurnInAsync(source, picked, ct);
                if (burnIn is null)
                    return (null, TypedResults.Problem(statusCode: StatusCodes.Status400BadRequest, title: "This subtitle can't be drawn into the video."));
            }
            transcode = new TranscodeRequest(boxWidth, boxHeight, qualityHeight, burnIn);
        }
        else if (video is not null)
            return (null, TypedResults.Problem(statusCode: StatusCodes.Status400BadRequest, title: "video must be \"transcode\" or left out."));
        return (new RemuxRequest(source, from, track, convert, transcode), null);
    }

    /// <summary>Which phone app asks: its sign-in's token, hashed. Null for a browser, where two tabs may both play.</summary>
    private static string? App(HttpContext http) =>
        AppTokenHandler.TokenOf(http.Request) is { } token ? Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token))) : null;

    private static ProblemHttpResult Problem(RemuxException ex) => TypedResults.Problem(
        statusCode: ex.Busy ? StatusCodes.Status503ServiceUnavailable : StatusCodes.Status500InternalServerError, title: ex.Message);

    /// <summary>
    /// The same stream as <c>/remux</c>, with the same options, as HLS for a player that needs it (the iPhone app's): the
    /// answer says where its playlist is. A request of its own, because a player may load a playlist's address more than
    /// once. A seek is a new stream with the same <paramref name="session"/>, which ends the one before.
    /// </summary>
    private static async Task<Results<Ok<HlsStreamResponse>, ProblemHttpResult>> StartHlsAsync(
        Guid id, double? start, int? audio, bool? aac, string? session, string? video, string? quality, string? box, string? burn,
        string? title, int? angle, HttpContext http, ClaimsPrincipal principal, PlaybackService playback, SubtitleService subtitles, FilmStreams films,
        CancellationToken ct)
    {
        var (request, problem) = await ConversionAsync(id, start, audio, aac, video, quality, box, burn, title, angle, playback, subtitles, ct);
        if (request is null) return problem!;
        try
        {
            var stream = await films.StartAsync(request, principal.GetUserId(), string.IsNullOrWhiteSpace(session) ? "default" : session, App(http), ct);
            return TypedResults.Ok(new HlsStreamResponse(stream.Id, $"/api/streams/{stream.Id}/hls/{HlsPlaylist.Master}"));
        }
        catch (RemuxException ex)
        {
            return Problem(ex);
        }
    }

    /// <summary>A playlist, the header or a segment of an HLS stream. 404 when it's gone: the player starts a new stream.</summary>
    private static IResult HlsFile(string stream, string file, HttpContext http, ClaimsPrincipal principal, FilmStreams films)
    {
        if (films.Find(principal.GetUserId(), stream) is not { } film) return TypedResults.NotFound();
        http.Response.Headers.CacheControl = "no-store";
        if (film.Playlist(file) is { } text) return TypedResults.Text(text, "application/vnd.apple.mpegurl");
        if (film.FileFor(file) is not { } path) return TypedResults.NotFound();
        // A player with enough read ahead stops reading; don't let Kestrel's slow-reader limit break the segment off.
        if (http.Features.Get<IHttpMinResponseDataRateFeature>() is { } rate) rate.MinDataRate = null;
        return new SharedFileResult(path, "video/mp4", enableRangeProcessing: true);
    }

    /// <summary>
    /// The next <paramref name="chunk"/> bytes of a stream started by <see cref="RemuxAsync"/>; fewer means the end. 404
    /// when it's gone (replaced by a seek, stopped, idle too long): the player starts a new one where it is.
    /// </summary>
    private static async Task<IResult> NextPartAsync(
        string stream, long? chunk, HttpContext http, ClaimsPrincipal principal, Remuxer remuxer, IHostApplicationLifetime lifetime)
    {
        if (remuxer.Find(principal.GetUserId(), stream) is not { } process)
            return TypedResults.Problem(statusCode: StatusCodes.Status404NotFound, title: "This stream has ended.");
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(http.RequestAborted, lifetime.ApplicationStopping);
        await SendPartAsync(process, chunk ?? DefaultChunk, http, cancel.Token);
        return TypedResults.Empty;
    }

    /// <summary>The player is done with a stream (it left, or the stream it was reading was replaced).</summary>
    private static async Task<NoContent> StopStreamAsync(string stream, ClaimsPrincipal principal, Remuxer remuxer, FilmStreams films)
    {
        if (films.Find(principal.GetUserId(), stream) is { } film) await film.DisposeAsync();
        else if (remuxer.Find(principal.GetUserId(), stream) is { } process) await process.DisposeAsync();
        return TypedResults.NoContent();
    }

    private const long DefaultChunk = 8 << 20;

    /// <summary>
    /// Sends the whole stream (no <paramref name="chunk"/>) or its next part, then ends ffmpeg unless more parts can
    /// follow. A request the player abandons ends the stream: it only does that when it's done with it.
    /// </summary>
    private static async Task SendPartAsync(RemuxProcess process, long? chunk, HttpContext http, CancellationToken ct)
    {
        // A paused player stops reading; don't let Kestrel's slow-reader limit end the stream (the idle timeout does).
        if (http.Features.Get<IHttpMinResponseDataRateFeature>() is { } rate) rate.MinDataRate = null;
        http.Response.ContentType = "video/mp4";
        http.Response.Headers.CacheControl = "no-store";
        var max = chunk is { } bytes ? Math.Clamp(bytes, 64 << 10, 64 << 20) : long.MaxValue;
        // What of this part is already here: the player times only that much, so ffmpeg's speed doesn't count.
        http.Response.Headers["X-StroopwafelCast-Ready"] = Math.Min(process.Ready, max).ToString(CultureInfo.InvariantCulture);
        var more = false;
        try
        {
            await process.CopyAsync(http.Response.Body, max, ct);
            more = chunk is not null && !process.Ended;
        }
        catch (PartInProgressException)
        {
            http.Response.StatusCode = StatusCodes.Status409Conflict; // two requests for the same part: only before any byte
            more = true;
        }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or IOException
            or Microsoft.AspNetCore.Connections.ConnectionResetException)
        {
            // The player went away (seek, another track, closed), the stream was replaced, or the server is stopping.
        }
        if (!more) await process.DisposeAsync();
    }

    /// <summary>"2560x1440" → (2560, 1440), clamped to 320×180…3840×2160; anything else → null.</summary>
    private static (int Width, int Height)? Box(string? box)
    {
        if (box?.Split('x') is not [var w, var h]
            || !int.TryParse(w, NumberStyles.None, CultureInfo.InvariantCulture, out var width)
            || !int.TryParse(h, NumberStyles.None, CultureInfo.InvariantCulture, out var height)) return null;
        return (Math.Clamp(width, 320, 3840), Math.Clamp(height, 180, 2160));
    }

    private static async Task<Results<Ok<KeyframeResponse>, ProblemHttpResult>> KeyframeAsync(
        Guid id, double t, string? title, PlaybackService playback, CancellationToken ct)
    {
        try
        {
            var source = await playback.ForFileAsync(id, ct, TitleOf(title));
            return TypedResults.Ok(new KeyframeResponse(Math.Round(await playback.KeyframeAsync(source, t, ct), 3)));
        }
        catch (PlaybackException ex)
        {
            return Problem(ex);
        }
    }

    /// <summary>A disc's title from the query; null when it's left out (the film).</summary>
    private static DvdTitleRef? TitleOf(string? title) =>
        string.IsNullOrEmpty(title) ? null
        : DvdTitleRef.TryParse(title, out var parsed) ? parsed
        : throw new PlaybackException(SourceProblem.NotFound, "The disc has no such title.");

    // ---- Subtitles ---------------------------------------------------------------------------------

    private static async Task<(PlaybackSource? Source, SubtitleTrack? Track, ProblemHttpResult? Problem)> TrackAsync(
        Guid id, string key, string? title, PlaybackService playback, SubtitleService subtitles, CancellationToken ct)
    {
        try
        {
            var source = await playback.ForFileAsync(id, ct, TitleOf(title));
            var track = (await subtitles.ListAsync(source, ct)).FirstOrDefault(t => t.Key == key);
            return track is null
                ? (null, null, TypedResults.Problem(statusCode: StatusCodes.Status404NotFound, title: "No such subtitle track."))
                : (source, track, null);
        }
        catch (PlaybackException ex)
        {
            return (null, null, Problem(ex));
        }
    }

    /// <summary>Whether a track can be fetched; for an embedded one this starts its extraction (poll until ready).</summary>
    private static async Task<Results<Ok<SubtitleStatusResponse>, ProblemHttpResult>> SubtitleStatusAsync(
        Guid id, string key, string? title, PlaybackService playback, SubtitleService subtitles, CancellationToken ct)
    {
        var (source, track, problem) = await TrackAsync(id, key, title, playback, subtitles, ct);
        if (problem is not null) return problem;
        var status = subtitles.Status(source!, track!);
        return TypedResults.Ok(new SubtitleStatusResponse(status.State, status.Message));
    }

    /// <summary>The track's WebVTT; while extracting, the cues so far (header <c>X-Subtitle-Complete: false</c>).</summary>
    private static async Task<IResult> SubtitleVttAsync(
        Guid id, string key, string? title, HttpContext http, PlaybackService playback, SubtitleService subtitles, CancellationToken ct)
    {
        var (source, track, problem) = await TrackAsync(id, key, title, playback, subtitles, ct);
        if (problem is not null) return problem;
        if (!track!.IsText)
            return TypedResults.Problem(statusCode: StatusCodes.Status422UnprocessableEntity, title: "Picture subtitles are drawn into the video while it plays, not sent as text.");
        try
        {
            var (vtt, complete) = await subtitles.VttAsync(source!, track, ct);
            http.Response.Headers.CacheControl = "private, no-cache";
            http.Response.Headers["X-Subtitle-Complete"] = complete ? "true" : "false";
            return TypedResults.Text(vtt, "text/vtt; charset=utf-8");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status422UnprocessableEntity, title: ex.Message);
        }
    }

    /// <summary>
    /// A picture track's subtitles for the player to draw (<c>Pictures</c> on the track), from <paramref name="offset"/>
    /// on: PNGs placed on the frame they were authored for. An embedded track is read out of the video first (asking
    /// keeps that going); until <c>complete</c>, ask again from <c>next</c> (at once when the page had units, else in a
    /// few seconds).
    /// </summary>
    private static async Task<Results<Ok<PictureSubtitlePage>, ProblemHttpResult>> SubtitlePicturesAsync(
        Guid id, string key, long? offset, string? title, HttpContext http, PlaybackService playback, SubtitleService subtitles, CancellationToken ct)
    {
        var (source, track, problem) = await TrackAsync(id, key, title, playback, subtitles, ct);
        if (problem is not null) return problem;
        if (!SubtitleService.Drawable(source!, track!))
            return TypedResults.Problem(statusCode: StatusCodes.Status422UnprocessableEntity, title: "These subtitles aren't drawn by the player.");
        try
        {
            var page = await subtitles.PicturesAsync(source!, track!, Math.Max(0, offset ?? 0), ct);
            http.Response.Headers.CacheControl = "private, no-cache";
            return TypedResults.Ok(page);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status422UnprocessableEntity, title: ex.Message);
        }
    }

    // ---- Progress ----------------------------------------------------------------------------------

    /// <summary>
    /// Where the user is: under 2% no resume point, 2–90% resumable, from 90% (or the end) played with the resume point
    /// cleared. An episode whose end credits are known is played from where they start instead (the user's call,
    /// 2026-11-23). PlayCount goes up once per viewing: when crossing into played while not played yet or while resuming.
    /// </summary>
    private static async Task<Results<Ok<ProgressResponse>, NotFound, ProblemHttpResult>> ProgressAsync(
        ProgressRequest request, ClaimsPrincipal principal, StroopwafelCastDbContext db, CancellationToken ct)
    {
        var item = await db.Items.AsNoTracking().Where(i => i.Id == request.ItemId)
            .Select(i => new
            {
                i.Kind,
                i.RuntimeTicks,
                File = i.Files.Where(f => f.MissingSince == null).OrderByDescending(f => f.Size)
                    .Select(f => new { f.Id, f.DurationTicks }).FirstOrDefault(),
            })
            .FirstOrDefaultAsync(ct);
        if (item is null) return TypedResults.NotFound();
        if (item.Kind is not (ItemKind.Movie or ItemKind.Episode or ItemKind.Recording))
            return TypedResults.Problem(statusCode: StatusCodes.Status400BadRequest, title: "Only movies, episodes and recordings keep a resume point.");

        var duration = item.File?.DurationTicks ?? item.RuntimeTicks;
        var position = Math.Max(0, request.PositionTicks);
        if (duration is > 0) position = Math.Min(position, duration.Value);
        var ratio = duration is > 0 ? (double)position / duration.Value : 0;
        var credits = item.Kind == ItemKind.Episode && item.File is { } file
            ? (await SegmentService.ForFileAsync(db, file.Id, ct)).Credits
            : null;
        var played = request.Ended || (credits is { } c ? position >= (long)(c.Start * TimeSpan.TicksPerSecond) : ratio >= 0.9);
        long resume = played || (duration is > 0 && ratio < 0.02) ? 0 : position;

        var userId = principal.GetUserId();
        var now = DateTime.UtcNow;
        // A late report (an app that watched offline) is dated to when it was there, and changes nothing when the
        // watch state changed since: marked played or unplayed, or watched on another device.
        var at = UserDataWrites.HappenedAt(now, request.SecondsAgo);
        await UserDataWrites.SaveProgressAsync(db, userId, request.ItemId, played, resume, at, now, ct);

        var row = await db.UserItemData.AsNoTracking().FirstAsync(u => u.UserId == userId && u.ItemId == request.ItemId, ct);
        return TypedResults.Ok(new ProgressResponse(row.Played, row.PositionTicks > 0 ? row.PositionTicks : null,
            row.PositionTicks > 0 && duration is > 0 ? Math.Round((double)row.PositionTicks / duration.Value, 4) : null, row.PlayCount));
    }

    internal static string Seconds(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);
}
