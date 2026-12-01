using StroopwafelCast.Core.Data;
using StroopwafelCast.Core.Entities;
using StroopwafelCast.Core.LiveTv;
using StroopwafelCast.Core.LiveTv.Tuners;
using StroopwafelCast.Core.Recordings;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;

namespace StroopwafelCast.Api.Endpoints;

/// <summary>Administration of TV tuners: the devices on this server, adding one (and scanning it), rescans, removal.</summary>
public static class TunerEndpoints
{
    /// <summary>About how long a scan holds the tuners (a full one takes a few minutes).</summary>
    private static readonly TimeSpan ScanTakes = TimeSpan.FromMinutes(15);

    public static void MapTunerEndpoints(this RouteGroupBuilder admin)
    {
        admin.MapGet("/tuners/devices", Devices);
        admin.MapPost("/tuners", Create);
        admin.MapPut("/tuners/{id:guid}", Update);
        admin.MapDelete("/tuners/{id:guid}", Delete);
        admin.MapPost("/tuners/{id:guid}/scan", Scan);
        admin.MapPost("/tuners/{id:guid}/stop-scan", (Guid id, TunerQueue queue) =>
        {
            queue.StopScan(id);
            return TypedResults.NoContent();
        });
    }

    /// <summary>Looks again (a stick plugged in a moment ago shows up), with what's already added.</summary>
    private static async Task<List<TunerDeviceResponse>> Devices(TunerPool pool, StroopwafelCastDbContext db, CancellationToken ct)
    {
        var devices = pool.Discover();
        var added = await db.TunerSources.AsNoTracking().Select(s => new { s.DeviceKey, s.Id }).ToListAsync(ct);
        return devices.Select(d => new TunerDeviceResponse(d.Key, d.Name, d.Tuners.Count, d.Systems, d.Error,
            added.FirstOrDefault(a => a.DeviceKey == d.Key)?.Id)).ToList();
    }

    private static async Task<Results<Created<TunerSourceResponse>, ValidationProblem>> Create(
        TunerSourceRequest request, StroopwafelCastDbContext db, TunerPool pool, TunerQueue queue, TunerHub hub, CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        var name = Name(request.Name, errors);
        var device = request.DeviceKey is { } key ? pool.Device(key) : null;
        if (device is null) errors["deviceKey"] = ["That TV tuner isn't connected."];
        else if (device.Error is { } problem) errors["deviceKey"] = [problem];
        else if (await db.TunerSources.AnyAsync(s => s.DeviceKey == device.Key, ct)) errors["deviceKey"] = ["That TV tuner is already added."];
        if (errors.Count > 0) return TypedResults.ValidationProblem(errors);

        var source = new TunerSource { Name = name, DeviceKey = device!.Key, DeviceName = device.Name };
        db.TunerSources.Add(source);
        await db.SaveChangesAsync(ct);
        pool.WarmUp(device.Key);
        queue.Enqueue(new TunerJob(TunerJobKind.Scan, source.Id));
        return TypedResults.Created($"/api/livetv/tuners/{source.Id}", await ResponseAsync(source, db, pool, queue, hub, ct));
    }

    private static async Task<Results<Ok<TunerSourceResponse>, NotFound, ValidationProblem>> Update(
        Guid id, TunerSourceRequest request, StroopwafelCastDbContext db, TunerPool pool, TunerQueue queue, TunerHub hub, CancellationToken ct)
    {
        var source = await db.TunerSources.FirstOrDefaultAsync(s => s.Id == id, ct);
        if (source is null) return TypedResults.NotFound();
        var errors = new Dictionary<string, string[]>();
        source.Name = Name(request.Name, errors);
        if (errors.Count > 0) return TypedResults.ValidationProblem(errors);
        await db.EpgSources.Where(g => g.TunerSourceId == id).ExecuteUpdateAsync(u => u.SetProperty(g => g.Name, TunerStore.GuideName(source.Name)), ct);
        await db.SaveChangesAsync(ct);
        return TypedResults.Ok(await ResponseAsync(source, db, pool, queue, hub, ct));
    }

    private static async Task<Results<NoContent, NotFound>> Delete(
        Guid id, StroopwafelCastDbContext db, TunerQueue queue, LiveTvQueue liveQueue, TunerHub hub, CancellationToken ct)
    {
        if (!await db.TunerSources.AnyAsync(s => s.Id == id, ct)) return TypedResults.NotFound();
        await queue.CancelAsync(id);
        await liveQueue.CancelAsync(id);
        var channels = await db.TvChannels.Where(c => c.TunerSourceId == id).Select(c => c.Id).ToListAsync(ct);
        await hub.StopAsync(channels, "its tuner was removed");
        // Playlist channels pinned to this tuner's guide go back to automatic, as when a guide is removed.
        var guides = await db.EpgSources.Where(g => g.TunerSourceId == id).Select(g => g.Id).ToListAsync(ct);
        await db.TvChannels.Where(c => c.OverrideEpgSourceId != null && guides.Contains(c.OverrideEpgSourceId.Value)).ExecuteUpdateAsync(u => u
            .SetProperty(c => c.GuideOverride, GuideOverride.Auto)
            .SetProperty(c => c.OverrideXmltvId, (string?)null), ct);
        // Channels, multiplexes, its guide and programmes go with it (database cascades).
        await db.TunerSources.Where(s => s.Id == id).ExecuteDeleteAsync(ct);
        liveQueue.Enqueue(new LiveTvJob(LiveTvJobKind.Remap));
        return TypedResults.NoContent();
    }

    private static async Task<Results<Accepted, NotFound, ProblemHttpResult>> Scan(Guid id, StroopwafelCastDbContext db, TunerPool pool, TunerQueue queue,
        RecorderSettingsStore recorderSettings, TimeProvider time, CancellationToken ct)
    {
        var source = await db.TunerSources.AsNoTracking().FirstOrDefaultAsync(s => s.Id == id, ct);
        if (source is null) return TypedResults.NotFound();
        if (pool.Device(source.DeviceKey) is null) return TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: "The TV stick isn't connected.");
        // A scan takes every free tuner for minutes: not while this stick records or is about to.
        var soon = time.GetUtcNow().UtcDateTime + ScanTakes + TimeSpan.FromMinutes((await recorderSettings.GetAsync(ct)).PaddingBeforeMinutes);
        if (await db.Recordings.AnyAsync(r => (r.Status == RecordingStatus.Recording || (r.Status == RecordingStatus.Scheduled && r.ProgrammeStartUtc < soon))
                                              && db.TvChannels.Any(c => c.Id == r.ChannelId && c.TunerSourceId == id), ct))
            return TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: "This TV tuner is recording or about to: scan once that's done.");
        queue.Enqueue(new TunerJob(TunerJobKind.Scan, id));
        return TypedResults.Accepted((string?)null);
    }

    private static string Name(string? name, Dictionary<string, string[]> errors)
    {
        var trimmed = name?.Trim() ?? "";
        if (trimmed.Length == 0) errors["name"] = ["Enter a name."];
        else if (trimmed.Length > 128) errors["name"] = ["At most 128 characters."];
        return trimmed;
    }

    public static async Task<List<TunerSourceResponse>> ResponsesAsync(StroopwafelCastDbContext db, TunerPool pool, TunerQueue queue, TunerHub hub, CancellationToken ct)
    {
        var sources = await db.TunerSources.AsNoTracking().OrderBy(s => s.CreatedAt).ToListAsync(ct);
        var result = new List<TunerSourceResponse>();
        foreach (var source in sources) result.Add(await ResponseAsync(source, db, pool, queue, hub, ct));
        return result;
    }

    private static async Task<TunerSourceResponse> ResponseAsync(TunerSource s, StroopwafelCastDbContext db, TunerPool pool, TunerQueue queue, TunerHub hub, CancellationToken ct)
    {
        var device = pool.Device(s.DeviceKey);
        var guide = await db.EpgSources.AsNoTracking().Where(g => g.TunerSourceId == s.Id).Select(g => (Guid?)g.Id).FirstOrDefaultAsync(ct);
        var channels = await db.TvChannels.AsNoTracking().Where(c => c.TunerSourceId == s.Id).Select(c => c.Id).ToListAsync(ct);
        var streams = hub.Streams().Where(st => channels.Contains(st.ChannelId)).ToList();
        var progress = queue.Progress(s.Id) is { } p
            ? new TunerScanProgress(p.Done, p.Total, p.Current,
                p.Found.Select(f => new TunerScanFound(f.Name, f.Frequency, f.Signal.StrengthDbm, f.Signal.StrengthPercent, f.Signal.CnrDb)).ToList())
            : null;
        var states = pool.Status(s.DeviceKey).Select(t => new TunerStateResponse(t.Index, t.State, t.Multiplex,
            t.Signal?.StrengthDbm, t.Signal?.StrengthPercent, t.Signal?.CnrDb)).ToList();
        return new TunerSourceResponse(s.Id, s.Name, s.DeviceKey, device?.Name ?? s.DeviceName, device is not null, device?.Tuners.Count ?? 0,
            s.ChannelCount, s.CreatedAt, s.LastScanAt, s.LastError, queue.IsScanning(s.Id), queue.IsGrabbing(s.Id), progress,
            TunerStore.Summary(s.ScanSummaryJson), states, guide, streams.Sum(st => st.DiskBytes));
    }
}
