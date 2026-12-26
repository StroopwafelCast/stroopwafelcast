using StroopwafelCast.Core.Scanning;
using System.Globalization;
using System.Security.Claims;
using StroopwafelCast.Api.Auth;
using StroopwafelCast.Api.Infrastructure;
using StroopwafelCast.Core.Data;
using StroopwafelCast.Core.Entities;
using StroopwafelCast.Core.LiveTv;
using StroopwafelCast.Core.LiveTv.Hls;
using StroopwafelCast.Core.LiveTv.Tuners;
using StroopwafelCast.Core.Radio;
using StroopwafelCast.Core.Radio.Dab;
using StroopwafelCast.Core.Radio.Sdr;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;

namespace StroopwafelCast.Api.Endpoints;

/// <summary>
/// Radio: stations from radio playlists and radio tuners, played through StroopwafelCast (one conversion per station, shared
/// by everyone listening), with what they say they play; and their admin.
/// </summary>
public static class RadioEndpoints
{
    public static void MapRadioEndpoints(this IEndpointRouteBuilder api)
    {
        var group = api.MapGroup("/radio").WithTags("Radio").RequireAuthorization();
        group.MapGet("/stations", Stations);
        group.MapGet("/stations/{id:guid}/play", Play);
        group.MapPost("/stations/{id:guid}/leave", (Guid id, string? viewer, HttpContext http, RadioHub hub) =>
        {
            hub.Leave(id, LiveTvProxyEndpoint.Viewer(http, viewer));
            return TypedResults.NoContent();
        });
        group.MapPut("/sleep", Results<NoContent, ValidationProblem> (RadioSleepRequest request, HttpContext http, RadioHub hub) =>
        {
            if (!LiveTvProxyEndpoint.IsPlayerId(request.Viewer))
                return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["viewer"] = ["Not a player id."] });
            if (request.Seconds is < 0 or > 24 * 3600)
                return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["seconds"] = ["Between 0 and 24 hours."] });
            hub.SetSleep(LiveTvProxyEndpoint.Viewer(http, request.Viewer), request.Seconds is { } s ? TimeSpan.FromSeconds(s) : null);
            return TypedResults.NoContent();
        });
        group.MapPut("/stations/{id:guid}/favorite", async Task<Results<NoContent, NotFound>> (
            Guid id, FavoriteRequest request, ClaimsPrincipal principal, StroopwafelCastDbContext db, CancellationToken ct) =>
        {
            if (!await db.RadioStations.AnyAsync(s => s.Id == id, ct)) return TypedResults.NotFound();
            var userId = principal.GetUserId();
            if (!request.Favorite)
                await db.UserStationFavorites.Where(f => f.UserId == userId && f.StationId == id).ExecuteDeleteAsync(ct);
            else if (!await db.UserStationFavorites.AnyAsync(f => f.UserId == userId && f.StationId == id, ct))
            {
                db.UserStationFavorites.Add(new UserStationFavorite { UserId = userId, StationId = id });
                await db.SaveChangesAsync(ct);
            }
            return TypedResults.NoContent();
        });
        group.MapGet("/stations/{id:guid}/now", NowPlaying).RequireStationAccess();
        group.MapGet("/stations/{id:guid}/slide", Slide).RequireStationAccess();

        var admin = group.MapGroup("").RequireAuthorization(Policies.Admin);
        admin.MapGet("/sources", Sources);
        admin.MapGet("/admin/stations", AdminStations);
        admin.MapPut("/stations/{id:guid}", UpdateStation);
        admin.MapPut("/stations/{id:guid}/logo", SetLogo).ExcludeFromDescription();
        admin.MapDelete("/stations/{id:guid}/logo", RemoveLogo);
        admin.MapPost("/stations/restore", async (StroopwafelCastDbContext db, CancellationToken ct) =>
        {
            await db.RadioStations.Where(s => s.Hidden).ExecuteUpdateAsync(s => s.SetProperty(x => x.Hidden, false), ct);
            return TypedResults.NoContent();
        });
        admin.MapPost("/stations/{id:guid}/move", MoveStation);
        admin.MapDelete("/stations/order", async (StroopwafelCastDbContext db, CancellationToken ct) =>
        {
            await db.RadioStations.Where(s => s.DisplayOrder != null).ExecuteUpdateAsync(s => s.SetProperty(x => x.DisplayOrder, (int?)null), ct);
            return TypedResults.NoContent();
        });
        admin.MapGet("/streams", (RadioHub hub) => hub.Streams().ToList());
        admin.MapGet("/tuners/devices", async (RadioPool pool, StroopwafelCastDbContext db, CancellationToken ct) =>
        {
            var added = await db.RadioTunerSources.Select(t => t.DeviceKey).ToListAsync(ct);
            var devices = pool.Discover();
            return new RadioDevicesResponse(devices.Select(d => new RadioDeviceResponse(d.Key, d.Name, added.Contains(d.Key), d.Usb3)).ToList(),
                devices.Count == 0 ? pool.Backend.Problem : null, DabSound.Problem);
        });
        admin.MapPost("/tuners/network", CheckNetworkStick);
        admin.MapPost("/tuners/antenna", Results<Ok<AntennaReading>, ValidationProblem> (AntennaRequest request, AntennaMeter meter) =>
        {
            var errors = new Dictionary<string, string[]>();
            if (string.IsNullOrEmpty(request.DeviceKey)) errors["deviceKey"] = ["Pick a radio tuner."];
            var fm = request.Fm ?? true;
            var dab = request.Dab ?? true;
            if (!fm && !dab) errors["dab"] = ["Pick FM, DAB+ or both."];
            if (errors.Count > 0) return TypedResults.ValidationProblem(errors);
            return TypedResults.Ok(meter.Read(request.DeviceKey!, fm, dab));
        });
        admin.MapPost("/tuners", CreateTuner);
        admin.MapPut("/tuners/{id:guid}", UpdateTuner);
        admin.MapDelete("/tuners/{id:guid}", DeleteTuner);
        admin.MapPost("/tuners/{id:guid}/scan", async Task<Results<Accepted, NotFound>> (Guid id, StroopwafelCastDbContext db, RadioQueue queue, CancellationToken ct) =>
        {
            if (!await db.RadioTunerSources.AnyAsync(t => t.Id == id, ct)) return TypedResults.NotFound();
            queue.Enqueue(id);
            return TypedResults.Accepted((string?)null);
        });
        admin.MapPost("/tuners/{id:guid}/stop-scan", (Guid id, RadioQueue queue) =>
        {
            queue.Stop(id);
            return TypedResults.NoContent();
        });
        admin.MapGet("/tuners/{id:guid}/scan", Scan);
        admin.MapPost("/tuners/{id:guid}/scan/add", AddStations);
        // Closes the list: a running scan stops, and what it found is gone.
        admin.MapDelete("/tuners/{id:guid}/scan", async (Guid id, RadioQueue queue, RadioFinds finds) =>
        {
            finds.Drop(id);
            await queue.CancelAsync(id);
            return TypedResults.NoContent();
        });
    }

    /// <summary>
    /// Which of Live TV and Radio the sidebar shows (only what has something to watch or listen to), and whether the user
    /// menu's Account offers music apps and ListenBrainz.
    /// </summary>
    public static void MapNavigationEndpoints(this IEndpointRouteBuilder api) =>
        api.MapGet("/navigation", async (StroopwafelCastDbContext db, Core.Music.MusicSettingsStore store, CancellationToken ct) =>
            {
                var music = await store.GetAsync(ct);
                return new NavigationResponse(
                    // Recordings stay reachable when every channel went.
                    await db.TvChannels.AnyAsync(c => !c.Hidden, ct) || await db.Recordings.AnyAsync(r => r.DeletedAt == null && r.Status != RecordingStatus.Cancelled, ct),
                    await db.RadioStations.AnyAsync(s => !s.Hidden, ct),
                    music.MusicApps, music.ListenBrainz);
            })
            .WithTags("Navigation").RequireAuthorization();

    // ---- Listening ------------------------------------------------------------------------------------------------

    private sealed record Row(RadioStation Station, string? SourceUserAgent, string? SourceReferrer, string? DeviceKey, bool AtHome);

    /// <summary>The admin's order (drag and drop), then by name; stations added since the last move come last.</summary>
    internal static IOrderedQueryable<RadioStation> InOrder(IQueryable<RadioStation> stations) =>
        stations.OrderBy(s => s.DisplayOrder == null).ThenBy(s => s.DisplayOrder).ThenBy(s => s.Name).ThenBy(s => s.Id);

    private static async Task<List<RadioStationSummary>> SummariesAsync(StroopwafelCastDbContext db, RadioHub hub, IQueryable<RadioStation> stations,
        Guid userId, CancellationToken ct)
    {
        var rows = await InOrder(stations.AsNoTracking()).ToListAsync(ct);
        var ids = rows.Select(s => s.Id).ToList();
        var receptions = (await db.RadioReceptions.AsNoTracking().Where(r => ids.Contains(r.StationId)).ToListAsync(ct))
            .ToLookup(r => r.StationId);
        var favorites = (await db.UserStationFavorites.AsNoTracking().Where(f => f.UserId == userId).Select(f => f.StationId).ToListAsync(ct))
            .ToHashSet();
        return rows.Select(s => Summary(s, receptions[s.Id].ToList(), hub, favorites.Contains(s.Id))).ToList();
    }

    private static RadioStationSummary Summary(RadioStation s, List<RadioReception> receptions, RadioHub hub, bool favorite = false)
    {
        var live = hub.IsStreaming(s.Id);
        var bands = receptions.Select(r => r.Band).Distinct().Order().ToList();
        var weak = receptions.Any(r => r.Band == RadioBand.Dab) && receptions.Where(r => r.Band == RadioBand.Dab).All(r => r.Quality == ReceptionQuality.Weak);
        // Where a tuner station comes in; an internet station's stream host means nothing to a listener.
        string? where = s.RadioTunerSourceId is null ? null : string.Join(" · ", receptions.OrderBy(r => r.Band).Select(Label));
        return new RadioStationSummary(s.Id, s.Name, s.Group, ItemQueries.Ref(s.LogoImageId, s.LogoImageHash),
            s.RadioTunerSourceId is null ? StationSource.Internet : StationSource.Tuner, where, bands, weak, live,
            live ? hub.NowPlayingOf(s.Id)?.Latest : null, favorite);
    }

    public static string Label(RadioReception r) => r.Band == RadioBand.Fm
        ? "FM " + (r.FrequencyHz / 1e6).ToString("0.0#", CultureInfo.InvariantCulture)
        : "DAB+ " + r.Label;

    private static async Task<List<RadioStationSummary>> Stations(ClaimsPrincipal principal, StroopwafelCastDbContext db, RadioHub hub, CancellationToken ct) =>
        await SummariesAsync(db, hub, db.RadioStations.Where(s => !s.Hidden), principal.GetUserId(), ct);

    private static async Task<Results<Ok<RadioPlayInfo>, NotFound, ProblemHttpResult>> Play(
        Guid id, string? viewer, StroopwafelCastDbContext db, RadioHub hub, LiveProxyTokens tokens, HttpContext http, CancellationToken ct)
    {
        if (await StationInfoAsync(db, id, ct) is not { } found) return TypedResults.NotFound();
        try
        {
            await hub.StartOrJoinAsync(found.Info, LiveTvProxyEndpoint.Viewer(http, viewer), ct);
        }
        catch (Exception ex) when (Problem(ex) is { } problem)
        {
            return problem;
        }
        var playlist = tokens.UrlFor(id, new Uri($"radio://{id:N}/{HlsFfmpeg.PlaylistName}"))!;
        if (LiveTvProxyEndpoint.IsPlayerId(viewer)) playlist += $"?viewer={viewer}";
        return TypedResults.Ok(new RadioPlayInfo(Summary(found.Station, found.Receptions, hub), playlist));
    }

    internal sealed record StationToPlay(RadioStation Station, List<RadioReception> Receptions, RadioStationInfo Info);

    /// <summary>A visible station and what <see cref="RadioHub"/> needs to play it (also music apps' stream links).</summary>
    internal static async Task<StationToPlay?> StationInfoAsync(StroopwafelCastDbContext db, Guid id, CancellationToken ct)
    {
        var row = await db.RadioStations.AsNoTracking().Where(s => s.Id == id && !s.Hidden)
            .Select(s => new Row(s,
                db.M3uSources.Where(p => p.Id == s.M3uSourceId).Select(p => p.UserAgent).FirstOrDefault(),
                db.M3uSources.Where(p => p.Id == s.M3uSourceId).Select(p => p.Referrer).FirstOrDefault(),
                db.RadioTunerSources.Where(t => t.Id == s.RadioTunerSourceId).Select(t => t.DeviceKey).FirstOrDefault(),
                db.M3uSources.Any(p => p.Id == s.M3uSourceId && p.AtHome == true)))
            .FirstOrDefaultAsync(ct);
        if (row is null) return null;
        var s = row.Station;
        var receptions = await db.RadioReceptions.AsNoTracking().Where(r => r.StationId == id).ToListAsync(ct);
        // The tuner's other FM stations: a window placed to hold several can play them at the same time.
        var neighbours = s.RadioTunerSourceId is { } tuner
            ? await db.RadioReceptions.Where(r => r.Band == RadioBand.Fm)
                .Join(db.RadioStations.Where(x => x.RadioTunerSourceId == tuner && !x.Hidden), r => r.StationId, x => x.Id, (r, _) => r.FrequencyHz)
                .ToListAsync(ct)
            : [];
        var info = new RadioStationInfo(s.Id, s.Name, s.RadioTunerSourceId is null ? s.StreamUrl : null, s.UserAgent ?? row.SourceUserAgent,
            s.Referrer ?? row.SourceReferrer, row.DeviceKey, s.ServiceId, s.PreferFm,
            receptions.Select(r => new RadioReceptionInfo(r.Band, r.FrequencyHz, r.Label, r.EnsembleId, r.Quality, r.SignalDb)).ToList(), neighbours, row.AtHome);
        return new StationToPlay(s, receptions, info);
    }

    /// <summary>Why a station can't play, as a problem whose title the player shows.</summary>
    internal static ProblemHttpResult? Problem(Exception ex) => ex switch
    {
        RadioTunerBusyException => TypedResults.Problem(statusCode: StatusCodes.Status503ServiceUnavailable, title: ex.Message),
        StationUnavailableException or ChannelUnavailableException => TypedResults.Problem(statusCode: StatusCodes.Status502BadGateway, title: ex.Message),
        _ => null,
    };

    private static RadioNowResponse NowPlaying(Guid id, RadioHub hub, TimeProvider time)
    {
        var now = hub.NowPlayingOf(id);
        // A reading stops counting once the stick stops playing the station (nothing updates it any more).
        var signal = now?.Signal is { } s && time.GetUtcNow().UtcDateTime - s.At < TimeSpan.FromSeconds(10) ? s.Level : null;
        return new RadioNowResponse(now?.Entries.Select(e => new NowPlayingItem(e.At, e.Text)).ToList() ?? [], now?.Slide?.Hash, signal);
    }

    private static Results<FileContentHttpResult, NotFound> Slide(Guid id, RadioHub hub, HttpContext http)
    {
        if (hub.NowPlayingOf(id)?.Slide is not { } slide) return TypedResults.NotFound();
        http.Response.Headers.CacheControl = "private, max-age=3600"; // the hash is in the URL
        http.Response.Headers.XContentTypeOptions = "nosniff";
        return TypedResults.File(slide.Bytes, slide.ContentType);
    }

    // ---- Admin ----------------------------------------------------------------------------------------------------

    private static async Task<RadioSourcesResponse> Sources(StroopwafelCastDbContext db, LiveTvQueue queue, RadioQueue radioQueue, RadioPool pool,
        RadioLogoCollector logos, CancellationToken ct)
    {
        var playlists = (await db.M3uSources.AsNoTracking().Where(s => s.Purpose == SourcePurpose.Radio).OrderBy(s => s.CreatedAt).ToListAsync(ct))
            .Select(p => LiveTvEndpoints.ToResponse(p, queue)).ToList();
        var bands = (await db.RadioStations.Where(s => s.RadioTunerSourceId != null)
                .Join(db.RadioReceptions, s => s.Id, r => r.StationId, (s, r) => new { Tuner = s.RadioTunerSourceId, r.Band, s.Id }).Distinct()
                .GroupBy(r => new { r.Tuner, r.Band }).Select(g => new { g.Key, Count = g.Count() }).ToListAsync(ct))
            .ToDictionary(g => (g.Key.Tuner, g.Key.Band), g => g.Count);
        var tuners = (await db.RadioTunerSources.AsNoTracking().OrderBy(t => t.CreatedAt).ToListAsync(ct))
            .Select(t => TunerResponse(t, radioQueue, pool, bands.GetValueOrDefault((t.Id, RadioBand.Fm)), bands.GetValueOrDefault((t.Id, RadioBand.Dab)),
                logos.IsCollecting(t.Id))).ToList();
        return new RadioSourcesResponse(playlists, tuners, playlists.Any(p => p.Refreshing) || tuners.Any(t => t.Scanning));
    }

    private static RadioTunerResponse TunerResponse(RadioTunerSource t, RadioQueue queue, RadioPool pool, int fm = 0, int dab = 0, bool logos = false) => new(
        t.Id, t.Name, t.DeviceKey, t.DeviceName, pool.IsConnected(t.DeviceKey), t.ScanFm, t.ScanDab, t.StationCount, t.LastScanAt, t.LastError,
        queue.IsScanning(t.Id), queue.Progress(t.Id), RadioStore.Summary(t.ScanSummaryJson), pool.Describe(t.DeviceKey),
        NetworkStick.Address(t.DeviceKey), fm, dab, logos, t.AlwaysOn, NetworkStick.KindOf(t.DeviceKey));

    /// <summary>Whether a radio is shared at an address; its key is what a radio tuner is then added (or moved) with.</summary>
    private static async Task<Results<Ok<RadioDeviceResponse>, ValidationProblem>> CheckNetworkStick(
        NetworkStickRequest request, StroopwafelCastDbContext db, RadioPool pool, CancellationToken ct)
    {
        static ValidationProblem No(string why) => TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["address"] = [why] });
        var program = request.Program ?? NetworkStickKind.RtlTcp;
        if (NetworkStick.KeyOf(request.Address, program) is not { } key)
            return No($"An address like 192.168.1.20, or with a port: 192.168.1.20:{NetworkStick.DefaultPort(program)}.");
        if (await db.RadioTunerSources.AnyAsync(t => t.DeviceKey == key, ct)) return No("That radio tuner is added already.");
        try
        {
            return TypedResults.Ok(new RadioDeviceResponse(key, NetworkStick.Device(key).Name, false, false, await pool.CheckAsync(key)));
        }
        catch (RadioTunerException ex)
        {
            return No(ex.Message);
        }
    }

    private static async Task<Results<Created<RadioTunerResponse>, ValidationProblem>> CreateTuner(
        RadioTunerRequest request, StroopwafelCastDbContext db, RadioPool pool, RadioQueue queue, CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        var device = NetworkStick.IsKey(request.DeviceKey) ? NetworkStick.Device(request.DeviceKey!)
            : pool.Discover().FirstOrDefault(d => d.Key == request.DeviceKey);
        if (device is null) errors["deviceKey"] = ["That radio tuner isn't connected."];
        else if (await db.RadioTunerSources.AnyAsync(t => t.DeviceKey == device.Key, ct)) errors["deviceKey"] = ["That radio tuner is added already."];
        var name = (request.Name ?? "").Trim();
        if (name.Length is 0 or > 128) errors["name"] = ["A name of 1 to 128 characters."];
        var fm = request.Fm ?? true;
        var dab = request.Dab ?? true;
        if (!fm && !dab) errors["dab"] = ["Pick FM, DAB+ or both."];
        if (errors.Count > 0) return TypedResults.ValidationProblem(errors);
        var source = new RadioTunerSource { Name = name, DeviceKey = device!.Key, DeviceName = device.Name, ScanFm = fm, ScanDab = dab, AlwaysOn = request.AlwaysOn ?? false };
        db.RadioTunerSources.Add(source);
        await db.SaveChangesAsync(ct);
        queue.Enqueue(source.Id);
        return TypedResults.Created($"/api/radio/tuners/{source.Id}", TunerResponse(source, queue, pool));
    }

    private static async Task<Results<Ok<RadioTunerResponse>, NotFound, ValidationProblem>> UpdateTuner(
        Guid id, RadioTunerRequest request, StroopwafelCastDbContext db, RadioPool pool, RadioQueue queue, RadioKeeper keeper, CancellationToken ct)
    {
        var source = await db.RadioTunerSources.FirstOrDefaultAsync(t => t.Id == id, ct);
        if (source is null) return TypedResults.NotFound();
        if (request.Name is { } name)
        {
            name = name.Trim();
            if (name.Length is 0 or > 128)
                return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["name"] = ["A name of 1 to 128 characters."] });
            source.Name = name;
        }
        // A radio on another device can get another address; it stays the same tuner, shared by the same program.
        if (request.DeviceKey is { } key && key != source.DeviceKey && NetworkStick.IsKey(key) && NetworkStick.KindOf(key) == NetworkStick.KindOf(source.DeviceKey))
        {
            if (await db.RadioTunerSources.AnyAsync(t => t.DeviceKey == key, ct))
                return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["address"] = ["That radio tuner is added already."] });
            (source.DeviceKey, source.DeviceName) = (key, NetworkStick.Device(key).Name);
        }
        var bands = (request.Fm ?? source.ScanFm, request.Dab ?? source.ScanDab);
        if (!bands.Item1 && !bands.Item2)
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["dab"] = ["Pick FM, DAB+ or both."] });
        var rescan = bands != (source.ScanFm, source.ScanDab);
        (source.ScanFm, source.ScanDab) = bands;
        source.AlwaysOn = request.AlwaysOn ?? source.AlwaysOn;
        await db.SaveChangesAsync(ct);
        keeper.Changed();
        if (rescan) queue.Enqueue(source.Id);
        return TypedResults.Ok(TunerResponse(source, queue, pool));
    }

    /// <summary>
    /// What a tuner's scan found (so far), to pick from, without what is too weak to listen to; not found once some were added or
    /// the list was closed.
    /// </summary>
    private static async Task<Results<Ok<RadioScanResponse>, NotFound>> Scan(
        Guid id, StroopwafelCastDbContext db, RadioQueue queue, RadioFinds finds, CancellationToken ct)
    {
        var scanning = queue.IsScanning(id);
        if (finds.Look(id, scanning) is not { } found) return TypedResults.NotFound();
        var existing = await db.RadioStations.AsNoTracking().Where(s => s.RadioTunerSourceId == id).ToListAsync(ct);
        var matches = RadioStore.Match(existing, found.Stations);
        var stations = found.Stations.Select((s, i) => new RadioFoundStation(s.Key, s.Name, s.Group,
            s.Receptions.Where(r => r.Plays).OrderBy(r => r.Band).Select(r => new RadioReceptionResponse(r.Band, r.Label, r.FrequencyHz, r.EnsembleLabel,
                r.Band == RadioBand.Dab ? SignalBars.Dab(r.SignalDb) : SignalBars.Fm(r.SignalDb), r.Quality)).ToList(),
            matches[i] is not null)).Where(s => s.Receptions.Count > 0).ToList();
        return TypedResults.Ok(new RadioScanResponse(scanning, found.Complete || !scanning, queue.Progress(id), stations, found.TooWeak,
            found.Problem ?? (stations.Count == 0 && found.Stations.Count > 0 ? "Every station is too weak." : null)));
    }

    private static async Task<Results<NoContent, NotFound, ValidationProblem>> AddStations(
        Guid id, AddStationsRequest request, StroopwafelCastDbContext db, RadioQueue queue, RadioFinds finds, RadioStore store,
        RadioLogoCollector logos, CancellationToken ct)
    {
        if (request.Stations is not { Count: > 0 } stations) return Invalid("stations", "Pick at least one station.");
        if (!await db.RadioTunerSources.AnyAsync(t => t.Id == id, ct)) return TypedResults.NotFound();
        await queue.FinishAsync(id, ct);
        if (!await store.AddAsync(id, stations.ToHashSet(), ct)) return Invalid("stations", "The scan is too long ago. Scan again.");
        finds.Drop(id);
        await logos.CollectAsync(id, ct);
        return TypedResults.NoContent();
    }

    private static async Task<Results<NoContent, NotFound>> DeleteTuner(
        Guid id, StroopwafelCastDbContext db, RadioQueue queue, RadioFinds finds, LiveTvQueue writer, RadioHub hub, CancellationToken ct)
    {
        finds.Drop(id);
        await queue.CancelAsync(id);
        await writer.CancelAsync(id);
        await hub.StopAsync(await db.RadioStations.Where(s => s.RadioTunerSourceId == id).Select(s => s.Id).ToListAsync(ct), "its tuner was removed");
        // Stations, their receptions and logos go with it through database cascades.
        var deleted = await db.RadioTunerSources.Where(t => t.Id == id).ExecuteDeleteAsync(ct);
        return deleted == 0 ? TypedResults.NotFound() : TypedResults.NoContent();
    }

    private static async Task<List<AdminRadioStation>> AdminStations(StroopwafelCastDbContext db, RadioHub hub, CancellationToken ct)
    {
        var stations = await InOrder(db.RadioStations.AsNoTracking()).ToListAsync(ct);
        var receptions = (await db.RadioReceptions.AsNoTracking().ToListAsync(ct)).ToLookup(r => r.StationId);
        var playlists = await db.M3uSources.AsNoTracking().Where(s => s.Purpose == SourcePurpose.Radio).ToDictionaryAsync(s => s.Id, s => s.Name, ct);
        var tuners = await db.RadioTunerSources.AsNoTracking().ToDictionaryAsync(s => s.Id, s => s.Name, ct);
        var logos = (await db.Artwork.AsNoTracking().Where(a => a.RadioStationId != null).ToListAsync(ct)).ToLookup(a => a.RadioStationId!.Value);
        return stations.Select(s => new AdminRadioStation(s.Id, s.Name, s.NameLocked, s.Group, ItemQueries.Ref(s.LogoImageId, s.LogoImageHash),
            s.RadioTunerSourceId is null ? StationSource.Internet : StationSource.Tuner,
            s.M3uSourceId ?? s.RadioTunerSourceId!.Value,
            s.M3uSourceId is { } p ? playlists.GetValueOrDefault(p, "") : tuners.GetValueOrDefault(s.RadioTunerSourceId!.Value, ""),
            s.RadioTunerSourceId is null ? s.StreamUrl : null, s.ServiceId,
            receptions[s.Id].OrderBy(r => r.Band).Select(r => new RadioReceptionResponse(r.Band, r.Label, r.FrequencyHz, r.EnsembleLabel,
                r.SignalDb is not { } db ? null : r.Band == RadioBand.Dab ? SignalBars.Dab(db) : SignalBars.Fm(db), r.Quality)).ToList(),
            s.PreferFm, s.Hidden, hub.IsStreaming(s.Id), s.SourceName, s.SourceGroup, logos[s.Id].Any(ChannelLogos.IsChosen),
            ChannelEdits.OwnLogo(logos[s.Id]))).ToList();
    }

    /// <summary>Moves a station right after another (or first) in the admin's order, which then covers every station.</summary>
    private static async Task<Results<NoContent, NotFound, ValidationProblem>> MoveStation(
        Guid id, MoveRequest request, StroopwafelCastDbContext db, CancellationToken ct)
    {
        var stations = await InOrder(db.RadioStations).ToListAsync(ct);
        if (stations.All(s => s.Id != id)) return TypedResults.NotFound();
        if (DisplayOrder.Move(stations.Select(s => s.Id).ToList(), id, request.After) is not { } order)
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["after"] = ["That station doesn't exist."] });
        var byId = stations.ToDictionary(s => s.Id);
        for (var i = 0; i < order.Count; i++) byId[order[i]].DisplayOrder = i + 1;
        await db.SaveChangesAsync(ct);
        return TypedResults.NoContent();
    }

    private static async Task<Results<NoContent, NotFound, ValidationProblem>> UpdateStation(
        Guid id, UpdateRadioStationRequest request, StroopwafelCastDbContext db, RadioHub hub, RadioStore store, CancellationToken ct)
    {
        var station = await db.RadioStations.FirstOrDefaultAsync(s => s.Id == id, ct);
        if (station is null) return TypedResults.NotFound();
        if (request.Hidden is true && station.RadioTunerSourceId is not null)
        {
            // A tuner's station goes for good: a scan finds it again. A playlist's has to stay deleted over refreshes.
            await hub.StopAsync([id], "it was deleted");
            await store.DeleteAsync(id, ct);
            return TypedResults.NoContent();
        }
        if (request.Name is { } name)
        {
            if (name.Trim().Length > 256) return Invalid("name", "At most 256 characters.");
            (var shown, station.NameLocked) = ChannelEdits.Text(name, station.SourceName, station.Name);
            station.Name = shown!;
        }
        if (request.Group is { } group)
        {
            if (group.Trim().Length > 256) return Invalid("group", "At most 256 characters.");
            (station.Group, station.GroupLocked) = ChannelEdits.Text(group, station.SourceGroup, null);
        }
        if (request.Hidden is { } hidden) station.Hidden = hidden;
        if (request.PreferFm is { } preferFm) station.PreferFm = preferFm;
        await db.SaveChangesAsync(ct);
        if (station.Hidden) await hub.StopAsync([station.Id], "it was deleted");
        return TypedResults.NoContent();
    }

    /// <summary>The logo an admin chose (the request body: a picture Skia reads, up to 20 MB), over the station's own.</summary>
    private static async Task<Results<NoContent, NotFound, ValidationProblem>> SetLogo(
        Guid id, HttpRequest http, StroopwafelCastDbContext db, ChannelLogos logos, CancellationToken ct)
    {
        var station = await db.RadioStations.FirstOrDefaultAsync(s => s.Id == id, ct);
        if (station is null) return TypedResults.NotFound();
        var (logo, problem) = await ChannelEdits.ChooseLogoAsync(http, db, logos, a => a.RadioStationId == id,
            hash => new Artwork { RadioStationId = id, Kind = ArtKind.Logo, Source = ArtworkSource.Stored, Hash = hash }, ct);
        if (logo is null) return Invalid("image", problem!);
        station.LogoImageId = logo.Id;
        station.LogoImageHash = logo.Hash;
        await db.SaveChangesAsync(ct);
        return TypedResults.NoContent();
    }

    private static async Task<Results<NoContent, NotFound>> RemoveLogo(Guid id, StroopwafelCastDbContext db, CancellationToken ct)
    {
        var station = await db.RadioStations.FirstOrDefaultAsync(s => s.Id == id, ct);
        if (station is null) return TypedResults.NotFound();
        var own = await ChannelEdits.OwnLogoAsync(db, a => a.RadioStationId == id, ct);
        station.LogoImageId = own?.Id;
        station.LogoImageHash = own?.Hash;
        await db.SaveChangesAsync(ct);
        return TypedResults.NoContent();
    }

    private static ValidationProblem Invalid(string field, string message) =>
        TypedResults.ValidationProblem(new Dictionary<string, string[]> { [field] = [message] });
}

public sealed record RadioSourcesResponse(IReadOnlyList<PlaylistResponse> Playlists, IReadOnlyList<RadioTunerResponse> Tuners, bool Busy);
