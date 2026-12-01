using System.Security.Claims;
using StroopwafelCast.Api.Auth;
using StroopwafelCast.Api.Infrastructure;
using StroopwafelCast.Core.Data;
using StroopwafelCast.Core.Entities;
using StroopwafelCast.Core.Images;
using StroopwafelCast.Core.Libraries;
using StroopwafelCast.Core.LiveTv;
using StroopwafelCast.Core.LiveTv.Tuners;
using StroopwafelCast.Core.Recordings;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;

namespace StroopwafelCast.Api.Endpoints;

/// <summary>
/// TV recordings: what's recorded and scheduled (everyone sees all of them: one household DVR), recording a programme
/// from the guide, stopping, cancelling and deleting (the one who scheduled it, or an admin), and the recorder's
/// settings (admins).
/// </summary>
public static class RecordingEndpoints
{
    public static void MapRecordingEndpoints(this IEndpointRouteBuilder api)
    {
        var group = api.MapGroup("/recordings").WithTags("Recordings").RequireAuthorization();
        group.MapGet("/", ListAsync);
        group.MapPost("/", ScheduleAsync);
        group.MapPost("/{id:guid}/stop", StopAsync);
        group.MapDelete("/{id:guid}", DeleteAsync);
        group.MapGet("/{id:guid}/image", ImageAsync);
        group.MapGet("/rules", RulesAsync);
        group.MapPost("/rules", CreateRuleAsync);
        group.MapPut("/rules/{id:guid}", UpdateRuleAsync);
        group.MapDelete("/rules/{id:guid}", DeleteRuleAsync);

        var admin = api.MapGroup("/admin/recorder").WithTags("Recordings").RequireAuthorization(Policies.Admin);
        admin.MapGet("/", GetSettingsAsync);
        admin.MapPut("/", SaveSettingsAsync);
    }

    public enum RecordingList
    {
        Recorded,
        Scheduled,
    }

    // ---- Lists -------------------------------------------------------------------------------------------------------

    /// <summary>Recorded (done or failed, newest first) or scheduled (waiting or recording now, soonest first).</summary>
    private static async Task<List<RecordingResponse>> ListAsync(
        RecordingList state, ClaimsPrincipal principal, StroopwafelCastDbContext db, RecorderSettingsStore settingsStore, TunerPool pool, CancellationToken ct)
    {
        var query = db.Recordings.AsNoTracking().Where(r => r.DeletedAt == null);
        query = state == RecordingList.Scheduled
            ? query.Where(r => r.Status == RecordingStatus.Scheduled || r.Status == RecordingStatus.Recording).OrderBy(r => r.ProgrammeStartUtc)
            : query.Where(r => r.Status == RecordingStatus.Done || r.Status == RecordingStatus.Failed).OrderByDescending(r => r.ProgrammeStartUtc);
        var rows = await query.ToListAsync(ct);
        return await ResponsesAsync(db, rows, principal, settingsStore, pool, conflicts: state == RecordingList.Scheduled, ct);
    }

    private static async Task<List<RecordingResponse>> ResponsesAsync(StroopwafelCastDbContext db, List<Recording> rows, ClaimsPrincipal principal,
        RecorderSettingsStore settingsStore, TunerPool pool, bool conflicts, CancellationToken ct)
    {
        var userId = principal.GetUserId();
        var settings = await settingsStore.GetAsync(ct);
        var itemIds = rows.Where(r => r.ItemId != null).Select(r => r.ItemId!.Value).ToList();
        var items = itemIds.Count == 0
            ? new Dictionary<Guid, ItemSummary>()
            : (await ItemQueries.SummariesAsync(db, db.Items.AsNoTracking().Where(i => itemIds.Contains(i.Id)), userId, ct)).ToDictionary(i => i.Id);
        var channelIds = rows.Where(r => r.ChannelId != null).Select(r => r.ChannelId!.Value).Distinct().ToList();
        var channels = await db.TvChannels.AsNoTracking().Where(c => channelIds.Contains(c.Id))
            .Select(c => new { c.Id, c.Number, c.LogoImageId, c.LogoImageHash }).ToDictionaryAsync(c => c.Id, ct);
        var userIds = rows.Where(r => r.CreatedByUserId != null).Select(r => r.CreatedByUserId!.Value).Distinct().ToList();
        var users = await db.Users.AsNoTracking().Where(u => userIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.DisplayName, ct);
        var conflicting = conflicts ? await ConflictsAsync(db, rows, pool, ct) : [];
        return rows.Select(r =>
        {
            var (from, until) = Window(r, settings);
            var item = r.ItemId is { } itemId ? items.GetValueOrDefault(itemId) : null;
            var channel = r.ChannelId is { } channelId ? channels.GetValueOrDefault(channelId) : null;
            return new RecordingResponse(r.Id, r.RuleId, r.ChannelId, r.ChannelName, channel?.Number, ItemQueries.Ref(channel?.LogoImageId, channel?.LogoImageHash),
                r.Title, r.SubTitle, r.Description, r.Season, r.Episode, r.ProgrammeStartUtc, r.ProgrammeEndUtc, from, until, r.Status, r.Format, r.Complete,
                r.Problem, r.Bytes, item is null ? null : r.ItemId, item?.Primary, r.ImageUrl is not null, item?.Played ?? false, item?.PositionTicks,
                item?.Progress, item?.RuntimeTicks, conflicting.Contains(r.Id), r.CreatedByUserId == userId,
                r.CreatedByUserId is { } by ? users.GetValueOrDefault(by) : null);
        }).ToList();
    }

    private static (DateTime From, DateTime Until) Window(Recording r, RecorderSettings settings) =>
        RecordingRules.Padded(r.ProgrammeStartUtc, r.ProgrammeEndUtc, r.PaddingBeforeMinutes ?? settings.PaddingBeforeMinutes,
            r.PaddingAfterMinutes ?? settings.PaddingAfterMinutes);

    /// <summary>
    /// The waiting recordings whose programmes won't all fit: more multiplexes than a stick has tuners, or channels than
    /// a playlist allows, at once (padding doesn't count: a recording past its programme gives its tuner up).
    /// </summary>
    private static async Task<HashSet<Guid>> ConflictsAsync(StroopwafelCastDbContext db, List<Recording> rows, TunerPool pool, CancellationToken ct)
    {
        var channelIds = rows.Where(r => r.ChannelId != null).Select(r => r.ChannelId!.Value).ToHashSet();
        if (channelIds.Count < 2) return [];
        var resources = await RecordingResources.LoadAsync(db, pool, channelIds, ct);
        return RecordingConflicts.Find(rows.Select(r => RecordingResources.Item(r.Id, r.ChannelId, r.ProgrammeStartUtc, r.ProgrammeEndUtc, resources))
            .OfType<ConflictItem>().ToList());
    }

    // ---- Scheduling, stopping, deleting -----------------------------------------------------------------------------

    private static async Task<Results<Created<RecordingResponse>, NotFound, ProblemHttpResult>> ScheduleAsync(
        ScheduleRecordingRequest request, ClaimsPrincipal principal, StroopwafelCastDbContext db, RecorderSettingsStore settingsStore, TunerPool pool,
        Recorder recorder, TimeProvider time, CancellationToken ct)
    {
        var programme = await db.Programmes.AsNoTracking().FirstOrDefaultAsync(p => p.Id == request.ProgrammeId, ct);
        var channel = await db.TvChannels.AsNoTracking().FirstOrDefaultAsync(c => c.Id == request.ChannelId, ct);
        if (programme is null || channel is null || channel.EpgSourceId != programme.EpgSourceId || channel.XmltvId != programme.XmltvId)
            return TypedResults.NotFound();
        if (programme.EndUtc <= time.GetUtcNow().UtcDateTime)
            return TypedResults.Problem(statusCode: StatusCodes.Status400BadRequest, title: "This programme has ended.");
        if (channel.TunerSourceId is null && (channel.SniffedKind ?? channel.Kind) == ChannelKind.Unsupported)
            return TypedResults.Problem(statusCode: StatusCodes.Status400BadRequest, title: "This channel can't be recorded.");
        var titleKey = RecordingRules.TitleKey(programme.Title);
        if (await db.Recordings.AnyAsync(r => r.ChannelId == channel.Id && r.ProgrammeStartUtc == programme.StartUtc && r.TitleKey == titleKey
                                              && (r.Status == RecordingStatus.Scheduled || r.Status == RecordingStatus.Recording), ct))
            return TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: "This programme is already being recorded.");

        var settings = await settingsStore.GetAsync(ct);
        var recording = RecordingRows.From(programme, channel.Id, channel.Name, settings.Format, principal.GetUserId(), time.GetUtcNow().UtcDateTime);
        db.Recordings.Add(recording);
        await db.SaveChangesAsync(ct);
        // Already on (or about to be): it starts now rather than at the recorder's next tick, and says so.
        var (from, _) = Window(recording, settings);
        if (from - RecorderService.Lead <= time.GetUtcNow().UtcDateTime && await recorder.StartAsync(recording.Id, ct))
            recording.Status = RecordingStatus.Recording;
        var response = (await ResponsesAsync(db, [recording], principal, settingsStore, pool, conflicts: false, ct)).Single();
        return TypedResults.Created($"/api/recordings/{recording.Id}", response);
    }

    private static bool MayChange(ClaimsPrincipal principal, Recording recording) =>
        principal.IsInRole(Roles.Admin) || recording.CreatedByUserId == principal.GetUserId();

    /// <summary>Stops a recording now and keeps what's there; a waiting one is cancelled.</summary>
    private static async Task<Results<NoContent, NotFound, ForbidHttpResult>> StopAsync(
        Guid id, ClaimsPrincipal principal, StroopwafelCastDbContext db, Recorder recorder, CancellationToken ct)
    {
        var recording = await db.Recordings.FirstOrDefaultAsync(r => r.Id == id, ct);
        if (recording is null) return TypedResults.NotFound();
        if (!MayChange(principal, recording)) return TypedResults.Forbid();
        if (recorder.IsRunning(id)) await recorder.StopAsync(id, "Stopped early.");
        else if (recording.Status == RecordingStatus.Scheduled) await CancelAsync(db, id, ct);
        return TypedResults.NoContent();
    }

    /// <summary>A waiting recording is cancelled (its row stays, so a series doesn't schedule it again); a recorded one is deleted with its file.</summary>
    private static async Task<Results<NoContent, NotFound, ForbidHttpResult, ProblemHttpResult>> DeleteAsync(
        Guid id, ClaimsPrincipal principal, StroopwafelCastDbContext db, Recorder recorder, TimeProvider time, ILogger<Recorder> logger, CancellationToken ct)
    {
        var recording = await db.Recordings.FirstOrDefaultAsync(r => r.Id == id && r.DeletedAt == null, ct);
        if (recording is null) return TypedResults.NotFound();
        if (!MayChange(principal, recording)) return TypedResults.Forbid();
        if (recording.Status == RecordingStatus.Recording || recorder.IsRunning(id))
            return TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: "It's recording now: stop it first.");
        if (recording.Status == RecordingStatus.Scheduled)
        {
            await CancelAsync(db, id, ct);
            return TypedResults.NoContent();
        }
        if (await RecordingLibrary.DeleteAsync(db, recording, time.GetUtcNow().UtcDateTime, ct) is { } error)
        {
            logger.LogWarning("Could not delete the recording {Title}: {Message}", recording.Title, error);
            return TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: $"The file couldn't be deleted: {error}");
        }
        return TypedResults.NoContent();
    }

    private static Task<int> CancelAsync(StroopwafelCastDbContext db, Guid id, CancellationToken ct) =>
        db.Recordings.Where(r => r.Id == id && r.Status == RecordingStatus.Scheduled)
            .ExecuteUpdateAsync(u => u.SetProperty(r => r.Status, RecordingStatus.Cancelled), ct);

    /// <summary>The guide's picture of the programme (before the recording has its own), cached and resized here.</summary>
    private static async Task<Results<PhysicalFileHttpResult, NotFound>> ImageAsync(
        Guid id, int? w, StroopwafelCastDbContext db, ImageStore images, HttpContext http, CancellationToken ct)
    {
        var url = await db.Recordings.AsNoTracking().Where(r => r.Id == id).Select(r => r.ImageUrl).FirstOrDefaultAsync(ct);
        if (url is null || LiveTvHttp.AsUrl(url) is null) return TypedResults.NotFound();
        if (await images.GetProgrammeImageAsync(url, w, ct) is not ImageLookup.Found found) return TypedResults.NotFound();
        http.Response.Headers.CacheControl = "private, max-age=86400";
        return TypedResults.PhysicalFile(found.Path, "image/webp");
    }

    // ---- Series ------------------------------------------------------------------------------------------------------

    private static async Task<List<RecordingRuleResponse>> RulesAsync(ClaimsPrincipal principal, StroopwafelCastDbContext db, CancellationToken ct)
    {
        var rules = await db.RecordingRules.AsNoTracking().OrderBy(r => r.Title).ToListAsync(ct);
        return await RuleResponsesAsync(db, rules, principal, ct);
    }

    private static async Task<List<RecordingRuleResponse>> RuleResponsesAsync(StroopwafelCastDbContext db, List<RecordingRule> rules, ClaimsPrincipal principal,
        CancellationToken ct)
    {
        var userId = principal.GetUserId();
        var ids = rules.Select(r => r.Id).ToList();
        var recordings = await db.Recordings.AsNoTracking().Where(r => r.RuleId != null && ids.Contains(r.RuleId.Value) && r.DeletedAt == null
                                                                       && (r.Status == RecordingStatus.Scheduled || r.Status == RecordingStatus.Recording
                                                                           || r.Status == RecordingStatus.Done))
            .Select(r => new { RuleId = r.RuleId!.Value, r.Status, r.ProgrammeStartUtc })
            .ToListAsync(ct);
        var byRule = recordings.ToLookup(r => r.RuleId);
        var channelIds = rules.Where(r => r.ChannelId != null).Select(r => r.ChannelId!.Value).Distinct().ToList();
        var channels = await db.TvChannels.AsNoTracking().Where(c => channelIds.Contains(c.Id))
            .Select(c => new { c.Id, c.Name, c.LogoImageId, c.LogoImageHash }).ToDictionaryAsync(c => c.Id, ct);
        var userIds = rules.Where(r => r.CreatedByUserId != null).Select(r => r.CreatedByUserId!.Value).Distinct().ToList();
        var users = await db.Users.AsNoTracking().Where(u => userIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.DisplayName, ct);
        return rules.Select(r =>
        {
            var own = byRule[r.Id].ToList();
            var waiting = own.Where(x => x.Status != RecordingStatus.Done).ToList();
            var channel = r.ChannelId is { } channelId ? channels.GetValueOrDefault(channelId) : null;
            return new RecordingRuleResponse(r.Id, r.Title, r.AnyChannel, r.ChannelId, channel?.Name ?? r.ChannelName,
                ItemQueries.Ref(channel?.LogoImageId, channel?.LogoImageHash), channel is null, r.KeepLast, r.PaddingBeforeMinutes,
                r.PaddingAfterMinutes, r.SkipRepeats, waiting.Count, own.Count - waiting.Count,
                waiting.Count > 0 ? waiting.Min(x => x.ProgrammeStartUtc) : null, r.CreatedByUserId == userId,
                r.CreatedByUserId is { } by ? users.GetValueOrDefault(by) : null);
        }).ToList();
    }

    private static bool MayChange(ClaimsPrincipal principal, RecordingRule rule) =>
        principal.IsInRole(Roles.Admin) || rule.CreatedByUserId == principal.GetUserId();

    /// <summary>Records a programme's show from now on (each episode once unless asked otherwise); this airing is the one of its episode.</summary>
    private static async Task<Results<Created<RecordingRuleResponse>, NotFound, ProblemHttpResult>> CreateRuleAsync(
        CreateRecordingRuleRequest request, ClaimsPrincipal principal, StroopwafelCastDbContext db, RecordingScheduler scheduler, Recorder recorder,
        RecorderSettingsStore settingsStore, TimeProvider time, CancellationToken ct)
    {
        var programme = await db.Programmes.AsNoTracking().FirstOrDefaultAsync(p => p.Id == request.ProgrammeId, ct);
        var channel = await db.TvChannels.AsNoTracking().FirstOrDefaultAsync(c => c.Id == request.ChannelId, ct);
        if (programme is null || channel is null || channel.EpgSourceId != programme.EpgSourceId || channel.XmltvId != programme.XmltvId)
            return TypedResults.NotFound();
        if (channel.TunerSourceId is null && (channel.SniffedKind ?? channel.Kind) == ChannelKind.Unsupported)
            return TypedResults.Problem(statusCode: StatusCodes.Status400BadRequest, title: "This channel can't be recorded.");
        var titleKey = RecordingRules.TitleKey(programme.Title);
        if (await db.RecordingRules.AnyAsync(r => r.TitleKey == titleKey && (r.AnyChannel || request.AnyChannel || r.ChannelId == channel.Id), ct))
            return TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: "This show is already recorded as a series.");

        var rule = new RecordingRule
        {
            Title = programme.Title,
            TitleKey = titleKey,
            AnyChannel = request.AnyChannel,
            ChannelId = channel.Id,
            ChannelName = channel.Name,
            CreatedByUserId = principal.GetUserId(),
            CreatedAt = time.GetUtcNow().UtcDateTime,
        };
        db.RecordingRules.Add(rule);
        await db.SaveChangesAsync(ct);
        await scheduler.PlanAsync((rule.Id, programme.Id), ct);
        await StartDueAsync(db, rule.Id, recorder, settingsStore, time, ct);
        return TypedResults.Created($"/api/recordings/rules/{rule.Id}", (await RuleResponsesAsync(db, [rule], principal, ct)).Single());
    }

    /// <summary>A series' options; what it scheduled is planned again with them (airings skipped by hand stay skipped).</summary>
    private static async Task<Results<Ok<RecordingRuleResponse>, NotFound, ForbidHttpResult, ValidationProblem>> UpdateRuleAsync(
        Guid id, UpdateRecordingRuleRequest request, ClaimsPrincipal principal, StroopwafelCastDbContext db, RecordingScheduler scheduler, Recorder recorder,
        RecorderSettingsStore settingsStore, TimeProvider time, CancellationToken ct)
    {
        var rule = await db.RecordingRules.FirstOrDefaultAsync(r => r.Id == id, ct);
        if (rule is null) return TypedResults.NotFound();
        if (!MayChange(principal, rule)) return TypedResults.Forbid();
        var errors = new Dictionary<string, string[]>();
        if (request.KeepLast is < 1 or > 1000) errors["keepLast"] = ["Between 1 and 1000."];
        if (request.PaddingBeforeMinutes is < 0 or > 120) errors["paddingBeforeMinutes"] = ["Between 0 and 120 minutes."];
        if (request.PaddingAfterMinutes is < 0 or > 240) errors["paddingAfterMinutes"] = ["Between 0 and 240 minutes."];
        if (!request.AnyChannel && rule.ChannelId is null) errors["anyChannel"] = ["Its channel is gone: record it on any channel."];
        if (!request.AnyChannel && rule.ChannelId is { } channelId
            && await db.RecordingRules.AnyAsync(r => r.Id != id && r.TitleKey == rule.TitleKey && (r.AnyChannel || r.ChannelId == channelId), ct))
            errors["anyChannel"] = ["Another series records this show there."];
        if (request.AnyChannel && await db.RecordingRules.AnyAsync(r => r.Id != id && r.TitleKey == rule.TitleKey, ct))
            errors["anyChannel"] = ["Another series records this show: stop that one first."];
        if (errors.Count > 0) return TypedResults.ValidationProblem(errors);

        rule.AnyChannel = request.AnyChannel;
        rule.KeepLast = request.KeepLast;
        rule.PaddingBeforeMinutes = request.PaddingBeforeMinutes;
        rule.PaddingAfterMinutes = request.PaddingAfterMinutes;
        rule.SkipRepeats = request.SkipRepeats;
        await db.SaveChangesAsync(ct);
        await DropWaitingAsync(db, id, recorder, ct);
        await scheduler.PlanAsync(ct);
        await StartDueAsync(db, rule.Id, recorder, settingsStore, time, ct);
        return TypedResults.Ok((await RuleResponsesAsync(db, [rule], principal, ct)).Single());
    }

    /// <summary>Stops a series: what it scheduled goes, what it recorded (and is recording now) stays.</summary>
    private static async Task<Results<NoContent, NotFound, ForbidHttpResult>> DeleteRuleAsync(
        Guid id, ClaimsPrincipal principal, StroopwafelCastDbContext db, Recorder recorder, CancellationToken ct)
    {
        var rule = await db.RecordingRules.AsNoTracking().FirstOrDefaultAsync(r => r.Id == id, ct);
        if (rule is null) return TypedResults.NotFound();
        if (!MayChange(principal, rule)) return TypedResults.Forbid();
        await DropWaitingAsync(db, id, recorder, ct);
        await db.RecordingRules.Where(r => r.Id == id).ExecuteDeleteAsync(ct);
        return TypedResults.NoContent();
    }

    /// <summary>A series' recordings that haven't started (they're planned, not history: no row stays).</summary>
    private static Task<int> DropWaitingAsync(StroopwafelCastDbContext db, Guid ruleId, Recorder recorder, CancellationToken ct)
    {
        var running = recorder.Running.ToList();
        return db.Recordings.Where(r => r.RuleId == ruleId && r.Status == RecordingStatus.Scheduled && !running.Contains(r.Id)).ExecuteDeleteAsync(ct);
    }

    /// <summary>A series' airing that's on now (or about to be) starts at once, so the guide says so when the answer comes.</summary>
    private static async Task StartDueAsync(StroopwafelCastDbContext db, Guid ruleId, Recorder recorder, RecorderSettingsStore settingsStore, TimeProvider time,
        CancellationToken ct)
    {
        var settings = await settingsStore.GetAsync(ct);
        var now = time.GetUtcNow().UtcDateTime;
        var soon = now + RecorderService.Lead + TimeSpan.FromMinutes(240);
        var waiting = await db.Recordings.AsNoTracking().Where(r => r.RuleId == ruleId && r.Status == RecordingStatus.Scheduled && r.ProgrammeStartUtc <= soon)
            .ToListAsync(ct);
        foreach (var r in waiting.Where(r => Window(r, settings).From - RecorderService.Lead <= now))
            await recorder.StartAsync(r.Id, ct);
    }

    // ---- Settings (admin) --------------------------------------------------------------------------------------------

    private static async Task<RecorderSettingsResponse> GetSettingsAsync(RecorderSettingsStore store, IFreeSpace freeSpace, CancellationToken ct)
    {
        var settings = await store.GetAsync(ct);
        var folder = store.FolderOf(settings);
        var problem = store.Prepare(folder);
        return new RecorderSettingsResponse(settings.Folder, store.DefaultFolder, settings.PaddingBeforeMinutes, settings.PaddingAfterMinutes,
            settings.Policy, settings.MinFreeGb, settings.Format, problem is null ? freeSpace.AvailableBytes(folder) : null, problem);
    }

    private static async Task<Results<Ok<RecorderSettingsResponse>, ValidationProblem>> SaveSettingsAsync(
        RecorderSettingsRequest request, RecorderSettingsStore store, IFreeSpace freeSpace, StroopwafelCastDbContext db, CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        string? folder = null;
        if (!string.IsNullOrWhiteSpace(request.Folder))
        {
            folder = LibraryPaths.Normalize(request.Folder.Trim());
            if (!Path.IsPathFullyQualified(folder)) errors["folder"] = ["Enter a full path (starting with /)."];
            else if (LibraryPaths.Normalize(Path.GetFullPath(folder)) == LibraryPaths.Normalize(Path.GetFullPath(store.DefaultFolder))) folder = null;
            else
            {
                var libraries = await db.LibraryFolders.AsNoTracking().Where(f => f.Library.Type != LibraryType.Recordings)
                    .Select(f => new { f.Path, LibraryName = f.Library.Name }).ToListAsync(ct);
                if (libraries.FirstOrDefault(l => LibraryPaths.Overlap(LibraryPaths.Normalize(l.Path), folder)) is { } clash)
                    errors["folder"] = [$"Overlaps with {clash.Path} in the library \"{clash.LibraryName}\": media folders are only read."];
                else if (store.Prepare(folder) is { } problem) errors["folder"] = [problem];
            }
        }
        if (request.PaddingBeforeMinutes is < 0 or > 120) errors["paddingBeforeMinutes"] = ["Between 0 and 120 minutes."];
        if (request.PaddingAfterMinutes is < 0 or > 240) errors["paddingAfterMinutes"] = ["Between 0 and 240 minutes."];
        if (request.MinFreeGb is < 0 or > 100_000) errors["minFreeGb"] = ["Between 0 and 100000 GB."];
        if (errors.Count > 0) return TypedResults.ValidationProblem(errors);
        await store.SaveAsync(new RecorderSettings(folder, request.PaddingBeforeMinutes, request.PaddingAfterMinutes, request.Policy, request.MinFreeGb,
            request.Format), ct);
        return TypedResults.Ok(await GetSettingsAsync(store, freeSpace, ct));
    }
}
