using StroopwafelCast.Core.Scanning;
using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using StroopwafelCast.Core.Images;
using StroopwafelCast.Api.Auth;
using StroopwafelCast.Api.Infrastructure;
using StroopwafelCast.Core.Configuration;
using StroopwafelCast.Core.Data;
using StroopwafelCast.Core.Entities;
using StroopwafelCast.Core.LiveTv;
using StroopwafelCast.Core.LiveTv.Hls;
using StroopwafelCast.Core.LiveTv.Tuners;
using StroopwafelCast.Core.LiveTv.Tvheadend;
using StroopwafelCast.Core.LiveTv.Xtream;
using StroopwafelCast.Core.Playback;
using StroopwafelCast.Core.Radio;
using StroopwafelCast.Core.Recordings;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace StroopwafelCast.Api.Endpoints;

/// <summary>
/// Live TV: channels with what's on, the guide, playback info, and (admin) playlists, guides and channel settings.
/// The stream proxy is in <see cref="LiveTvProxyEndpoint"/>.
/// </summary>
public static class LiveTvEndpoints
{
    private static readonly TimeSpan MaxGuideSpan = TimeSpan.FromHours(26);

    public static void MapLiveTvEndpoints(this IEndpointRouteBuilder api)
    {
        var group = api.MapGroup("/livetv").WithTags("Live TV").RequireAuthorization();

        group.MapGet("/channels", async (ClaimsPrincipal principal, StroopwafelCastDbContext db, TimeProvider time, CancellationToken ct) =>
            await ChannelsAsync(db, Now(time), db.TvChannels.Where(c => !c.Hidden), principal.GetUserId(), ct));
        group.MapPut("/channels/{id:guid}/favorite", async Task<Results<NoContent, NotFound>> (
            Guid id, FavoriteRequest request, ClaimsPrincipal principal, StroopwafelCastDbContext db, CancellationToken ct) =>
        {
            if (!await db.TvChannels.AnyAsync(c => c.Id == id, ct)) return TypedResults.NotFound();
            var userId = principal.GetUserId();
            if (!request.Favorite)
                await db.UserChannelFavorites.Where(f => f.UserId == userId && f.ChannelId == id).ExecuteDeleteAsync(ct);
            else if (!await db.UserChannelFavorites.AnyAsync(f => f.UserId == userId && f.ChannelId == id, ct))
            {
                db.UserChannelFavorites.Add(new UserChannelFavorite { UserId = userId, ChannelId = id });
                await db.SaveChangesAsync(ct);
            }
            return TypedResults.NoContent();
        });

        group.MapGet("/guide", Guide);
        group.MapGet("/programmes/{id:long}", Programme);
        group.MapGet("/programmes/{id:long}/image", ProgrammeImage);
        group.MapGet("/channels/{id:guid}/play", Play);
        // Ad breaks of a playlist channel being watched (wall clock), so the player can say "Ad break" over the filler.
        group.MapGet("/channels/{id:guid}/breaks", (Guid id, LiveStreamHub hub) => hub.AdBreaks(id).ToList()).RequireChannelAccess();
        // The signal of a TV-stick channel being watched (the player's bars), and whether a converted channel has subtitles.
        group.MapGet("/channels/{id:guid}/signal", (Guid id, TunerHub tuners, PlaylistHub playlists) =>
            new LiveSignalResponse(tuners.SignalOf(id), tuners.HasSubtitles(id) || playlists.HasSubtitles(id))).RequireChannelAccess();
        // The player left (changed channel, closed it): a conversion, a tuner or a playlist connection is free at once.
        group.MapPost("/channels/{id:guid}/leave", (Guid id, string? viewer, HttpContext http, TunerHub tuners, PlaylistHub playlists) =>
        {
            var who = LiveTvProxyEndpoint.Viewer(http, viewer);
            tuners.Leave(id, who);
            playlists.Leave(id, who);
            return TypedResults.NoContent();
        });

        var admin = group.MapGroup("").RequireAuthorization(Policies.Admin);
        admin.MapGet("/sources", Sources);
        admin.MapPost("/playlists", CreatePlaylist);
        admin.MapPut("/playlists/{id:guid}", UpdatePlaylist);
        admin.MapDelete("/playlists/{id:guid}", DeletePlaylist);
        admin.MapPost("/playlists/{id:guid}/refresh", async Task<Results<Accepted, NotFound>> (Guid id, StroopwafelCastDbContext db, LiveTvQueue queue, CancellationToken ct) =>
        {
            if (!await db.M3uSources.AnyAsync(s => s.Id == id, ct)) return TypedResults.NotFound();
            queue.Enqueue(new LiveTvJob(LiveTvJobKind.RefreshPlaylist, id));
            return TypedResults.Accepted((string?)null);
        });
        admin.MapPost("/guides", CreateGuide);
        admin.MapPut("/guides/{id:guid}", UpdateGuide);
        admin.MapDelete("/guides/{id:guid}", DeleteGuide);
        admin.MapPost("/guides/{id:guid}/refresh", async Task<Results<Accepted, NotFound>> (Guid id, StroopwafelCastDbContext db, LiveTvQueue queue, TunerQueue tuners, CancellationToken ct) =>
        {
            var guide = await db.EpgSources.AsNoTracking().Where(s => s.Id == id).Select(s => new { s.Kind, s.TunerSourceId }).FirstOrDefaultAsync(ct);
            if (guide is null) return TypedResults.NotFound();
            // A guide from the air is fetched by a tuner (a grab), not downloaded.
            if (guide is { Kind: EpgSourceKind.OverTheAir, TunerSourceId: { } tuner }) tuners.Enqueue(new TunerJob(TunerJobKind.Grab, tuner));
            else queue.Enqueue(new LiveTvJob(LiveTvJobKind.RefreshGuide, id));
            return TypedResults.Accepted((string?)null);
        });
        admin.MapPost("/check-source", CheckSource);
        admin.MapGet("/admin/channels", AdminChannels);
        admin.MapPut("/channels/{id:guid}", UpdateChannel);
        admin.MapPut("/channels/{id:guid}/logo", SetLogo).ExcludeFromDescription();
        admin.MapDelete("/channels/{id:guid}/logo", RemoveLogo);
        admin.MapPost("/channels/restore", async (StroopwafelCastDbContext db, LiveTvQueue queue, CancellationToken ct) =>
        {
            var restored = await db.TvChannels.Where(c => c.Hidden && c.TunerSourceId == null).ExecuteUpdateAsync(s => s.SetProperty(c => c.Hidden, false), ct);
            if (restored > 0) queue.Enqueue(new LiveTvJob(LiveTvJobKind.Remap)); // they claim their numbers again
            return TypedResults.NoContent();
        });
        admin.MapPost("/channels/{id:guid}/move", MoveChannel);
        admin.MapDelete("/channels/order", async (StroopwafelCastDbContext db, CancellationToken ct) =>
        {
            await db.TvChannels.Where(c => c.DisplayOrder != null).ExecuteUpdateAsync(s => s.SetProperty(c => c.DisplayOrder, (int?)null), ct);
            return TypedResults.NoContent();
        });
        admin.MapGet("/guide-channels", GuideChannelOptions);
        admin.MapGet("/streams", (LiveStreamHub hub, TunerHub tuners, PlaylistHub playlists) => hub.Streams()
            .Select(s => new ActiveStream(s.ChannelId, s.ChannelName, s.StartedAt, s.Viewers, s.DownloadedBytes, s.ServedBytes, ChannelSource.Playlist, null, false,
                false))
            .Concat(playlists.Streams().Select(s => new ActiveStream(s.ChannelId, s.ChannelName, s.Status.StartedAt, s.Status.Viewers, s.Status.BytesIn,
                s.Status.BytesOut, ChannelSource.Playlist, s.Status.Summary, s.Status.InputLost, s.Recording)))
            .Concat(tuners.Streams().Select(s => new ActiveStream(s.ChannelId, s.ChannelName, s.StartedAt, s.Viewers, s.BytesIn, s.BytesOut,
                ChannelSource.Tuner, s.Summary, s.SignalLost, s.Recording)))
            .ToList());
        admin.MapTunerEndpoints();
    }

    private static DateTime Now(TimeProvider time) => time.GetUtcNow().UtcDateTime;

    // ---- Watching ----------------------------------------------------------------------------------------------------

    /// <summary>The admin's order (drag and drop), then channel numbers; channels added since the last move come last.</summary>
    private static IOrderedQueryable<TvChannel> InOrder(IQueryable<TvChannel> channels) =>
        channels.OrderBy(c => c.DisplayOrder == null).ThenBy(c => c.DisplayOrder)
            .ThenBy(c => c.SortNumber).ThenBy(c => c.Position).ThenBy(c => c.M3uSourceId);

    /// <summary>Channels in order with what's on now and next and whether this user starred them, in one query.</summary>
    private static async Task<List<LiveChannel>> ChannelsAsync(StroopwafelCastDbContext db, DateTime now, IQueryable<TvChannel> channels, Guid userId,
        CancellationToken ct)
    {
        var rows = await InOrder(channels.AsNoTracking())
            .Select(c => new
            {
                c.Id, c.Number, c.Name, c.Group, c.LogoImageId, c.LogoImageHash, Kind = c.SniffedKind ?? c.Kind, c.XmltvId, Tuner = c.TunerSourceId != null,
                Favorite = db.UserChannelFavorites.Any(f => f.UserId == userId && f.ChannelId == c.Id),
                Now = db.Programmes
                    .Where(p => p.EpgSourceId == c.EpgSourceId && p.XmltvId == c.XmltvId && p.StartUtc <= now && p.EndUtc > now)
                    .OrderByDescending(p => p.StartUtc)
                    .Select(p => new { p.Id, p.Title, p.SubTitle, p.StartUtc, p.EndUtc, p.Season, p.Episode, HasImage = p.IconUrl != null })
                    .FirstOrDefault(),
                Next = db.Programmes
                    .Where(p => p.EpgSourceId == c.EpgSourceId && p.XmltvId == c.XmltvId && p.StartUtc > now)
                    .OrderBy(p => p.StartUtc)
                    .Select(p => new { p.Id, p.Title, p.SubTitle, p.StartUtc, p.EndUtc, p.Season, p.Episode, HasImage = p.IconUrl != null })
                    .FirstOrDefault(),
            })
            .ToListAsync(ct);
        var marks = await RecordingMarksAsync(db, now, now + TimeSpan.FromDays(1), userId, ct);
        var series = await SeriesMarksAsync(db, userId, ct);
        var recording = (await db.Recordings.AsNoTracking().Where(r => r.Status == RecordingStatus.Recording && r.ChannelId != null)
            .Select(r => r.ChannelId!.Value).Distinct().ToListAsync(ct)).ToHashSet();
        return rows.Select(r => new LiveChannel(
            r.Id, r.Number, r.Name, r.Group, ItemQueries.Ref(r.LogoImageId, r.LogoImageHash), r.XmltvId != null, r.Kind,
            r.Now is { } n
                ? new ProgrammeSummary(n.Id, n.Title, n.SubTitle, n.StartUtc, n.EndUtc, n.Season, n.Episode, n.HasImage, Mark(marks, r.Id, n.StartUtc, n.Title),
                    series.Of(r.Id, n.Title))
                : null,
            r.Next is { } x
                ? new ProgrammeSummary(x.Id, x.Title, x.SubTitle, x.StartUtc, x.EndUtc, x.Season, x.Episode, x.HasImage, Mark(marks, r.Id, x.StartUtc, x.Title),
                    series.Of(r.Id, x.Title))
                : null,
            r.Tuner ? ChannelSource.Tuner : ChannelSource.Playlist, r.Favorite, recording.Contains(r.Id))).ToList();
    }

    private sealed record MarkRow(Guid Id, string TitleKey, RecordingStatus Status, Guid? RuleId, bool Mine);

    /// <summary>Recordings waiting or recording now that overlap the span, by channel and programme start.</summary>
    private static async Task<Dictionary<(Guid, DateTime), MarkRow>> RecordingMarksAsync(StroopwafelCastDbContext db, DateTime from, DateTime to, Guid userId,
        CancellationToken ct)
    {
        var rows = await db.Recordings.AsNoTracking()
            .Where(r => r.ChannelId != null && (r.Status == RecordingStatus.Scheduled || r.Status == RecordingStatus.Recording)
                        && r.ProgrammeEndUtc > from && r.ProgrammeStartUtc < to)
            .Select(r => new { ChannelId = r.ChannelId!.Value, r.ProgrammeStartUtc, r.Id, r.TitleKey, r.Status, r.RuleId, Mine = r.CreatedByUserId == userId })
            .ToListAsync(ct);
        return rows.GroupBy(r => (r.ChannelId, r.ProgrammeStartUtc))
            .ToDictionary(g => g.Key, g => g.Select(r => new MarkRow(r.Id, r.TitleKey, r.Status, r.RuleId, r.Mine)).First());
    }

    /// <summary>The series rules, to tell which programmes of the guide one records (by title, on its channel or any).</summary>
    private sealed class SeriesMarks(List<(Guid Id, string TitleKey, bool AnyChannel, Guid? ChannelId, bool Mine)> rules)
    {
        private readonly Dictionary<string, string> _keys = [];

        public ProgrammeSeries? Of(Guid channelId, string title)
        {
            if (rules.Count == 0) return null;
            if (!_keys.TryGetValue(title, out var key)) _keys[title] = key = RecordingRules.TitleKey(title);
            foreach (var r in rules)
                if (r.TitleKey == key && (r.AnyChannel || r.ChannelId == channelId))
                    return new ProgrammeSeries(r.Id, r.Mine);
            return null;
        }
    }

    private static async Task<SeriesMarks> SeriesMarksAsync(StroopwafelCastDbContext db, Guid userId, CancellationToken ct)
    {
        var rules = await db.RecordingRules.AsNoTracking()
            .Select(r => new { r.Id, r.TitleKey, r.AnyChannel, r.ChannelId, Mine = r.CreatedByUserId == userId }).ToListAsync(ct);
        return new SeriesMarks(rules.Select(r => (r.Id, r.TitleKey, r.AnyChannel, r.ChannelId, r.Mine)).ToList());
    }

    private static ProgrammeRecording? Mark(Dictionary<(Guid, DateTime), MarkRow> marks, Guid channelId, DateTime start, string title) =>
        marks.TryGetValue((channelId, start), out var m) && m.TitleKey == RecordingRules.TitleKey(title)
            ? new ProgrammeRecording(m.Id, m.Status, m.RuleId, m.Mine)
            : null;

    private static async Task<Results<Ok<GuideResponse>, ValidationProblem>> Guide(
        DateTime from, DateTime to, ClaimsPrincipal principal, StroopwafelCastDbContext db, TimeProvider time, CancellationToken ct)
    {
        from = DateTime.SpecifyKind(from.ToUniversalTime(), DateTimeKind.Utc);
        to = DateTime.SpecifyKind(to.ToUniversalTime(), DateTimeKind.Utc);
        if (to <= from) return Invalid("to", "The end must be after the start.");
        if (to - from > MaxGuideSpan) return Invalid("to", "At most 26 hours at a time.");

        var visible = db.TvChannels.Where(c => !c.Hidden);
        var channels = await ChannelsAsync(db, Now(time), visible, principal.GetUserId(), ct);
        var programmes = await visible.AsNoTracking()
            .Join(db.Programmes, c => new { S = c.EpgSourceId, X = c.XmltvId }, p => new { S = (Guid?)p.EpgSourceId, X = (string?)p.XmltvId },
                (c, p) => new { p.Id, ChannelId = c.Id, p.StartUtc, p.EndUtc, p.Title, p.SubTitle, p.Season, p.Episode, p.CategoriesJson, p.IsLive, p.IsNew })
            .Where(p => p.EndUtc > from && p.StartUtc < to)
            .OrderBy(p => p.StartUtc)
            .ToListAsync(ct);
        var coverage = await db.EpgSources.AsNoTracking()
            .Where(s => db.TvChannels.Any(c => !c.Hidden && c.EpgSourceId == s.Id))
            .Select(s => new { s.CoverageStartUtc, s.CoverageEndUtc })
            .ToListAsync(ct);
        var marks = await RecordingMarksAsync(db, from, to, principal.GetUserId(), ct);
        var series = await SeriesMarksAsync(db, principal.GetUserId(), ct);
        return TypedResults.Ok(new GuideResponse(
            channels,
            programmes.Select(p => new GuideProgramme(p.Id, p.ChannelId, p.StartUtc, p.EndUtc, p.Title, p.SubTitle, p.Season, p.Episode,
                Categories(p.CategoriesJson), p.IsLive, p.IsNew, Mark(marks, p.ChannelId, p.StartUtc, p.Title), series.Of(p.ChannelId, p.Title))).ToList(),
            coverage.Min(c => c.CoverageStartUtc), coverage.Max(c => c.CoverageEndUtc)));
    }

    private static async Task<Results<Ok<ProgrammeDetail>, NotFound>> Programme(long id, StroopwafelCastDbContext db, CancellationToken ct)
    {
        var p = await db.Programmes.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        return p is null
            ? TypedResults.NotFound()
            : TypedResults.Ok(new ProgrammeDetail(p.Id, p.Title, p.SubTitle, p.Description, p.StartUtc, p.EndUtc, p.Season, p.Episode, p.Year,
                Categories(p.CategoriesJson), p.IconUrl != null, p.IsLive, p.IsNew, p.IsRepeat));
    }

    /// <summary>The guide's picture for a programme, cached and resized here (the browser never contacts the guide's image host).</summary>
    private static async Task<Results<SharedFileResult, NotFound>> ProgrammeImage(
        long id, int? w, StroopwafelCastDbContext db, ImageStore images, HttpContext http, CancellationToken ct)
    {
        var url = await db.Programmes.AsNoTracking().Where(p => p.Id == id).Select(p => p.IconUrl).FirstOrDefaultAsync(ct);
        if (url is null || LiveTvHttp.AsUrl(url) is null) return TypedResults.NotFound();
        if (await images.GetProgrammeImageAsync(url, w, ct) is not ImageLookup.Found found) return TypedResults.NotFound();
        http.Response.Headers.CacheControl = "private, max-age=86400"; // programme ids are never reused
        return new SharedFileResult(found.Path, "image/webp");
    }

    /// <param name="viewer">The player's id: tells this player apart from others on the same device and network.</param>
    /// <param name="convert">The browser couldn't decode the channel as it is: it plays converted from now on.</param>
    private static async Task<Results<Ok<LivePlayInfo>, NotFound, ProblemHttpResult>> Play(
        Guid id, string? viewer, bool? convert, ClaimsPrincipal principal, StroopwafelCastDbContext db, LiveProxyTokens tokens, TunerHub tuners,
        PlaylistHub playlists, ISecretProtector secrets, HttpContext http, TimeProvider time, CancellationToken ct)
    {
        var resolved = await ChannelResolver.ResolveAsync(db, secrets, id, includeHidden: false, convert == true, ct);
        if (resolved is ResolvedChannel.Missing) return TypedResults.NotFound();
        if (resolved is ResolvedChannel.Conflict conflict) return TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: conflict.Title);
        var channel = (await ChannelsAsync(db, Now(time), db.TvChannels.Where(c => c.Id == id), principal.GetUserId(), ct)).Single();
        var player = LiveTvProxyEndpoint.Viewer(http, viewer);
        var playerQuery = LiveTvProxyEndpoint.IsPlayerId(viewer) ? $"?viewer={viewer}" : "";
        if (resolved is ResolvedChannel.Tuner tuner)
        {
            // A tuner channel: started (or joined) here, so the player gets a reason when it can't play.
            try
            {
                await tuners.StartOrJoinAsync(tuner.Channel, player, ct);
            }
            catch (Exception ex) when (PlayProblem(ex) is { } problem)
            {
                return problem;
            }
            return TypedResults.Ok(new LivePlayInfo(channel, tokens.UrlFor(id, new Uri($"tuner://{id:N}/{EntryOf(tuners.Get(id))}")) + playerQuery, true,
                tuners.HasSubtitles(id)));
        }
        if (resolved is not ResolvedChannel.Playlist playlist) return TypedResults.Ok(new LivePlayInfo(channel, null, false, false));

        if (convert == true && playlist.Kind == ChannelKind.Hls && !playlist.Converted)
        {
            // A browser couldn't decode it as it is: converted for everyone from now on (the admin can undo it).
            await db.TvChannels.Where(c => c.Id == id && c.StreamUrl == playlist.StoredLink)
                .ExecuteUpdateAsync(u => u.SetProperty(c => c.Convert, true), ct);
        }
        bool converted;
        try
        {
            converted = await playlists.PlayAsync(playlist.Channel, player, ct);
        }
        catch (Exception ex) when (PlayProblem(ex) is { } problem)
        {
            return problem;
        }
        if (converted)
            return TypedResults.Ok(new LivePlayInfo(channel, tokens.UrlFor(id, new Uri($"live://{id:N}/{EntryOf(playlists.Get(id))}")) + playerQuery, true,
                playlists.HasSubtitles(id)));
        // Always the proxy: browsers never see a stream's own URL, and viewers of a channel share one upstream stream.
        var url = Uri.TryCreate(playlist.Channel.StreamUrl, UriKind.Absolute, out var upstream) ? tokens.UrlFor(id, upstream) : null;
        return TypedResults.Ok(new LivePlayInfo(channel, url, false, false));
    }

    /// <summary>What a player opens: the master playlist when the channel has teletext (it names the subtitle track), else the stream itself.</summary>
    private static string EntryOf(LiveConversion? stream) => stream is { HasTeletext: true } ? LiveSubtitles.MasterName : LiveTranscode.PlaylistName;

    /// <summary>Why a channel can't play, as a problem whose title the player shows.</summary>
    private static ProblemHttpResult? PlayProblem(Exception ex) => ex switch
    {
        TunerBusyException or RemuxException { Busy: true } or SourceBusyException =>
            TypedResults.Problem(statusCode: StatusCodes.Status503ServiceUnavailable, title: ex.Message),
        NoSignalException or StreamUnreachableException => TypedResults.Problem(statusCode: StatusCodes.Status502BadGateway, title: ex.Message),
        ChannelUnavailableException => TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: ex.Message),
        TunerException => TypedResults.Problem(statusCode: StatusCodes.Status503ServiceUnavailable, title: ex.Message),
        _ => null,
    };

    private static IReadOnlyList<string> Categories(string? json)
    {
        if (string.IsNullOrEmpty(json)) return [];
        try
        {
            return JsonSerializer.Deserialize<List<string>>(json) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    // ---- Sources (admin) ----------------------------------------------------------------------------------------------

    private static async Task<LiveTvSourcesResponse> Sources(
        StroopwafelCastDbContext db, LiveTvQueue queue, TunerPool pool, TunerQueue tunerQueue, TunerHub hub, CancellationToken ct)
    {
        var playlists = await db.M3uSources.AsNoTracking().Where(s => s.Purpose == SourcePurpose.Tv).OrderBy(s => s.CreatedAt).ToListAsync(ct);
        var guides = await db.EpgSources.AsNoTracking().OrderBy(s => s.SortOrder).ThenBy(s => s.CreatedAt).ToListAsync(ct);
        var added = guides.Select(g => g.Location.Trim()).ToHashSet(StringComparer.Ordinal);
        var suggested = playlists.SelectMany(p => GuideUrls(p.GuideUrlsJson)).Where(u => !added.Contains(u)).Distinct(StringComparer.Ordinal).ToList();
        var responses = playlists.Select(p => ToResponse(p, queue)).ToList();
        var guideResponses = guides.Select(g => g is { Kind: EpgSourceKind.OverTheAir, TunerSourceId: { } tuner }
            ? ToResponse(g, queue) with { Refreshing = tunerQueue.IsGrabbing(tuner) || queue.IsBusy(tuner) }
            : ToResponse(g, queue)).ToList();
        var tuners = await TunerEndpoints.ResponsesAsync(db, pool, tunerQueue, hub, ct);
        return new LiveTvSourcesResponse(responses, guideResponses, suggested,
            responses.Any(p => p.Refreshing) || guideResponses.Any(g => g.Refreshing) || tuners.Any(t => t.Scanning), tuners);
    }

    public static PlaylistResponse ToResponse(M3uSource s, LiveTvQueue queue)
    {
        var groups = PlaylistGroups.Read(s.GroupsJson);
        var included = PlaylistGroups.Names(s.IncludedGroupsJson);
        var known = PlaylistGroups.Names(s.KnownGroupsJson);
        return new PlaylistResponse(
            s.Id, s.Name, s.Location, s.UserAgent, s.Referrer, s.RefreshHours, s.CreatedAt, s.LastAttemptAt, s.LastRefreshAt,
            s.LastError, s.ChannelCount, s.Purpose == SourcePurpose.Tv ? GuideUrls(s.GuideUrlsJson) : [], queue.IsBusy(s.Id), s.Purpose, s.MaxStreams,
            s.Kind, s.Username, s.ProtectedPassword is not null, s.PreferTs,
            s.Kind == PlaylistKind.Xtream ? AccountResponse(XtreamSources.Account(s.AccountJson)) : null,
            groups, included?.ToList(),
            included is null || known is null ? [] : groups.Select(g => g.Name).Where(g => !known.Contains(g) && !included.Contains(g)).ToList(),
            s.Kind == PlaylistKind.Tvheadend ? ServerResponse(TvheadendSources.Server(s.AccountJson)) : null);
    }

    private static TvheadendServerResponse? ServerResponse(TvheadendServer? s) => s is null ? null : new TvheadendServerResponse(s.Name, s.Version, s.CheckedAt);

    private static XtreamAccountResponse? AccountResponse(XtreamAccount? a) =>
        a is null ? null : new XtreamAccountResponse(a.Status, a.ExpiresAt, a.MaxConnections, a.ActiveConnections, a.CheckedAt);

    private static GuideSourceResponse ToResponse(EpgSource s, LiveTvQueue queue) => new(
        s.Id, s.Name, s.Location, s.RefreshHours, s.SortOrder, s.CreatedAt, s.LastAttemptAt, s.LastRefreshAt, s.LastError,
        s.ChannelCount, s.ProgrammeCount, s.CoverageStartUtc, s.CoverageEndUtc, queue.IsBusy(s.Id), s.Kind, s.M3uSourceId);

    private static IReadOnlyList<string> GuideUrls(string? json)
    {
        if (string.IsNullOrEmpty(json)) return [];
        try
        {
            return JsonSerializer.Deserialize<List<string>>(json) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static async Task<Results<Created<PlaylistResponse>, ValidationProblem>> CreatePlaylist(
        PlaylistRequest request, StroopwafelCastDbContext db, LiveTvQueue queue, ISecretProtector secrets, IOptions<StroopwafelCastOptions> options,
        TvheadendImageLogins logos, CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        var source = new M3uSource
        {
            Name = "", Location = "", RefreshHours = options.Value.LiveTv.DefaultPlaylistHours, Purpose = request.Purpose ?? SourcePurpose.Tv,
            Kind = request.Kind ?? PlaylistKind.M3u,
        };
        if (source is { Kind: PlaylistKind.Xtream, Purpose: SourcePurpose.Radio }) errors["kind"] = ["An Xtream account is added in Live TV."];
        if (source is { Kind: PlaylistKind.Tvheadend, Purpose: SourcePurpose.Radio }) errors["kind"] = ["A tvheadend server is added in Live TV."];
        ApplyPlaylist(request, source, secrets, errors);
        if (errors.Count > 0) return TypedResults.ValidationProblem(errors);
        source.AtHome = await SourceHome.LookAsync(source.Location, ct);
        db.M3uSources.Add(source);
        await db.SaveChangesAsync(ct);
        logos.Invalidate();
        queue.Enqueue(new LiveTvJob(LiveTvJobKind.RefreshPlaylist, source.Id));
        return TypedResults.Created($"/api/livetv/playlists/{source.Id}", ToResponse(source, queue));
    }

    private static async Task<Results<Ok<PlaylistResponse>, NotFound, ValidationProblem>> UpdatePlaylist(
        Guid id, PlaylistRequest request, StroopwafelCastDbContext db, LiveTvQueue queue, ISecretProtector secrets, TvheadendImageLogins logos,
        CancellationToken ct)
    {
        var source = await db.M3uSources.FirstOrDefaultAsync(s => s.Id == id, ct);
        if (source is null) return TypedResults.NotFound();
        var before = (source.Location, source.UserAgent, source.Referrer, source.Username, source.ProtectedPassword, source.PreferTs, source.IncludedGroupsJson, source.AtHome);
        var errors = new Dictionary<string, string[]>();
        if (request.Purpose is { } purpose && purpose != source.Purpose)
            errors["purpose"] = ["A playlist can't move between Live TV and Radio; add it again there."];
        if (request.Kind is { } kind && kind != source.Kind)
            errors["kind"] = ["A source can't change between a playlist, an Xtream account and a tvheadend server; add it again."];
        ApplyPlaylist(request, source, secrets, errors);
        if (errors.Count > 0) return TypedResults.ValidationProblem(errors);
        source.AtHome = await SourceHome.LookAsync(source.Location, ct) ?? (source.Location == before.Location ? source.AtHome : null);
        // An Xtream account's or tvheadend server's own guide is named after it.
        var guideName = LiveTvRefresher.OwnedGuideName(source);
        await db.EpgSources.Where(g => g.M3uSourceId == id).ExecuteUpdateAsync(u => u.SetProperty(g => g.Name, guideName), ct);
        await db.SaveChangesAsync(ct);
        logos.Invalidate();
        if (before != (source.Location, source.UserAgent, source.Referrer, source.Username, source.ProtectedPassword, source.PreferTs, source.IncludedGroupsJson, source.AtHome))
            queue.Enqueue(new LiveTvJob(LiveTvJobKind.RefreshPlaylist, source.Id));
        return TypedResults.Ok(ToResponse(source, queue));
    }

    private static void ApplyPlaylist(PlaylistRequest request, M3uSource source, ISecretProtector secrets, Dictionary<string, string[]> errors)
    {
        source.Name = ValidateName(request.Name, errors);
        if (source.Kind == PlaylistKind.Xtream)
        {
            if (XtreamClient.Server(request.Location ?? "") is { } server) source.Location = server.AbsoluteUri;
            else errors["location"] = ["Enter the server's address, like http://provider.example:8080."];
            var username = request.Username?.Trim() ?? "";
            if (username.Length == 0) errors["username"] = ["Enter the username."];
            else if (username.Length > 256) errors["username"] = ["At most 256 characters."];
            else source.Username = username;
            if (!string.IsNullOrEmpty(request.Password)) source.ProtectedPassword = secrets.Protect(request.Password);
            else if (source.ProtectedPassword is null) errors["password"] = ["Enter the password."];
            source.PreferTs = request.PreferTs ?? false;
        }
        else if (source.Kind == PlaylistKind.Tvheadend)
        {
            if (TvheadendClient.Server(request.Location ?? "") is { } server) source.Location = server.AbsoluteUri;
            else errors["location"] = ["Enter the server's address, like http://tvheadend.example:9981."];
            // No user name: tvheadend lets anyone in (its default access entry); a user name keeps its stored password.
            var username = request.Username?.Trim() ?? "";
            if (username.Length > 256) errors["username"] = ["At most 256 characters."];
            else if (username.Length == 0)
            {
                source.Username = null;
                source.ProtectedPassword = null;
            }
            else
            {
                if (!string.IsNullOrEmpty(request.Password)) source.ProtectedPassword = secrets.Protect(request.Password);
                else if (source.ProtectedPassword is null || source.Username != username) errors["password"] = ["Enter the password."];
                source.Username = username;
            }
        }
        else source.Location = ValidateLocation(request.Location, errors);
        source.UserAgent = Optional(request.UserAgent, 512, "userAgent", errors);
        source.Referrer = source.Kind is PlaylistKind.Xtream or PlaylistKind.Tvheadend ? null : Optional(request.Referrer, 2048, "referrer", errors);
        // The groups to import (null: all). The groups there are now are the ones the admin saw: any other is new, and stays out.
        var included = request.IncludedGroups?.Select(g => g.Trim()).Distinct(StringComparer.Ordinal).ToList();
        if (included is { Count: 0 }) errors["includedGroups"] = ["Pick at least one group."];
        else if (PlaylistGroups.Write(included) != source.IncludedGroupsJson)
        {
            source.IncludedGroupsJson = PlaylistGroups.Write(included);
            source.KnownGroupsJson = included is null || source.GroupsJson is null ? null
                : PlaylistGroups.Write(PlaylistGroups.Read(source.GroupsJson).Select(g => g.Name));
        }
        if (request.RefreshHours is { } hours)
        {
            if (hours is < 1 or > 168) errors["refreshHours"] = ["Between 1 and 168 hours."];
            else source.RefreshHours = hours;
        }
        if (request.MaxStreams is > 1000) errors["maxStreams"] = ["At most 1000."];
        else if (request.MaxStreams is < 0) errors["maxStreams"] = ["Leave it empty for no limit."];
        else source.MaxStreams = request.MaxStreams is > 0 ? request.MaxStreams : null;
    }

    private static async Task<Results<NoContent, NotFound>> DeletePlaylist(
        Guid id, StroopwafelCastDbContext db, LiveTvQueue queue, RadioHub radio, PlaylistHub playlists, LiveTvRefresher refresher,
        TvheadendImageLogins logos, CancellationToken ct)
    {
        await queue.CancelAsync(id); // a running refresh mustn't write channels for a playlist that's gone
        await radio.StopAsync(await db.RadioStations.Where(r => r.M3uSourceId == id).Select(r => r.Id).ToListAsync(ct), "its playlist was removed");
        await playlists.StopAsync(await db.TvChannels.Where(c => c.M3uSourceId == id).Select(c => c.Id).ToListAsync(ct), "its playlist was removed");
        var guides = await db.EpgSources.Where(g => g.M3uSourceId == id).Select(g => g.Id).ToListAsync(ct);
        foreach (var guide in guides) await queue.CancelAsync(guide);
        // Channels, their logo rows and an Xtream account's or tvheadend server's guide go with it through database cascades.
        var deleted = await db.M3uSources.Where(s => s.Id == id).ExecuteDeleteAsync(ct);
        if (deleted == 0) return TypedResults.NotFound();
        logos.Invalidate();
        foreach (var guide in guides) refresher.DeleteGuideFile(guide);
        queue.Enqueue(new LiveTvJob(LiveTvJobKind.Remap)); // numbers its channels held are free; other channels may have used its guide
        return TypedResults.NoContent();
    }

    private static async Task<Results<Created<GuideSourceResponse>, ValidationProblem>> CreateGuide(
        GuideSourceRequest request, StroopwafelCastDbContext db, LiveTvQueue queue, IOptions<StroopwafelCastOptions> options, CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        var next = await db.EpgSources.Select(s => (int?)s.SortOrder).MaxAsync(ct) is { } max ? max + 1 : 0;
        var source = new EpgSource { Name = "", Location = "", RefreshHours = options.Value.LiveTv.DefaultGuideHours, SortOrder = next };
        ApplyGuide(request, source, errors);
        if (errors.Count == 0 && await db.EpgSources.AnyAsync(s => s.Location == source.Location, ct))
            errors["location"] = ["That guide is already added."];
        if (errors.Count > 0) return TypedResults.ValidationProblem(errors);
        source.AtHome = await SourceHome.LookAsync(source.Location, ct);
        db.EpgSources.Add(source);
        await db.SaveChangesAsync(ct);
        queue.Enqueue(new LiveTvJob(LiveTvJobKind.RefreshGuide, source.Id));
        return TypedResults.Created($"/api/livetv/guides/{source.Id}", ToResponse(source, queue));
    }

    private static async Task<Results<Ok<GuideSourceResponse>, NotFound, ValidationProblem, ProblemHttpResult>> UpdateGuide(
        Guid id, GuideSourceRequest request, StroopwafelCastDbContext db, LiveTvQueue queue, CancellationToken ct)
    {
        var source = await db.EpgSources.FirstOrDefaultAsync(s => s.Id == id, ct);
        if (source is null) return TypedResults.NotFound();
        if (source.Kind == EpgSourceKind.OverTheAir) return TunerGuide();
        if (source.M3uSourceId is { } owner) return await OwnedGuideAsync(db, owner, ct);
        var (location, order, home) = (source.Location, source.SortOrder, source.AtHome);
        var errors = new Dictionary<string, string[]>();
        ApplyGuide(request, source, errors);
        if (errors.Count > 0) return TypedResults.ValidationProblem(errors);
        source.AtHome = await SourceHome.LookAsync(source.Location, ct) ?? (source.Location == location ? home : null);
        await db.SaveChangesAsync(ct);
        if (location != source.Location || home != source.AtHome) queue.Enqueue(new LiveTvJob(LiveTvJobKind.RefreshGuide, source.Id));
        else if (order != source.SortOrder) queue.Enqueue(new LiveTvJob(LiveTvJobKind.Remap));
        return TypedResults.Ok(ToResponse(source, queue));
    }

    private static void ApplyGuide(GuideSourceRequest request, EpgSource source, Dictionary<string, string[]> errors)
    {
        source.Name = ValidateName(request.Name, errors);
        source.Location = ValidateLocation(request.Location, errors);
        if (request.RefreshHours is { } hours)
        {
            if (hours is < 1 or > 168) errors["refreshHours"] = ["Between 1 and 168 hours."];
            else source.RefreshHours = hours;
        }
        if (request.SortOrder is { } order) source.SortOrder = order;
    }

    private static async Task<Results<NoContent, NotFound, ProblemHttpResult>> DeleteGuide(
        Guid id, StroopwafelCastDbContext db, LiveTvQueue queue, LiveTvRefresher refresher, CancellationToken ct)
    {
        if (await db.EpgSources.AnyAsync(s => s.Id == id && s.Kind == EpgSourceKind.OverTheAir, ct)) return TunerGuide();
        if (await db.EpgSources.Where(s => s.Id == id).Select(s => s.M3uSourceId).FirstOrDefaultAsync(ct) is { } owner)
            return await OwnedGuideAsync(db, owner, ct);
        await queue.CancelAsync(id);
        // Channels the admin pinned to this guide go back to automatic; the mapping columns are nulled by the FK.
        await db.TvChannels.Where(c => c.OverrideEpgSourceId == id).ExecuteUpdateAsync(u => u
            .SetProperty(c => c.GuideOverride, GuideOverride.Auto)
            .SetProperty(c => c.OverrideXmltvId, (string?)null), ct);
        var deleted = await db.EpgSources.Where(s => s.Id == id).ExecuteDeleteAsync(ct);
        if (deleted == 0) return TypedResults.NotFound();
        refresher.DeleteGuideFile(id);
        queue.Enqueue(new LiveTvJob(LiveTvJobKind.Remap)); // another guide may have those channels
        return TypedResults.NoContent();
    }

    private static ProblemHttpResult TunerGuide() => TypedResults.Problem(statusCode: StatusCodes.Status409Conflict,
        title: "This guide comes from a TV tuner; it goes when the tuner is removed.");

    private static async Task<ProblemHttpResult> OwnedGuideAsync(StroopwafelCastDbContext db, Guid owner, CancellationToken ct) =>
        TypedResults.Problem(statusCode: StatusCodes.Status409Conflict,
            title: await db.M3uSources.AnyAsync(s => s.Id == owner && s.Kind == PlaylistKind.Tvheadend, ct)
                ? "This guide comes with its tvheadend server; it goes when the server is removed."
                : "This guide comes with its Xtream account; it goes when the account is removed.");

    private static async Task<CheckSourceResponse> CheckSource(
        CheckSourceRequest request, LiveTvRefresher refresher, StroopwafelCastDbContext db, ISecretProtector secrets, CancellationToken ct)
    {
        SourceCheck check;
        if (request.Kind == LiveSourceKind.Xtream)
        {
            if (XtreamClient.Server(request.Location ?? "") is not { } server)
                return new CheckSourceResponse(false, "Enter the server's address, like http://provider.example:8080.", 0, [], [], null);
            var password = request.Password;
            if (string.IsNullOrEmpty(password) && request.SourceId is { } sourceId
                && await db.M3uSources.AsNoTracking().FirstOrDefaultAsync(s => s.Id == sourceId, ct) is { ProtectedPassword: { } stored })
                password = secrets.Unprotect(stored);
            if (string.IsNullOrWhiteSpace(request.Username) || string.IsNullOrEmpty(password))
                return new CheckSourceResponse(false, "Enter the username and password.", 0, [], [], null);
            check = await refresher.CheckXtreamAsync(new XtreamCredentials(server, request.Username.Trim(), password), NullIfBlank(request.UserAgent), ct);
        }
        else if (request.Kind == LiveSourceKind.Tvheadend)
        {
            if (TvheadendClient.Server(request.Location ?? "") is not { } server)
                return new CheckSourceResponse(false, "Enter the server's address, like http://tvheadend.example:9981.", 0, [], [], null);
            HttpLogin? login = null;
            if (!string.IsNullOrWhiteSpace(request.Username))
            {
                var username = request.Username.Trim();
                var password = request.Password;
                if (string.IsNullOrEmpty(password) && request.SourceId is { } sourceId
                    && await db.M3uSources.AsNoTracking().FirstOrDefaultAsync(s => s.Id == sourceId, ct) is { ProtectedPassword: { } stored } source
                    && source.Username == username)
                    password = secrets.Unprotect(stored);
                if (string.IsNullOrEmpty(password)) return new CheckSourceResponse(false, "Enter the password.", 0, [], [], null);
                login = new HttpLogin(username, password);
            }
            check = await refresher.CheckTvheadendAsync(new TvheadendCredentials(server, login), NullIfBlank(request.UserAgent), ct);
        }
        else
        {
            if (LiveTvHttp.ValidateLocation(request.Location) is { } error) return new CheckSourceResponse(false, error, 0, [], [], null);
            check = await refresher.CheckAsync(request.Kind == LiveSourceKind.Guide, request.Location!.Trim(),
                NullIfBlank(request.UserAgent), NullIfBlank(request.Referrer), ct);
        }
        return new CheckSourceResponse(check.Ok, check.Error, check.ChannelCount, check.GuideUrls, check.Groups ?? [], AccountResponse(check.Account),
            ServerResponse(check.Server));
    }

    // ---- Channels (admin) ---------------------------------------------------------------------------------------------

    private static async Task<List<AdminChannel>> AdminChannels(StroopwafelCastDbContext db, TunerHub tuners, CancellationToken ct)
    {
        // A tuner's deleted channel is gone, also in the moment before RemapAsync removes it.
        var channelRows = await InOrder(db.TvChannels.AsNoTracking().Where(c => !c.Hidden || c.TunerSourceId == null)).ToListAsync(ct);
        // A tuner channel's signal: live while it plays, else its multiplex's at the last scan.
        var muxSignals = await db.TunerMuxes.AsNoTracking()
            .ToDictionaryAsync(m => m.Id, m => new SignalReading(m.SignalDbm, null, m.CnrDb, null), ct);
        var playlists = await db.M3uSources.AsNoTracking().ToDictionaryAsync(s => s.Id, s => s.Name, ct);
        var tvheadend = (await db.M3uSources.AsNoTracking().Where(s => s.Kind == PlaylistKind.Tvheadend).Select(s => s.Id).ToListAsync(ct)).ToHashSet();
        // What goes with a tuner's channel: recordings still to come, and series on that channel alone.
        var planned = (await db.Recordings.AsNoTracking().Where(r => r.Status == RecordingStatus.Scheduled && r.ChannelId != null).Select(r => r.ChannelId!.Value)
                .Concat(db.RecordingRules.AsNoTracking().Where(r => !r.AnyChannel && r.ChannelId != null).Select(r => r.ChannelId!.Value)).ToListAsync(ct))
            .CountBy(id => id).ToDictionary();
        var tunerNames = await db.TunerSources.AsNoTracking().ToDictionaryAsync(s => s.Id, s => s.Name, ct);
        var rows = channelRows.Select(c => new
        {
            Channel = c,
            Source = c.TunerSourceId is { } t ? (ChannelSource.Tuner, t, tunerNames.GetValueOrDefault(t) ?? "TV tuner")
                : (ChannelSource.Playlist, c.M3uSourceId!.Value, playlists.GetValueOrDefault(c.M3uSourceId!.Value) ?? "Playlist"),
        }).ToList();
        var guides = await db.EpgSources.AsNoTracking().ToDictionaryAsync(g => g.Id, g => g.Name, ct);
        var mapped = rows.Where(r => r.Channel.XmltvId != null).Select(r => r.Channel.XmltvId!).Distinct().ToList();
        var names = await db.EpgChannels.AsNoTracking().Where(e => mapped.Contains(e.XmltvId))
            .Select(e => new { e.EpgSourceId, e.XmltvId, e.DisplayName }).ToListAsync(ct);
        var counts = await db.Programmes.AsNoTracking().Where(p => mapped.Contains(p.XmltvId))
            .GroupBy(p => new { p.EpgSourceId, p.XmltvId }).Select(g => new { g.Key.EpgSourceId, g.Key.XmltvId, Count = g.Count() })
            .ToListAsync(ct);
        SignalLevel? Signal(TvChannel c) =>
            c.TunerSourceId is null ? null
            : tuners.SignalOf(c.Id) ?? (c.TunerMuxId is { } mux && muxSignals.TryGetValue(mux, out var reading) && (reading.StrengthDbm ?? reading.CnrDb) is not null
                ? SignalBars.Tuner(reading, lost: false)
                : null);
        var logos = (await db.Artwork.AsNoTracking().Where(a => a.ChannelId != null).ToListAsync(ct)).ToLookup(a => a.ChannelId!.Value);
        return rows.Select(r =>
        {
            var c = r.Channel;
            return new AdminChannel(
                c.Id, r.Source.Item1, r.Source.Item2, r.Source.Item3, c.Number, c.Name, c.Group, ItemQueries.Ref(c.LogoImageId, c.LogoImageHash), c.TvgId,
                c.SniffedKind ?? c.Kind, c.Convert, c.Hidden,
                c.GuideOverride, c.GuideMatch, c.EpgSourceId, c.EpgSourceId is { } g ? guides.GetValueOrDefault(g) : null, c.XmltvId,
                names.FirstOrDefault(n => n.EpgSourceId == c.EpgSourceId && n.XmltvId == c.XmltvId)?.DisplayName,
                counts.FirstOrDefault(n => n.EpgSourceId == c.EpgSourceId && n.XmltvId == c.XmltvId)?.Count ?? 0,
                Signal(c), c.SourceName, c.SourceGroup, c.SourceNumber, c.ChosenNumber,
                logos[c.Id].Any(ChannelLogos.IsChosen), ChannelEdits.OwnLogo(logos[c.Id]),
                c.M3uSourceId is not { } list || !tvheadend.Contains(list), c.TunerSourceId is null ? 0 : planned.GetValueOrDefault(c.Id));
        }).ToList();
    }

    private static async Task<Results<NoContent, NotFound, ValidationProblem>> UpdateChannel(
        Guid id, UpdateChannelRequest request, StroopwafelCastDbContext db, LiveTvQueue queue, PlaylistHub playlists, CancellationToken ct)
    {
        var channel = await db.TvChannels.FirstOrDefaultAsync(c => c.Id == id, ct);
        if (channel is null) return TypedResults.NotFound();
        if (request.Hidden is true && await db.M3uSources.AnyAsync(s => s.Id == channel.M3uSourceId && s.Kind == PlaylistKind.Tvheadend, ct))
            return Invalid("hidden", "Channels of tvheadend can't be deleted here.");
        var hiddenChanged = request.Hidden is { } hidden && hidden != channel.Hidden;
        if (hiddenChanged) channel.Hidden = request.Hidden!.Value;
        var convertChanged = request.Convert is { } convert && convert != channel.Convert && channel.M3uSourceId is not null;
        if (convertChanged) channel.Convert = request.Convert!.Value;
        if (request.Name is { } name)
        {
            if (name.Trim().Length > 256) return Invalid("name", "At most 256 characters.");
            (var shown, channel.NameLocked) = ChannelEdits.Text(name, channel.SourceName, channel.Name);
            channel.Name = shown!;
        }
        if (request.Group is { } group)
        {
            if (group.Trim().Length > 256) return Invalid("group", "At most 256 characters.");
            (channel.Group, channel.GroupLocked) = ChannelEdits.Text(group, channel.SourceGroup, null);
        }
        var numberBefore = channel.ChosenNumber;
        if (request.Number is { } number)
        {
            var given = ChannelNumbering.Given(number);
            if (given is null && number.Trim().Length > 0) return Invalid("number", "That isn't a channel number.");
            if (given is not null)
            {
                var value = double.Parse(given, CultureInfo.InvariantCulture);
                var others = await db.TvChannels.AsNoTracking().Where(c => c.Id != id && !c.Hidden && c.ChosenNumber != null)
                    .Select(c => new { c.Name, c.ChosenNumber }).ToListAsync(ct);
                if (others.FirstOrDefault(c => double.Parse(c.ChosenNumber!, CultureInfo.InvariantCulture) == value) is { } other)
                    return Invalid("number", $"{other.Name} has that number.");
            }
            channel.ChosenNumber = given;
        }
        if (request.Guide is { } guide)
        {
            switch (guide.Mode)
            {
                case GuideOverride.Manual:
                    if (guide.SourceId is not { } sourceId || string.IsNullOrWhiteSpace(guide.XmltvId))
                        return Invalid("guide", "Pick a guide channel.");
                    if (!await db.EpgSources.AnyAsync(s => s.Id == sourceId, ct))
                        return Invalid("guide", "That guide doesn't exist.");
                    channel.OverrideEpgSourceId = sourceId;
                    channel.OverrideXmltvId = guide.XmltvId.Trim();
                    break;
                default:
                    channel.OverrideEpgSourceId = null;
                    channel.OverrideXmltvId = null;
                    break;
            }
            channel.GuideOverride = guide.Mode;
        }
        await db.SaveChangesAsync(ct);
        // A guide change maps again; deleted channels claim numbers last, so deleting one can give its number to another. A
        // tuner's deleted channel is removed there.
        if (request.Guide is not null || hiddenChanged || channel.ChosenNumber != numberBefore) queue.Enqueue(new LiveTvJob(LiveTvJobKind.Remap));
        // Its viewers ask for it again and get it the new way.
        if (convertChanged) await playlists.StopAsync([id], "it plays another way now");
        return TypedResults.NoContent();
    }

    /// <summary>The logo an admin chose (the request body: a picture Skia reads, up to 20 MB), over the channel's own.</summary>
    private static async Task<Results<NoContent, NotFound, ValidationProblem>> SetLogo(
        Guid id, HttpRequest http, StroopwafelCastDbContext db, ChannelLogos logos, CancellationToken ct)
    {
        var channel = await db.TvChannels.FirstOrDefaultAsync(c => c.Id == id, ct);
        if (channel is null) return TypedResults.NotFound();
        var (logo, problem) = await ChannelEdits.ChooseLogoAsync(http, db, logos, a => a.ChannelId == id,
            hash => new Artwork { ChannelId = id, Kind = ArtKind.Logo, Source = ArtworkSource.Stored, Hash = hash }, ct);
        if (logo is null) return Invalid("image", problem!);
        channel.LogoImageId = logo.Id;
        channel.LogoImageHash = logo.Hash;
        await db.SaveChangesAsync(ct);
        return TypedResults.NoContent();
    }

    private static async Task<Results<NoContent, NotFound>> RemoveLogo(Guid id, StroopwafelCastDbContext db, CancellationToken ct)
    {
        var channel = await db.TvChannels.FirstOrDefaultAsync(c => c.Id == id, ct);
        if (channel is null) return TypedResults.NotFound();
        var own = await ChannelEdits.OwnLogoAsync(db, a => a.ChannelId == id, ct);
        channel.LogoImageId = own?.Id;
        channel.LogoImageHash = own?.Hash;
        await db.SaveChangesAsync(ct);
        return TypedResults.NoContent();
    }

    /// <summary>
    /// Moves a channel right after another (or first) in the admin's order, which then covers every channel (hidden ones
    /// too), so a move in a filtered table means the same everywhere.
    /// </summary>
    private static async Task<Results<NoContent, NotFound, ValidationProblem>> MoveChannel(
        Guid id, MoveRequest request, StroopwafelCastDbContext db, CancellationToken ct)
    {
        var channels = await InOrder(db.TvChannels).ToListAsync(ct);
        if (channels.All(c => c.Id != id)) return TypedResults.NotFound();
        if (DisplayOrder.Move(channels.Select(c => c.Id).ToList(), id, request.After) is not { } order)
            return Invalid("after", "That channel doesn't exist.");
        var byId = channels.ToDictionary(c => c.Id);
        for (var i = 0; i < order.Count; i++) byId[order[i]].DisplayOrder = i + 1;
        await db.SaveChangesAsync(ct);
        return TypedResults.NoContent();
    }

    /// <summary>
    /// The picker's list: enough to scroll through a country's guide (it used to stop at 50, a guide's A–F), not a
    /// 30,000-channel one; the picker says how many more there are, and searching finds them.
    /// </summary>
    private const int GuideChannelLimit = 500;

    private static async Task<GuideChannelList> GuideChannelOptions(string? q, StroopwafelCastDbContext db, CancellationToken ct)
    {
        var query = db.EpgChannels.AsNoTracking()
            .Join(db.EpgSources, c => c.EpgSourceId, s => s.Id, (c, s) => new { c.EpgSourceId, SourceName = s.Name, s.SortOrder, c.XmltvId, c.DisplayName });
        if (!string.IsNullOrWhiteSpace(q))
        {
            var term = q.Trim().ToLower();
            query = query.Where(c => c.XmltvId.ToLower().Contains(term) || (c.DisplayName != null && c.DisplayName.ToLower().Contains(term)));
        }
        var items = await query.OrderBy(c => c.SortOrder).ThenBy(c => c.DisplayName ?? c.XmltvId).Take(GuideChannelLimit)
            .Select(c => new GuideChannelOption(c.EpgSourceId, c.SourceName, c.XmltvId, c.DisplayName))
            .ToListAsync(ct);
        var total = items.Count < GuideChannelLimit ? items.Count : await query.CountAsync(ct);
        return new GuideChannelList(items, total);
    }

    // ---- Validation ---------------------------------------------------------------------------------------------------

    private static string ValidateName(string? name, Dictionary<string, string[]> errors)
    {
        var trimmed = name?.Trim() ?? "";
        if (trimmed.Length == 0) errors["name"] = ["Enter a name."];
        else if (trimmed.Length > 128) errors["name"] = ["At most 128 characters."];
        return trimmed;
    }

    private static string ValidateLocation(string? location, Dictionary<string, string[]> errors)
    {
        if (LiveTvHttp.ValidateLocation(location) is { } error) errors["location"] = [error];
        return location?.Trim() ?? "";
    }

    private static string? Optional(string? value, int max, string field, Dictionary<string, string[]> errors)
    {
        var trimmed = NullIfBlank(value);
        if (trimmed is { Length: var length } && length > max) errors[field] = [$"At most {max} characters."];
        return trimmed;
    }

    private static string? NullIfBlank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static ValidationProblem Invalid(string field, string message) =>
        TypedResults.ValidationProblem(new Dictionary<string, string[]> { [field] = [message] });
}
