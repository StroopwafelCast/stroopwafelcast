using System.Buffers;
using System.Security.Cryptography;
using System.Text;
using StroopwafelCast.Api.Endpoints;
using StroopwafelCast.Api.Legacy;
using StroopwafelCast.Core.Activity;
using StroopwafelCast.Core.Configuration;
using StroopwafelCast.Core.Data;
using StroopwafelCast.Core.LiveTv.Hls;
using StroopwafelCast.Core.Radio;
using StroopwafelCast.Core.Recordings;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using StroopwafelCast.Core.IO;

namespace StroopwafelCast.Api.Subsonic;

/// <summary>
/// The keys in music apps' radio links (<c>/rest/radio/{key}/live.aac</c>): who, which station, the stamp of the app
/// password it was made with, and the app. They don't expire (apps keep a station's link); a new or removed app
/// password, or a removed person, ends every link made with the old one.
/// </summary>
public sealed class SubsonicRadioLinks(IDataProtectionProvider dataProtection, LegacyDataProtection legacy)
{
    private readonly IDataProtector _protector = dataProtection.CreateProtector("StroopwafelCast.Subsonic.Radio.v1");

    public sealed record Link(Guid UserId, Guid StationId, string Stamp, string Client);

    /// <summary>What a link holds of an app password: the start of its SHA-256, enough to tell a renewed one.</summary>
    public static string Stamp(string appPassword) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(appPassword)).AsSpan(0, 8));

    public string Key(Link link) =>
        WebEncoders.Base64UrlEncode(_protector.Protect(Encoding.UTF8.GetBytes($"{link.UserId:N}\n{link.StationId:N}\n{link.Stamp}\n{link.Client}")));

    public Link? Read(string key)
    {
        try
        {
            var parts = Encoding.UTF8.GetString(Unprotect(WebEncoders.Base64UrlDecode(key))).Split('\n', 4);
            return parts.Length == 4 && Guid.TryParseExact(parts[0], "N", out var user) && Guid.TryParseExact(parts[1], "N", out var station)
                ? new Link(user, station, parts[2], parts[3])
                : null;
        }
        catch (Exception ex) when (ex is FormatException or CryptographicException)
        {
            return null;
        }
    }

    private byte[] Unprotect(byte[] data)
    {
        try
        {
            return _protector.Unprotect(data);
        }
        catch (CryptographicException)
        {
            // Music apps keep a station's link: ones made before the rename still play (gone in 1.0).
            return legacy.Protector(LegacyNames.RadioLinkPurpose).Unprotect(data);
        }
    }
}

/// <summary>
/// Radio for music apps: the stations as Subsonic internet radio, each with a link of its own that the app's player
/// plays as it is (no cookie, no sign-in parameters), internet and tuner stations alike. The link is one endless AAC
/// stream, as an Icecast server sends: Amperfy's player (AudioStreaming) plays only that, not HLS, and AVPlayer and
/// ExoPlayer play it too.
/// </summary>
public static class SubsonicRadio
{
    public const string StreamName = "live.aac";

    /// <summary>Sound between ICY title blocks (Icecast's usual 16000).</summary>
    private const int IcyInterval = 16000;

    /// <summary>Segments (2 s each) sent at once when a player connects, so it starts without waiting for the next.</summary>
    private const int Burst = 3;

    /// <summary>The visible stations: this person's favourites first, then the admin's order (as the Radio page has them).</summary>
    public static async Task<IResult> StationsAsync(SubsonicRequest r)
    {
        var favorites = (await r.Db.UserStationFavorites.AsNoTracking().Where(f => f.UserId == r.UserId).Select(f => f.StationId).ToListAsync(r.Ct))
            .ToHashSet();
        var stations = await RadioEndpoints.InOrder(r.Db.RadioStations.AsNoTracking().Where(s => !s.Hidden))
            .Select(s => new { s.Id, s.Name, Logo = s.LogoImageId != null })
            .ToListAsync(r.Ct);
        var links = r.Service<SubsonicRadioLinks>();
        var request = r.Http.Request;
        var origin = $"{request.Scheme}://{request.Host}{request.PathBase}";
        var nodes = stations.OrderBy(s => !favorites.Contains(s.Id)).Select(s =>
        {
            var node = new SubsonicNode("internetRadioStation")
                .Attr("id", s.Id.ToString())
                .Attr("name", s.Name)
                .Attr("streamUrl", $"{origin}/rest/radio/{links.Key(new(r.UserId, s.Id, r.User.PasswordStamp, r.Client))}/{StreamName}");
            // Not in Subsonic's station, but apps read it (Amperfy): the logo through getCoverArt.
            return s.Logo ? node.Attr("coverArt", s.Id.ToString()) : node;
        });
        return SubsonicResult.Ok(new SubsonicNode("internetRadioStations").List("internetRadioStation", nodes.ToList()));
    }

    public static void MapSubsonicRadio(this IEndpointRouteBuilder app) =>
        app.MapMethods("/rest/radio/{key}/{file}", ["GET", "HEAD"], ServeAsync).ExcludeFromDescription();

    /// <summary>
    /// A station for as long as the app's player listens: checked against the person's app password, started or
    /// joined, then its segments' sound as they come. HTTP statuses, not Subsonic errors: the app's player asks.
    /// </summary>
    private static async Task<IResult> ServeAsync(string key, string file, HttpContext http, SubsonicRadioLinks links, StroopwafelCastDbContext db,
        ISecretProtector secrets, RadioHub hub, ActivityTracker activity, MusicSettingsStore music)
    {
        var ct = http.RequestAborted;
        if (!(await music.GetAsync(ct)).MusicApps) return TypedResults.NotFound();
        if (file != StreamName || links.Read(key) is not { } link) return TypedResults.NotFound();
        var stored = await db.Users.AsNoTracking().Where(u => u.Id == link.UserId).Select(u => u.ProtectedAppPassword).FirstOrDefaultAsync(ct);
        if (stored is null || secrets.Unprotect(stored) is not { } password || SubsonicRadioLinks.Stamp(password) != link.Stamp)
            return TypedResults.NotFound();
        if (await RadioEndpoints.StationInfoAsync(db, link.StationId, ct) is not { } station) return TypedResults.NotFound();

        var response = http.Response;
        var icy = http.Request.Headers["Icy-MetaData"] == "1" ? new IcyMetadata(IcyInterval) : null;
        void Headers()
        {
            response.ContentType = "audio/aac";
            response.Headers.CacheControl = "no-cache, no-store";
            // Header values are ASCII.
            response.Headers["icy-name"] = new string(station.Station.Name.Where(c => c is >= ' ' and <= '~').ToArray());
            if (icy is not null) response.Headers["icy-metaint"] = IcyInterval.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        if (HttpMethods.IsHead(http.Request.Method))
        {
            Headers();
            return TypedResults.Empty;
        }

        // Each connection is a listener of its own, and hanging up is leaving (apps never say it otherwise): the stick
        // is free at once for the next station, and two people's phones never count as one.
        var viewer = $"app:{link.UserId:N}:{Guid.NewGuid():N}";
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                await hub.StartOrJoinAsync(station.Info, viewer, ct);
                break;
            }
            catch (RadioTunerBusyException) when (attempt < 4)
            {
                // Switching station, the app's player may ask for the next before the last one's connection is closed.
                await Task.Delay(500, ct);
            }
            catch (Exception ex) when (RadioEndpoints.Problem(ex) is { } problem)
            {
                return problem;
            }
        }

        var player = "subsonic:" + link.Client;
        var started = DateTime.UtcNow;
        var reported = DateTime.MinValue;
        Headers();
        http.Features.Get<IHttpResponseBodyFeature>()?.DisableBuffering();
        HlsSegmentFollower? follower = null;
        var output = new ArrayBufferWriter<byte>();
        try
        {
            await response.StartAsync(ct);
            while (!ct.IsCancellationRequested)
            {
                // The stream stopped (its input ended, or a recording or another listener needed the stick): the
                // player connects again and hears why.
                if (hub.FileFor(link.StationId, HlsFfmpeg.PlaylistName, viewer) is not { } playlist) break;
                string text;
                try
                {
                    text = await SharedFile.ReadAllTextAsync(playlist, ct);
                }
                catch (IOException)
                {
                    text = "";
                }
                var folder = Path.GetDirectoryName(playlist)!;
                if (follower is null && HlsSegmentFollower.Parse(folder, text).ToList() is { Count: > 0 } listed)
                    follower = new HlsSegmentFollower(listed[Math.Max(0, listed.Count - Burst)].StartUtc, DateTime.MaxValue);
                var wrote = false;
                foreach (var segment in follower?.Next(folder, text) ?? [])
                {
                    byte[] bytes;
                    try
                    {
                        bytes = hub.FileFor(link.StationId, Path.GetFileName(segment.Path), viewer) is { } path
                            ? await SharedFile.ReadAllBytesAsync(path, ct)
                            : throw new FileNotFoundException();
                    }
                    catch (IOException)
                    {
                        follower!.Lost(segment); // the window moved on
                        continue;
                    }
                    follower!.Took(segment);
                    output.ResetWrittenCount();
                    var audio = AdtsFromTs.Extract(bytes);
                    if (icy is not null) icy.Write(audio, hub.NowPlayingOf(link.StationId)?.TextAt(segment.StartUtc), output);
                    else output.Write(audio);
                    await response.Body.WriteAsync(output.WrittenMemory, ct);
                    wrote = true;
                }
                if (wrote) await response.Body.FlushAsync(ct);

                var now = DateTime.UtcNow;
                if (now - reported >= TimeSpan.FromSeconds(15))
                {
                    activity.Report(new ActivitySession(link.UserId, player, ActivityKind.Radio, null, null, link.StationId, null, false, null,
                        http.Connection.RemoteIpAddress?.ToString(), http.Request.Headers.UserAgent.ToString(), started, now));
                    reported = now;
                }
                await Task.Delay(500, ct);
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException)
        {
            // The app hung up.
        }
        finally
        {
            hub.Leave(link.StationId, viewer);
            // Unless the app has gone on to a song meanwhile (its scrobble is the same player).
            if (activity.Sessions().Any(s => s.UserId == link.UserId && s.Player == player && s.Kind == ActivityKind.Radio && s.StationId == link.StationId))
                activity.Stop(link.UserId, player);
        }
        return TypedResults.Empty;
    }
}
