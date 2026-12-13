using System.Globalization;
using System.Text.Json;
using StroopwafelCast.Core.Configuration;
using StroopwafelCast.Core.Data;
using StroopwafelCast.Core.Entities;
using StroopwafelCast.Core.Images;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace StroopwafelCast.Core.Import;

public enum ImportState
{
    Idle,
    Fetching,
    Previewed,
    Importing,
    Done,
    Failed,
}

/// <summary>Which person there becomes which user here (and their Plex Home PIN, when they have one: never kept).</summary>
public sealed record ImportUserMapping(string SourceUserId, Guid TargetUserId, string? Pin = null);

public sealed record ImportProgress(int Done, int Total, string? Current);

/// <summary>
/// One person's import: how many of their items matched, and what the merge does (a preview) or did (the report).
/// Each matched item counts once, under what it mostly changes.
/// </summary>
public sealed record ImportUserResult(
    string SourceUserName,
    Guid TargetUserId,
    string TargetUserName,
    int Items,
    int Matched,
    int NewPlays,
    int ResumePoints,
    int NewFavorites,
    int Updated,
    int Same,
    int Unmatched,
    bool Picture = false);

public sealed record ImportUnmatched(
    string SourceUserName,
    ImportItemKind Kind,
    string Title,
    int? Year,
    string? SeriesTitle,
    int? Season,
    int? Episode,
    string? Path,
    string Reason);

public sealed record ImportServerInfo(string Product, string Name, string Version, string Host);

public sealed record ImportStatus(
    ImportState State,
    string? Error,
    ImportServerInfo? Server,
    ImportProgress? Progress,
    IReadOnlyList<ImportUserResult> Users,
    IReadOnlyList<ImportUnmatched> Unmatched,
    DateTime? FinishedAt);

/// <summary>
/// The watch-history import (M11), one at a time, in the background: fetch and match (the preview: nothing is written),
/// then import. The API key or token lives only in the running fetch; the import works from what the preview fetched, merged
/// against the database as it is by then. The report stays (also across restarts, in <c>data/import</c>) until the
/// next import, so unmatched items can be fixed and the import run again.
/// </summary>
public sealed class WatchImporter : IDisposable
{
    private readonly IDbContextFactory<StroopwafelCastDbContext> _dbFactory;
    private readonly UserImages _images;
    private readonly ILogger<WatchImporter> _log;
    private readonly TimeProvider _time;
    private readonly string _reportFile;
    private readonly Lock _gate = new();

    private Job _job;

    public WatchImporter(IDbContextFactory<StroopwafelCastDbContext> dbFactory, UserImages images, StroopwafelCastPaths paths, ILogger<WatchImporter> log,
        TimeProvider time)
    {
        _dbFactory = dbFactory;
        _images = images;
        _log = log;
        _time = time;
        _reportFile = Path.Combine(paths.DataDir, "import", "report.json");
        _job = LoadReport() ?? new Job();
    }

    private sealed class Job
    {
        public ImportState State = ImportState.Idle;
        public string? Error;
        public ImportServerInfo? Server;
        public ImportProgress? Progress;
        public List<ImportUserResult> Users = [];
        public List<ImportUnmatched> Unmatched = [];
        public DateTime? FinishedAt;
        public List<UserPlan> Plans = [];
        public CancellationTokenSource Cts = new();
        public Task Running = Task.CompletedTask;
        public Func<Task>? OnDone;
    }

    /// <summary>One person's matched items (merged per item here) and the rest; their picture there when nobody chose one here.</summary>
    private sealed record UserPlan(ImportSourceUser Source, Guid TargetId, string TargetName, int Items, IReadOnlyList<PlannedItem> Matched,
        IReadOnlyList<ImportUnmatched> Unmatched, byte[]? Picture = null);

    private sealed record PlannedItem(Guid ItemId, ItemKind Kind, WatchData Data);

    public ImportStatus Status()
    {
        lock (_gate)
            return new ImportStatus(_job.State, _job.Error, _job.Server, _job.Progress, [.. _job.Users], [.. _job.Unmatched], _job.FinishedAt);
    }

    public bool IsBusy
    {
        get { lock (_gate) return _job.State is ImportState.Fetching or ImportState.Importing; }
    }

    /// <summary>Connect: the server, its users and libraries. Nothing is kept.</summary>
    public async Task<ImportServer> ConnectAsync(Func<CancellationToken, Task<IImportSource>> open, CancellationToken ct)
    {
        var source = await open(ct);
        var server = await source.ServerAsync(ct);
        _log.LogInformation("Import: connected to {Host} ({Product} {Version})", server.Host, server.Product, server.Version);
        return server;
    }

    /// <summary>
    /// Starts the preview: open the source, fetch every mapped person's data and match it. False while an import runs.
    /// <paramref name="onDone"/> runs once the import is done (a Plex sign-in ends there).
    /// </summary>
    public bool StartPreview(Func<CancellationToken, Task<IImportSource>> open, IReadOnlyList<ImportUserMapping> users, Func<Task>? onDone = null)
    {
        lock (_gate)
        {
            if (_job.State is ImportState.Fetching or ImportState.Importing)
                return false;
            _job.Cts.Cancel();
            var job = new Job { State = ImportState.Fetching, Progress = new ImportProgress(0, users.Count, null), OnDone = onDone };
            _job = job;
            job.Running = Task.Run(() => PreviewAsync(job, open, users, job.Cts.Token));
        }
        DeleteReport();
        return true;
    }

    /// <summary>Imports what the preview found. False unless a preview is ready.</summary>
    public bool StartImport()
    {
        lock (_gate)
        {
            if (_job.State != ImportState.Previewed)
                return false;
            var job = _job;
            job.State = ImportState.Importing;
            job.Progress = new ImportProgress(0, job.Plans.Count, null);
            job.Running = Task.Run(() => ImportAsync(job, job.Cts.Token));
            return true;
        }
    }

    /// <summary>Stops a running fetch and forgets the preview or report. False while importing: that finishes.</summary>
    public async Task<bool> ClearAsync()
    {
        Job old;
        lock (_gate)
        {
            old = _job;
            if (old.State == ImportState.Importing)
                return false;
            old.Cts.Cancel();
            _job = new Job();
        }
        try { await old.Running; } catch (OperationCanceledException) { }
        DeleteReport();
        return true;
    }

    /// <summary>Waits for the running fetch or import (tests).</summary>
    public Task WaitAsync()
    {
        lock (_gate) return _job.Running;
    }

    private async Task PreviewAsync(Job job, Func<CancellationToken, Task<IImportSource>> open, IReadOnlyList<ImportUserMapping> mappings, CancellationToken ct)
    {
        try
        {
            var client = await open(ct);
            var info = await client.ServerAsync(ct);
            lock (_gate) job.Server = new ImportServerInfo(info.Product, info.Name, info.Version, info.Host);

            await using var db = await _dbFactory.CreateDbContextAsync(ct);
            var targets = await db.Users.AsNoTracking().ToDictionaryAsync(u => u.Id, u => (u.DisplayName, u.ImageHash), ct);
            var matcher = await LoadMatcherAsync(db, ct);

            var plans = new List<UserPlan>();
            foreach (var (mapping, index) in mappings.Select((m, i) => (m, i)))
            {
                var source = info.Users.FirstOrDefault(u => u.Id == mapping.SourceUserId)
                             ?? throw new ImportException($"{info.Product} has no user {mapping.SourceUserId} any more.");
                if (!targets.TryGetValue(mapping.TargetUserId, out var target))
                    throw new ImportException($"The user for {source.Name} doesn't exist here any more.");
                if (source.Unavailable is { } why)
                    throw new ImportException($"{source.Name} can't be imported: {why}");
                lock (_gate) job.Progress = new ImportProgress(index, mappings.Count, source.Name);

                var data = await client.UserDataAsync(source, string.IsNullOrWhiteSpace(mapping.Pin) ? null : mapping.Pin.Trim(), ct);
                // Their picture there, only for someone without one here (an admin's choice is never replaced).
                var picture = target.ImageHash is null && await client.PictureAsync(source, ct) is { } bytes ? UserImages.Render(bytes) : null;
                plans.Add(Plan(matcher, source, mapping.TargetUserId, target.DisplayName, data) with { Picture = picture });
                _log.LogInformation("Import: {Count} items for {User} from {Host}", data.Items.Count, source.Name, info.Host);
            }

            var results = await ApplyAsync(plans, write: false, ct);
            lock (_gate)
            {
                job.Plans = plans;
                job.Users = results;
                job.Unmatched = [.. plans.SelectMany(p => p.Unmatched)];
                job.Progress = null;
                job.State = ImportState.Previewed;
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            Fail(job, ex, "fetching");
        }
    }

    private async Task ImportAsync(Job job, CancellationToken ct)
    {
        try
        {
            var results = await ApplyAsync(job.Plans, write: true, ct, (done, name) =>
            {
                lock (_gate) job.Progress = new ImportProgress(done, job.Plans.Count, name);
            });
            lock (_gate)
            {
                job.Users = results;
                job.Progress = null;
                job.FinishedAt = _time.GetUtcNow().UtcDateTime;
                job.State = ImportState.Done;
                job.Plans = [];
            }
            if (job.OnDone is { } onDone)
                _ = Task.Run(async () =>
                {
                    try { await onDone(); }
                    catch (Exception ex) { _log.LogWarning("Import: finishing up failed: {Message}", ex.Message); }
                }, CancellationToken.None);
            foreach (var r in results)
                _log.LogInformation("Import: {User} → {Target}: {Plays} played, {Resume} resume points, {Favorites} favourites, {Updated} updated, {Same} the same, {Unmatched} unmatched",
                    r.SourceUserName, r.TargetUserName, r.NewPlays, r.ResumePoints, r.NewFavorites, r.Updated, r.Same, r.Unmatched);
            SaveReport(Status());
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            Fail(job, ex, "importing");
        }
    }

    private void Fail(Job job, Exception ex, string doing)
    {
        if (ex is ImportException)
            _log.LogWarning("Import failed while {Doing}: {Message}", doing, ex.Message);
        else
            _log.LogError(ex, "Import failed while {Doing}", doing);
        lock (_gate)
        {
            job.State = ImportState.Failed;
            job.Error = ex is ImportException ? ex.Message : $"Something went wrong while {doing}: {ex.Message}";
            job.Progress = null;
            job.Plans = [];
        }
    }

    private static UserPlan Plan(WatchImportMatcher matcher, ImportSourceUser source, Guid targetId, string targetName, SourceUserData data)
    {
        var matched = new Dictionary<Guid, (ItemKind Kind, List<WatchData> Data)>();
        var unmatched = new List<ImportUnmatched>();
        foreach (var item in data.Items)
        {
            var match = matcher.Match(item, data.Series);
            if (match is { ItemId: { } id, Kind: { } kind })
            {
                if (!matched.TryGetValue(id, out var entry))
                    matched[id] = entry = (kind, []);
                entry.Data.Add(item.Data);
            }
            else
            {
                unmatched.Add(new ImportUnmatched(source.Name, item.Kind, item.Title, item.Year, item.SeriesTitle, item.Season, item.Episode,
                    item.Files.FirstOrDefault()?.Path ?? item.Path, match.Reason ?? "not found"));
            }
        }

        return new UserPlan(source, targetId, targetName, data.Items.Count,
            [.. matched.Select(m => new PlannedItem(m.Key, m.Value.Kind, WatchMerge.Combine(m.Value.Data)))],
            [.. unmatched.OrderBy(u => u.SeriesTitle ?? u.Title, StringComparer.OrdinalIgnoreCase).ThenBy(u => u.Season).ThenBy(u => u.Episode)]);
    }

    /// <summary>
    /// Merges each person's matched items into their data here and counts what changes; with <paramref name="write"/>,
    /// writes it: one transaction per person (SQLite's <c>BEGIN IMMEDIATE</c>, so playback progress reported meanwhile
    /// waits instead of being overwritten) and one UPSERT for every changed row.
    /// </summary>
    private async Task<List<ImportUserResult>> ApplyAsync(List<UserPlan> plans, bool write, CancellationToken ct, Action<int, string>? progress = null)
    {
        var results = new List<ImportUserResult>();
        var now = _time.GetUtcNow().UtcDateTime;
        foreach (var (plan, index) in plans.Select((p, i) => (p, i)))
        {
            progress?.Invoke(index, plan.Source.Name);
            await using var db = await _dbFactory.CreateDbContextAsync(ct);
            await using var tx = write ? await db.Database.BeginTransactionAsync(ct) : null;

            var ids = plan.Matched.Select(m => m.ItemId).ToList();
            var ours = (await db.UserItemData.AsNoTracking()
                    .Where(d => d.UserId == plan.TargetId && ids.Contains(d.ItemId))
                    .ToListAsync(ct))
                .ToDictionary(d => d.ItemId, UserDataState.From);

            var counts = new Dictionary<MergeChange, int>();
            var rows = new List<object>();
            foreach (var item in plan.Matched)
            {
                var current = ours.GetValueOrDefault(item.ItemId);
                var merged = WatchMerge.Merge(current, item.Data, item.Kind, now);
                var change = WatchMerge.Classify(current, merged);
                counts[change] = counts.GetValueOrDefault(change) + 1;
                if (merged is not null)
                    rows.Add(new
                    {
                        i = item.ItemId.ToString().ToUpperInvariant(),
                        p = merged.Played ? 1 : 0,
                        c = merged.PlayCount,
                        l = merged.LastPlayedAt?.ToString("yyyy-MM-dd HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture),
                        t = merged.PositionTicks,
                        f = merged.IsFavorite ? 1 : 0,
                    });
            }

            if (write && rows.Count > 0)
            {
                var json = JsonSerializer.Serialize(rows);
                await db.Database.ExecuteSqlAsync($"""
                    INSERT INTO UserItemData (UserId, ItemId, Played, PlayCount, LastPlayedAt, PositionTicks, IsFavorite, WatchChangedAt, UpdatedAt)
                    SELECT {plan.TargetId}, json_extract(value, '$.i'), json_extract(value, '$.p'), json_extract(value, '$.c'),
                           json_extract(value, '$.l'), json_extract(value, '$.t'), json_extract(value, '$.f'), {now}, {now}
                    FROM json_each({json}) WHERE true
                    ON CONFLICT (UserId, ItemId) DO UPDATE SET
                        Played = excluded.Played, PlayCount = excluded.PlayCount, LastPlayedAt = excluded.LastPlayedAt,
                        PositionTicks = excluded.PositionTicks, IsFavorite = excluded.IsFavorite,
                        WatchChangedAt = CASE WHEN Played <> excluded.Played OR PositionTicks <> excluded.PositionTicks
                            THEN excluded.WatchChangedAt ELSE WatchChangedAt END,
                        UpdatedAt = excluded.UpdatedAt
                    """, ct);
            }
            // Their picture there, unless someone chose one here meanwhile.
            var picture = plan.Picture is not null
                          && await db.Users.AnyAsync(u => u.Id == plan.TargetId && u.ImageHash == null, ct);
            if (write && picture)
            {
                var hash = _images.Store(plan.Picture!);
                await db.Users.Where(u => u.Id == plan.TargetId && u.ImageHash == null)
                    .ExecuteUpdateAsync(u => u.SetProperty(x => x.ImageHash, hash), ct);
            }
            if (tx is not null)
                await tx.CommitAsync(ct);

            results.Add(new ImportUserResult(
                plan.Source.Name, plan.TargetId, plan.TargetName, plan.Items, plan.Matched.Count,
                counts.GetValueOrDefault(MergeChange.Played), counts.GetValueOrDefault(MergeChange.Resume),
                counts.GetValueOrDefault(MergeChange.Favorite), counts.GetValueOrDefault(MergeChange.Other),
                counts.GetValueOrDefault(MergeChange.None), plan.Unmatched.Count, picture));
        }
        return results;
    }

    /// <summary>Every movie, show, episode and extra here, and every file with its full path.</summary>
    private static async Task<WatchImportMatcher> LoadMatcherAsync(StroopwafelCastDbContext db, CancellationToken ct)
    {
        var items = await db.Items.AsNoTracking()
            .Where(i => i.Kind == ItemKind.Movie || i.Kind == ItemKind.Series || i.Kind == ItemKind.Episode || i.Kind == ItemKind.Extra)
            .Select(i => new
            {
                i.Id, i.Kind, i.Title, i.Year, i.TmdbId, i.ImdbId, i.TvdbId, i.SeriesId, i.SeasonNumber, i.EpisodeNumber,
                i.EpisodeNumberEnd, i.RelativePath, i.TmdbEpisodeGroupId, i.OriginalTitle, i.LocalTitle,
            })
            .ToListAsync(ct);
        var files = await db.MediaFiles.AsNoTracking().Where(f => f.Item.Kind != ItemKind.Recording && f.Item.Kind != ItemKind.Track) // films and shows only
            .Join(db.LibraryFolders, f => f.LibraryFolderId, l => l.Id, (f, l) => new { f.ItemId, Folder = l.Path, f.RelativePath, f.Size })
            .ToListAsync(ct);

        return new WatchImportMatcher(
            items.Select(i => new LibraryEntry(i.Id, i.Kind, i.Title, i.Year, i.TmdbId, i.ImdbId, i.TvdbId, i.SeriesId, i.SeasonNumber,
                i.EpisodeNumber, i.EpisodeNumberEnd, i.Kind == ItemKind.Series ? WatchImportMatcher.LastSegment(i.RelativePath) : null,
                i.TmdbEpisodeGroupId, i.OriginalTitle, i.LocalTitle)),
            files.Select(f => new LibraryFileEntry(f.ItemId, f.Folder.TrimEnd('/') + "/" + f.RelativePath, f.Size)));
    }

    // ---- The report, kept until the next import -------------------------------------------------------------------

    private static readonly JsonSerializerOptions ReportJson = new(JsonSerializerDefaults.Web)
    {
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() },
    };

    private void SaveReport(ImportStatus status)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_reportFile)!);
            File.WriteAllText(_reportFile, JsonSerializer.Serialize(status, ReportJson));
        }
        catch (IOException ex)
        {
            _log.LogWarning("Import: couldn't keep the report: {Message}", ex.Message);
        }
    }

    private Job? LoadReport()
    {
        try
        {
            if (!File.Exists(_reportFile)) return null;
            var status = JsonSerializer.Deserialize<ImportStatus>(File.ReadAllText(_reportFile), ReportJson);
            return status is null ? null : new Job
            {
                State = ImportState.Done,
                Server = status.Server,
                Users = [.. status.Users],
                Unmatched = [.. status.Unmatched],
                FinishedAt = status.FinishedAt,
            };
        }
        catch (Exception ex) when (ex is IOException or JsonException)
        {
            return null;
        }
    }

    private void DeleteReport()
    {
        try { File.Delete(_reportFile); } catch (IOException) { }
    }

    public void Dispose()
    {
        lock (_gate) _job.Cts.Cancel();
    }
}
