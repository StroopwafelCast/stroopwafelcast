using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using StroopwafelCast.Core.Configuration;
using StroopwafelCast.Core.Data;
using StroopwafelCast.Core.Entities;
using StroopwafelCast.Core.Import;

namespace StroopwafelCast.Core.Music.Online;

/// <summary>
/// Sends the songs people play to their own ListenBrainz account (docs/listenbrainz.md), for those who gave their token
/// while Administration → Music allows it. A play is kept as a <see cref="PendingListen"/> until ListenBrainz has it, so
/// none is lost while it can't be reached. Tokens are kept encrypted and never logged.
/// </summary>
public sealed class ListenBrainzService(IDbContextFactory<StroopwafelCastDbContext> dbFactory, IHttpClientFactory http, ISecretProtector secrets,
    MusicSettingsStore settings, IOptions<StroopwafelCastOptions> options, ILogger<ListenBrainzService> logger)
{
    public const int BatchSize = 100;
    public static readonly TimeSpan RetryAfter = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(20);

    private readonly SemaphoreSlim _signal = new(0, 1);
    private readonly SemaphoreSlim _sending = new(1, 1);

    private enum Answer { Sent, TokenRefused, ListensRefused, Unavailable }

    /// <summary>The name of the account a token belongs to; null when ListenBrainz doesn't know the token.</summary>
    /// <exception cref="MusicInfoUnavailableException">ListenBrainz can't be asked now.</exception>
    public async Task<string?> AccountOfAsync(string token, CancellationToken ct)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(Timeout);
            using var response = await SendAsync(HttpMethod.Get, "1/validate-token", token, null, timeout.Token);
            if (response.StatusCode == HttpStatusCode.Unauthorized) return null;
            if (!response.IsSuccessStatusCode) throw new MusicInfoUnavailableException($"ListenBrainz answered {(int)response.StatusCode}.");
            var json = await response.Content.ReadFromJsonAsync<JsonElement>(timeout.Token);
            return json.TryGetProperty("valid", out var valid) && valid.ValueKind == JsonValueKind.True
                   && json.TryGetProperty("user_name", out var name) ? name.GetString() : null;
        }
        catch (Exception ex) when (IsNoAnswer(ex, ct))
        {
            throw new MusicInfoUnavailableException("ListenBrainz can't be reached.");
        }
    }

    /// <summary>
    /// Someone played a song. <paramref name="at"/> is when they started it when <paramref name="isStart"/>, else when
    /// the play counted: after half of the song or 4 minutes.
    /// </summary>
    public async Task PlayedAsync(Guid userId, Guid trackId, DateTime at, bool isStart, CancellationToken ct)
    {
        if (!(await settings.GetAsync(ct)).ListenBrainz) return;
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        if (!await db.Users.AnyAsync(u => u.Id == userId && u.ListenBrainzName != null, ct)) return;
        var song = await db.Items.AsNoTracking().Where(i => i.Id == trackId && i.Kind == ItemKind.Track).Select(t => new
        {
            t.Title,
            t.TrackNumber,
            t.RuntimeTicks,
            Artists = db.TrackArtists.Where(l => l.TrackId == t.Id).OrderBy(l => l.Order)
                .Join(db.Items, l => l.ArtistId, a => a.Id, (_, a) => a.Title).ToList(),
            Album = db.Items.Where(a => a.Id == t.ParentId).Select(a => new
            {
                a.Title,
                a.AlbumType,
                Artist = db.Items.Where(x => x.Id == a.ParentId).Select(x => x.Title).FirstOrDefault(),
            }).FirstOrDefault(),
        }).FirstOrDefaultAsync(ct);
        if (song is null) return;
        var artist = song.Artists.Count > 0 ? string.Join(", ", song.Artists) : song.Album?.Artist;
        if (string.IsNullOrWhiteSpace(artist) || artist == MusicNaming.UnknownArtist || string.IsNullOrWhiteSpace(song.Title)) return;

        var length = song.RuntimeTicks is > 0 and var ticks ? TimeSpan.FromTicks(ticks) : (TimeSpan?)null;
        db.PendingListens.Add(new PendingListen
        {
            UserId = userId,
            PlayedAt = isStart ? at : at - Counted(length),
            Artist = artist,
            Title = song.Title,
            Album = song.Album?.AlbumType == AlbumType.Single ? null : song.Album?.Title,
            TrackNumber = song.TrackNumber,
            DurationMs = length is { } l ? (long)l.TotalMilliseconds : null,
        });
        await db.SaveChangesAsync(ct);
        Request();
    }

    /// <summary>How long a song was played when its play counted: half of it, 4 minutes at most.</summary>
    public static TimeSpan Counted(TimeSpan? length) =>
        length is { } l && l / 2 < TimeSpan.FromMinutes(4) ? l / 2 : length is null ? TimeSpan.Zero : TimeSpan.FromMinutes(4);

    /// <summary>Asks for a pass now.</summary>
    public void Request()
    {
        try
        {
            _signal.Release();
        }
        catch (SemaphoreFullException)
        {
            // Asked already.
        }
    }

    /// <summary>Sends when asked, and again after <see cref="RetryAfter"/> while something could not be sent.</summary>
    public async Task RunAsync(CancellationToken ct)
    {
        var left = true; // from before the restart
        try
        {
            while (true)
            {
                if (left) await _signal.WaitAsync(RetryAfter, ct);
                else await _signal.WaitAsync(ct);
                try
                {
                    left = !await SendPendingAsync(ct);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogError(ex, "Sending to ListenBrainz failed");
                    left = true;
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Shutting down.
        }
    }

    /// <summary>Sends everything that waits, oldest first. False when ListenBrainz couldn't take it now.</summary>
    public async Task<bool> SendPendingAsync(CancellationToken ct)
    {
        await _sending.WaitAsync(ct);
        try
        {
            if (!(await settings.GetAsync(ct)).ListenBrainz) return true;
            await using var db = await dbFactory.CreateDbContextAsync(ct);
            var users = await db.Users.AsNoTracking()
                .Where(u => u.ProtectedListenBrainzToken != null && db.PendingListens.Any(l => l.UserId == u.Id))
                .Select(u => new { u.Id, u.ProtectedListenBrainzToken }).ToListAsync(ct);
            foreach (var user in users)
            {
                var stored = user.ProtectedListenBrainzToken!;
                // Unreadable (the keys folder was lost): the person enters it again.
                var answer = secrets.Unprotect(stored) is { } token ? await SendAllAsync(db, user.Id, token, ct) : Answer.TokenRefused;
                if (answer == Answer.Unavailable) return false;
                if (answer != Answer.TokenRefused) continue;
                // Unless they gave another one meanwhile. The name stays: Account… says what happened.
                await db.Users.Where(u => u.Id == user.Id && u.ProtectedListenBrainzToken == stored)
                    .ExecuteUpdateAsync(u => u.SetProperty(x => x.ProtectedListenBrainzToken, (string?)null), ct);
                logger.LogWarning("ListenBrainz no longer accepts the token of a user: they must connect again");
            }
            return true;
        }
        finally
        {
            _sending.Release();
        }
    }

    private async Task<Answer> SendAllAsync(StroopwafelCastDbContext db, Guid userId, string token, CancellationToken ct)
    {
        while (true)
        {
            var batch = await db.PendingListens.AsNoTracking().Where(l => l.UserId == userId).OrderBy(l => l.PlayedAt).ThenBy(l => l.Id)
                .Take(BatchSize).ToListAsync(ct);
            if (batch.Count == 0) return Answer.Sent;
            var answer = await SubmitAsync(token, batch, ct);
            if (answer == Answer.ListensRefused && batch.Count > 1)
            {
                // One it can't take refuses them all: one at a time, only that one is dropped.
                foreach (var listen in batch)
                {
                    answer = await SubmitAsync(token, [listen], ct);
                    if (answer is Answer.TokenRefused or Answer.Unavailable) return answer;
                    await RemoveAsync(db, [listen], ct);
                }
                continue;
            }
            if (answer is Answer.TokenRefused or Answer.Unavailable) return answer;
            await RemoveAsync(db, batch, ct);
        }
    }

    private static Task RemoveAsync(StroopwafelCastDbContext db, IReadOnlyList<PendingListen> sent, CancellationToken ct)
    {
        var ids = sent.Select(l => l.Id).ToList();
        return db.PendingListens.Where(l => ids.Contains(l.Id)).ExecuteDeleteAsync(ct);
    }

    private async Task<Answer> SubmitAsync(string token, IReadOnlyList<PendingListen> listens, CancellationToken ct)
    {
        var body = new
        {
            listen_type = listens.Count == 1 ? "single" : "import",
            payload = listens.Select(l =>
            {
                var info = new Dictionary<string, object>
                {
                    ["media_player"] = "StroopwafelCast",
                    ["submission_client"] = "StroopwafelCast",
                    ["submission_client_version"] = ImportClient.Version,
                };
                if (l.DurationMs is { } ms) info["duration_ms"] = ms;
                if (l.TrackNumber is { } n) info["tracknumber"] = n;
                var track = new Dictionary<string, object> { ["artist_name"] = l.Artist, ["track_name"] = l.Title, ["additional_info"] = info };
                if (l.Album is { } album) track["release_name"] = album;
                return new { listened_at = new DateTimeOffset(l.PlayedAt).ToUnixTimeSeconds(), track_metadata = track };
            }),
        };
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(Timeout);
            using var response = await SendAsync(HttpMethod.Post, "1/submit-listens", token, JsonContent.Create(body), timeout.Token);
            if (response.IsSuccessStatusCode) return Answer.Sent;
            if (response.StatusCode == HttpStatusCode.Unauthorized) return Answer.TokenRefused;
            if (response.StatusCode == HttpStatusCode.BadRequest)
            {
                if (listens.Count == 1) logger.LogWarning("ListenBrainz refused a play");
                return Answer.ListensRefused;
            }
            logger.LogInformation("ListenBrainz answered {Status}: trying again later", (int)response.StatusCode);
            return Answer.Unavailable;
        }
        catch (Exception ex) when (IsNoAnswer(ex, ct))
        {
            logger.LogInformation("ListenBrainz can't be reached: trying again later");
            return Answer.Unavailable;
        }
    }

    private static bool IsNoAnswer(Exception ex, CancellationToken ct) =>
        ex is HttpRequestException or JsonException or IOException || (ex is OperationCanceledException && !ct.IsCancellationRequested);

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, string token, HttpContent? content, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(method, new Uri(new Uri(options.Value.MusicInfo.ListenBrainzUrl), path)) { Content = content };
        request.Headers.TryAddWithoutValidation("Authorization", $"Token {token}");
        request.Headers.TryAddWithoutValidation("User-Agent", MusicInfoClients.UserAgentFor(options.Value.MusicInfo.Contact));
        return await http.CreateClient(MusicInfoClients.HttpClientName).SendAsync(request, ct);
    }
}
