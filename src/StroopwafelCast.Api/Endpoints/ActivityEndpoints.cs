using System.Security.Claims;
using StroopwafelCast.Api.Auth;
using StroopwafelCast.Core.Activity;
using StroopwafelCast.Core.Data;
using StroopwafelCast.Core.Entities;
using StroopwafelCast.Core.LiveTv;
using StroopwafelCast.Core.LiveTv.Tuners;
using StroopwafelCast.Core.Metadata;
using StroopwafelCast.Core.Playback;
using StroopwafelCast.Core.Probing;
using StroopwafelCast.Core.Radio;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;

namespace StroopwafelCast.Api.Endpoints;

/// <summary>
/// A player's report, every 15 s while it's open (paused too) and when it stops. <c>Player</c>: the player's own id
/// (a film player's is its stream session, so a converted stream is found by it).
/// </summary>
public sealed record ActivityReport(string Player, ActivityKind Kind, Guid? ItemId, Guid? ChannelId, Guid? StationId, long? PositionTicks, bool Paused,
    ActivityMethod? Method, bool Stopped);

public sealed record ActivityUser(Guid Id, string DisplayName, string? ImageHash);

/// <summary>
/// One player now. <c>How</c>: "Direct play", "Copied", "Sound converted", "Transcoded to 1080p · GPU · 9.1×", a live
/// conversion's summary or a station's source. <c>AlbumId</c> for songs.
/// </summary>
public sealed record ActivityItem(string Player, ActivityUser User, string? Device, string? Address, ActivityKind Kind, string Title, string? Subtitle,
    ImageRef? Image, Guid? ItemId, Guid? ChannelId, Guid? StationId, Guid? AlbumId, long? PositionTicks, long? DurationTicks, bool Paused, string? How,
    DateTime StartedAt);

public sealed record RecordingNow(Guid Id, string ChannelName, string Title, DateTime Until, long Bytes);

/// <summary>Administration → System → Activity.</summary>
public sealed record ActivityResponse(IReadOnlyList<ActivityItem> Sessions, TranscodingStatus Transcoding, IReadOnlyList<RecordingNow> Recordings);

public static class ActivityEndpoints
{
    public static void MapActivityEndpoints(this IEndpointRouteBuilder api)
    {
        api.MapPost("/activity", Results<NoContent, ValidationProblem> (ActivityReport report, ClaimsPrincipal principal, HttpContext http, ActivityTracker tracker) =>
        {
            if (string.IsNullOrWhiteSpace(report.Player) || report.Player.Length > 64)
                return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["player"] = ["A player id of at most 64 characters."] });
            var userId = principal.GetUserId();
            if (report.Stopped)
                tracker.Stop(userId, report.Player);
            else
                tracker.Report(new ActivitySession(userId, report.Player, report.Kind, report.ItemId, report.ChannelId, report.StationId, report.PositionTicks,
                    report.Paused, report.Method, Address(http), http.Request.Headers.UserAgent.ToString(), default, default));
            return TypedResults.NoContent();
        }).WithTags("Activity").RequireAuthorization();

        api.MapGet("/system/activity", ActivityAsync).WithTags("System").RequireAuthorization(Policies.Admin);
    }

    private static async Task<ActivityResponse> ActivityAsync(ClaimsPrincipal principal, StroopwafelCastDbContext db, ActivityTracker tracker, Remuxer remuxer,
        FfmpegLocator ffmpeg, TranscodeHardware hardware, TunerHub tuners, PlaylistHub playlists, LiveStreamHub relays, RadioHub radio, TimeProvider time,
        CancellationToken ct)
    {
        var now = time.GetUtcNow().UtcDateTime;
        var sessions = tracker.Sessions();
        var me = principal.GetUserId();

        var userIds = sessions.Select(s => s.UserId).Distinct().ToList();
        var users = await db.Users.AsNoTracking().Where(u => userIds.Contains(u.Id))
            .ToDictionaryAsync(u => u.Id, u => new ActivityUser(u.Id, u.DisplayName, u.ImageHash), ct);

        var videoIds = sessions.Where(s => s.Kind == ActivityKind.Video && s.ItemId is not null).Select(s => s.ItemId!.Value).Distinct().ToList();
        var videos = videoIds.Count == 0 ? [] : (await ItemQueries.SummariesAsync(db, db.Items.Where(i => videoIds.Contains(i.Id)), me, ct, withSeriesTitle: true))
            .ToDictionary(i => i.Id);
        var trackIds = sessions.Where(s => s.Kind == ActivityKind.Music && s.ItemId is not null).Select(s => s.ItemId!.Value).Distinct().ToList();
        var tracks = trackIds.Count == 0 ? [] : (await MusicQueries.TracksAsync(db, db.Items.Where(i => trackIds.Contains(i.Id)), me, ct)).ToDictionary(t => t.Id);
        var channelIds = sessions.Where(s => s.Kind == ActivityKind.Live && s.ChannelId is not null).Select(s => s.ChannelId!.Value).Distinct().ToList();
        var channels = await db.TvChannels.AsNoTracking().Where(c => channelIds.Contains(c.Id))
            .Select(c => new
            {
                c.Id, c.Number, c.Name, c.LogoImageId, c.LogoImageHash,
                Now = db.Programmes.Where(p => p.EpgSourceId == c.EpgSourceId && p.XmltvId == c.XmltvId && p.StartUtc <= now && p.EndUtc > now)
                    .Select(p => p.Title).FirstOrDefault(),
            })
            .ToDictionaryAsync(c => c.Id, ct);
        var stationIds = sessions.Where(s => s.Kind == ActivityKind.Radio && s.StationId is not null).Select(s => s.StationId!.Value).Distinct().ToList();
        var stations = await db.RadioStations.AsNoTracking().Where(s => stationIds.Contains(s.Id))
            .Select(s => new { s.Id, s.Name, s.LogoImageId, s.LogoImageHash }).ToDictionaryAsync(s => s.Id, ct);

        var liveHow = new Dictionary<Guid, string?>();
        foreach (var s in relays.Streams()) liveHow[s.ChannelId] = "Relayed";
        foreach (var s in playlists.Streams()) liveHow[s.ChannelId] = s.Status.Summary;
        foreach (var s in tuners.Streams()) liveHow[s.ChannelId] = s.Summary;
        var radioHow = radio.Streams().ToDictionary(s => s.StationId, s => s.Source);

        var items = new List<ActivityItem>();
        foreach (var s in sessions)
        {
            if (!users.TryGetValue(s.UserId, out var user)) continue;
            string? title = null, subtitle = null, how = null;
            ImageRef? image = null;
            Guid? albumId = null;
            long? duration = null;
            switch (s.Kind)
            {
                case ActivityKind.Video when s.ItemId is { } id && videos.TryGetValue(id, out var v):
                    (title, subtitle) = v.Kind == ItemKind.Episode
                        ? (v.SeriesTitle ?? v.Title, $"{Episode(v)} · {v.Title}")
                        : (v.Title, v.Year?.ToString());
                    image = v.Primary;
                    duration = v.RuntimeTicks;
                    how = VideoHow(s, remuxer);
                    break;
                case ActivityKind.Music when s.ItemId is { } id && tracks.TryGetValue(id, out var t):
                    title = t.Title;
                    subtitle = $"{string.Join(", ", t.Artists.Select(a => a.Name))} · {t.AlbumTitle}";
                    image = t.Cover;
                    albumId = t.AlbumId;
                    duration = t.DurationTicks;
                    how = s.Method == ActivityMethod.Direct ? "Direct play" : s.Method is null ? null : "Converted";
                    break;
                case ActivityKind.Live when s.ChannelId is { } id && channels.TryGetValue(id, out var c):
                    title = c.Number is null ? c.Name : $"{c.Number} {c.Name}";
                    subtitle = c.Now;
                    image = ItemQueries.Ref(c.LogoImageId, c.LogoImageHash);
                    how = liveHow.GetValueOrDefault(id);
                    break;
                case ActivityKind.Radio when s.StationId is { } id && stations.TryGetValue(id, out var r):
                    title = r.Name;
                    subtitle = radio.NowPlayingOf(id)?.Latest;
                    image = ItemQueries.Ref(r.LogoImageId, r.LogoImageHash);
                    how = radioHow.GetValueOrDefault(id);
                    break;
            }
            if (title is null) continue; // gone from the library meanwhile
            items.Add(new ActivityItem(s.Player, user, DeviceName.Of(s.UserAgent), s.Address, s.Kind, title, subtitle, image, s.ItemId, s.ChannelId,
                s.StationId, albumId, s.PositionAt(now) is { } at ? Math.Min(at, duration ?? at) : null, duration, s.Paused, how, s.StartedAt));
        }

        var recordings = await db.Recordings.AsNoTracking().Where(r => r.Status == RecordingStatus.Recording)
            .OrderBy(r => r.StartedAt)
            .Select(r => new RecordingNow(r.Id, r.ChannelName, r.Title, r.ProgrammeEndUtc, r.Bytes))
            .ToListAsync(ct);
        return new ActivityResponse(items, ScanEndpoints.TranscodingOf(ffmpeg, hardware, remuxer), recordings);
    }

    private static string? Address(HttpContext http) =>
        http.Connection.RemoteIpAddress is { } ip ? (ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4() : ip).ToString() : null;

    private static string Episode(ItemSummary episode) =>
        episode.EpisodeNumber is { } e ? $"S{episode.SeasonNumber ?? 0:00}E{e:00}" : $"S{episode.SeasonNumber ?? 0:00}";

    private static string? VideoHow(ActivitySession session, Remuxer remuxer)
    {
        switch (session.Method)
        {
            case ActivityMethod.Direct:
                return "Direct play";
            case ActivityMethod.Remux:
                return "Copied";
            case ActivityMethod.Audio:
                return "Sound converted";
            case ActivityMethod.Transcode:
                var stream = remuxer.Of(session.UserId, session.Player);
                if (stream?.Transcode is not { } output) return "Transcoded";
                var parts = new List<string> { $"Transcoded to {output.Height}p", output.Encoder == TranscodeEncoder.Cpu ? "CPU" : "GPU" };
                if (stream.Speed is { } speed) parts.Add($"{speed:0.#}×");
                return string.Join(" · ", parts);
            default:
                return null;
        }
    }
}
