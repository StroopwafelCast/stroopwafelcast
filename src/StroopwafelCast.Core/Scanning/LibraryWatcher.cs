using StroopwafelCast.Core.Entities;
using System.Collections.Frozen;
using StroopwafelCast.Core.Configuration;
using StroopwafelCast.Core.Libraries;
using StroopwafelCast.Core.Data;
using StroopwafelCast.Core.Naming;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace StroopwafelCast.Core.Scanning;

public enum FolderWatchState
{
    /// <summary>Watching is turned off for the whole server (<see cref="ScanOptions.Watch"/>).</summary>
    Off,
    /// <summary>Turned off for this library (<see cref="Entities.Library.WatchFolders"/>).</summary>
    LibraryOff,
    /// <summary>Not looked at yet (a folder that was just added).</summary>
    Starting,
    Watching,
    /// <summary>On a network share: the server doesn't tell this machine about files copied onto it.</summary>
    NetworkShare,
    /// <summary>Offline, or the watch couldn't start (inotify limits); tried again later.</summary>
    Unavailable,
}

/// <summary>A folder's watch; <see cref="Detail"/> is the share's filesystem type or why it isn't watched.</summary>
public sealed record FolderWatchStatus(FolderWatchState State, string? Detail = null);

/// <summary>A watched library that has changes and waits for them to settle before it's scanned.</summary>
public sealed record WatchWait(Guid LibraryId, DateTime Since, int Changing);

/// <summary>
/// Watches library folders on local filesystems (inotify through <see cref="FileSystemWatcher"/>) and queues a scan
/// once a library's changes have settled (<see cref="PendingChanges"/>: quiet for 10 s and no added or written file
/// still growing), so a season copied in is one scan, after its last episode. Network shares aren't watched
/// (<see cref="MountTable"/>); the periodic scan covers them. Only names the scanner would read count: hidden files,
/// NAS junk folders, partial downloads (<c>.part</c>) and the data directory are ignored, and the scanner only reads,
/// so a scan never sets off another. Offline folders are dropped and watched again when <see cref="LibraryHealth"/>
/// sees them back; a watch that breaks is restarted after a minute. One inotify instance per folder (this machine
/// allows 128 per user) and one watch per directory under it.
/// </summary>
public sealed class LibraryWatcher(
    IDbContextFactory<StroopwafelCastDbContext> dbFactory,
    ScanQueue queue,
    StroopwafelCastPaths paths,
    IOptions<StroopwafelCastOptions> options,
    TimeProvider time,
    ILogger<LibraryWatcher> logger) : IDisposable
{
    private static readonly TimeSpan SyncEvery = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan StartTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan RetryBrokenAfter = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan RetryFailedAfter = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan RecheckShareAfter = TimeSpan.FromMinutes(10);

    /// <summary>Files being downloaded or uploaded under a temporary name; the rename to the real name counts.</summary>
    private static readonly FrozenSet<string> PartialExtensions = FrozenSet.Create(StringComparer.OrdinalIgnoreCase,
        ".part", ".partial", ".tmp", ".temp", ".crdownload", ".download", ".!qb", ".!ut", ".filepart", ".unfinished");

    private static readonly FrozenSet<string> JunkNames = FrozenSet.Create(StringComparer.OrdinalIgnoreCase, "Thumbs.db", "desktop.ini");

    private sealed class Folder(Guid id, Guid libraryId, string libraryName, string path)
    {
        public Guid Id { get; } = id;
        public Guid LibraryId { get; } = libraryId;
        public string LibraryName { get; set; } = libraryName;
        public string Path { get; } = path;
        public FileSystemWatcher? Watcher;
        public FolderWatchStatus Status = new(FolderWatchState.Starting);
        public DateTime RetryAt;
        public string? BrokenReason;
    }

    private readonly Lock _lock = new();
    private readonly Dictionary<Guid, Folder> _folders = [];
    private readonly Dictionary<Guid, PendingChanges> _pending = [];
    private readonly SemaphoreSlim _syncRequested = new(0, 1);
    private bool _disposed;

    private bool Enabled => options.Value.Scan.Watch;

    private DateTime Now => time.GetUtcNow().UtcDateTime;

    public WatchTiming Timing
    {
        get
        {
            var scan = options.Value.Scan;
            return new(TimeSpan.FromSeconds(scan.WatchQuietSeconds), TimeSpan.FromSeconds(scan.WatchSettleSeconds),
                TimeSpan.FromMinutes(scan.WatchMaxWaitMinutes));
        }
    }

    public FolderWatchStatus Status(Guid folderId)
    {
        if (!Enabled) return new(FolderWatchState.Off);
        lock (_lock) return _folders.TryGetValue(folderId, out var folder) ? folder.Status : new(FolderWatchState.Starting);
    }

    public IReadOnlyList<WatchWait> Waiting()
    {
        lock (_lock) return _pending.Select(p => new WatchWait(p.Key, p.Value.FirstAt, p.Value.Changing)).OrderBy(w => w.Since).ToList();
    }

    /// <summary>Libraries or folders changed (added, edited, removed): look again now rather than within 30 s.</summary>
    public void RequestSync()
    {
        try
        {
            _syncRequested.Release();
        }
        catch (Exception ex) when (ex is SemaphoreFullException or ObjectDisposedException)
        {
            // Already asked, or shutting down.
        }
    }

    /// <summary>Watches until <paramref name="ct"/> fires: keeps the watchers in line with the folders, and queues scans.</summary>
    public async Task RunAsync(CancellationToken ct)
    {
        if (!Enabled) return;
        try
        {
            await Task.WhenAll(SyncLoopAsync(ct), SettleLoopAsync(ct));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Shutting down.
        }
    }

    private async Task SyncLoopAsync(CancellationToken ct)
    {
        while (true)
        {
            try
            {
                await SyncAsync(ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Could not update the watched library folders");
            }
            await _syncRequested.WaitAsync(SyncEvery, ct);
        }
    }

    private async Task SettleLoopAsync(CancellationToken ct)
    {
        var timing = Timing;
        using var timer = new PeriodicTimer(timing.Tick, time);
        while (await timer.WaitForNextTickAsync(ct))
        {
            List<KeyValuePair<Guid, PendingChanges>> pending;
            lock (_lock) pending = [.. _pending];
            foreach (var (libraryId, changes) in pending)
            {
                var lastEvent = changes.LastEventAt;
                var now = Now;
                try
                {
                    if (!changes.Check(now, Fingerprint.Of, timing)) continue;
                }
                catch (Exception ex)
                {
                    // Never the end of watching: this library is checked again at the next tick.
                    logger.LogWarning(ex, "Could not check the changed files of library {LibraryId}", libraryId);
                    continue;
                }
                string name;
                lock (_lock)
                {
                    if (_pending.GetValueOrDefault(libraryId) != changes) continue;
                    // Something arrived while the files were sampled: it isn't quiet after all (unless it's time anyway).
                    if (changes.LastEventAt != lastEvent && now - changes.FirstAt < timing.MaxWait) continue;
                    _pending.Remove(libraryId);
                    name = _folders.Values.FirstOrDefault(f => f.LibraryId == libraryId)?.LibraryName ?? libraryId.ToString();
                }
                logger.LogInformation("Files changed in {Library} and settled after {Seconds:0} s: scanning", name, (now - changes.FirstAt).TotalSeconds);
                queue.Enqueue(libraryId);
            }
        }
    }

    /// <summary>Starts watchers for new and returning folders, stops those of removed or offline ones.</summary>
    public async Task SyncAsync(CancellationToken ct)
    {
        if (!Enabled) return;
        List<(Guid Id, Guid LibraryId, string LibraryName, string Path, bool IsOffline, bool Watch)> rows;
        await using (var db = await dbFactory.CreateDbContextAsync(ct))
            rows = (await db.LibraryFolders.AsNoTracking().Where(f => f.Library.Type != LibraryType.Recordings)
                    .Select(f => new { f.Id, f.LibraryId, LibraryName = f.Library.Name, f.Path, f.IsOffline, f.Library.WatchFolders }).ToListAsync(ct))
                .Select(f => (f.Id, f.LibraryId, f.LibraryName, f.Path, f.IsOffline, f.WatchFolders)).ToList();

        var now = Now;
        var toStart = new List<Folder>();
        var toStop = new List<FileSystemWatcher>();
        lock (_lock)
        {
            if (_disposed) return;
            foreach (var gone in _folders.Values.Where(f => !rows.Any(r => r.Id == f.Id && r.LibraryId == f.LibraryId && r.Path == f.Path)).ToList())
            {
                Detach(gone, toStop);
                _folders.Remove(gone.Id);
            }
            foreach (var libraryId in _pending.Keys.Where(id => rows.All(r => r.LibraryId != id || !r.Watch)).ToList())
                _pending.Remove(libraryId); // removed, or watching turned off: changes seen until now are dropped too

            foreach (var row in rows)
            {
                if (!_folders.TryGetValue(row.Id, out var folder))
                    _folders[row.Id] = folder = new Folder(row.Id, row.LibraryId, row.LibraryName, row.Path);
                folder.LibraryName = row.LibraryName;
                if (!row.Watch)
                {
                    if (folder.Watcher is not null) logger.LogInformation("Stopped watching {Path}: turned off for {Library}", folder.Path, folder.LibraryName);
                    Detach(folder, toStop);
                    folder.Status = new(FolderWatchState.LibraryOff);
                    folder.RetryAt = default; // watched at once when it's turned on again
                    continue;
                }
                if (row.IsOffline)
                {
                    if (folder.Watcher is not null) logger.LogInformation("Stopped watching {Path}: it's offline", folder.Path);
                    Detach(folder, toStop);
                    folder.Status = new(FolderWatchState.Unavailable, "The folder is offline.");
                    folder.RetryAt = default; // watched again as soon as it's back
                    continue;
                }
                if (folder.BrokenReason is { } reason)
                {
                    Detach(folder, toStop);
                    folder.BrokenReason = null;
                    folder.Status = new(FolderWatchState.Unavailable, reason);
                    folder.RetryAt = now + RetryBrokenAfter;
                }
                if (folder.Watcher is null && now >= folder.RetryAt) toStart.Add(folder);
            }
        }
        foreach (var watcher in toStop) watcher.Dispose();
        foreach (var folder in toStart) await StartAsync(folder, ct);
    }

    private static void Detach(Folder folder, List<FileSystemWatcher> toStop)
    {
        if (folder.Watcher is null) return;
        toStop.Add(folder.Watcher); // disposed outside the lock: its event thread may be waiting for it
        folder.Watcher = null;
    }

    private async Task StartAsync(Folder folder, CancellationToken ct)
    {
        // Resolving the path stats every part of it, and a share whose server is gone can hang on that for minutes.
        var start = Task.Run(() => Start(folder), CancellationToken.None);
        (FileSystemWatcher? Watcher, FolderWatchStatus Status) result;
        try
        {
            result = await start.WaitAsync(StartTimeout, ct);
        }
        catch (Exception ex) when (ex is TimeoutException or OperationCanceledException)
        {
            _ = start.ContinueWith(t => t.Result.Watcher?.Dispose(), CancellationToken.None, TaskContinuationOptions.OnlyOnRanToCompletion, TaskScheduler.Default);
            ct.ThrowIfCancellationRequested();
            result = (null, new(FolderWatchState.Unavailable, "The folder isn't responding."));
        }

        FolderWatchStatus before;
        lock (_lock)
        {
            if (_disposed || _folders.GetValueOrDefault(folder.Id) != folder || folder.Watcher is not null)
            {
                result.Watcher?.Dispose(); // removed or changed meanwhile
                return;
            }
            before = folder.Status;
            folder.Watcher = result.Watcher;
            folder.Status = result.Status;
            folder.RetryAt = result.Status.State switch
            {
                FolderWatchState.Watching => default,
                FolderWatchState.NetworkShare => Now + RecheckShareAfter,
                _ => Now + RetryFailedAfter,
            };
        }
        if (before == result.Status && result.Status.State != FolderWatchState.Watching) return; // said so already
        switch (result.Status.State)
        {
            case FolderWatchState.Watching:
                logger.LogInformation("Watching {Path} for new files", folder.Path);
                break;
            case FolderWatchState.NetworkShare:
                logger.LogInformation("Not watching {Path}: it's on a network share ({Type}), which doesn't report files copied onto its server",
                    folder.Path, result.Status.Detail);
                break;
            default:
                logger.LogWarning("Can't watch {Path}: {Reason}", folder.Path, result.Status.Detail);
                break;
        }
    }

    /// <summary>
    /// The filesystem of a folder on a network share, which can't be watched; null for any other folder. Always null on
    /// Windows: there the share's server sends the changes (SMB's change notifications), whoever made them.
    /// </summary>
    public static string? NetworkShareOf(string path) =>
        !OperatingSystem.IsWindows() && MountTable.TypeOf(path) is { } type && MountTable.IsNetwork(type) ? type : null;

    private (FileSystemWatcher? Watcher, FolderWatchStatus Status) Start(Folder folder)
    {
        if (NetworkShareOf(folder.Path) is { } type)
            return (null, new(FolderWatchState.NetworkShare, type));

        FileSystemWatcher? watcher = null;
        try
        {
            watcher = new FileSystemWatcher(folder.Path)
            {
                IncludeSubdirectories = true,
                // Writes too: a copy in progress keeps the library from settling, and a file replaced in place is a change.
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size,
                InternalBufferSize = 64 * 1024,
            };
            watcher.Created += (_, e) => OnChange(folder, e.FullPath, tracked: true);
            watcher.Changed += (_, e) => OnChange(folder, e.FullPath, tracked: true);
            watcher.Deleted += (_, e) => OnChange(folder, e.FullPath, tracked: false);
            watcher.Renamed += (_, e) => OnChange(folder, e.FullPath, tracked: true, e.OldFullPath);
            watcher.Error += (_, e) => OnError(folder, e.GetException());
            watcher.EnableRaisingEvents = true; // adds a watch for every directory below
            return (watcher, new(FolderWatchState.Watching));
        }
        catch (Exception ex)
        {
            // Missing folder, permissions, or inotify's limits ("The configured user limit (128) on the number of inotify instances…").
            watcher?.Dispose();
            return (null, new(FolderWatchState.Unavailable, ex.Message));
        }
    }

    private void OnChange(Folder folder, string path, bool tracked, string? oldPath = null)
    {
        var relevant = IsRelevant(folder.Path, path, paths.DataDir);
        var oldRelevant = oldPath is not null && IsRelevant(folder.Path, oldPath, paths.DataDir);
        if (!relevant && !oldRelevant) return;
        AddEvent(folder, tracked && relevant ? path : null, oldPath);
    }

    private void OnError(Folder folder, Exception ex)
    {
        AddEvent(folder); // events were lost: scan once things are quiet
        if (ex is InternalBufferOverflowException) return;
        logger.LogWarning("Watching {Path} stopped: {Reason}. Trying again in a minute", folder.Path, ex.Message);
        lock (_lock) folder.BrokenReason = ex.Message;
        RequestSync();
    }

    private void AddEvent(Folder folder, string? path = null, string? oldPath = null)
    {
        var now = Now;
        lock (_lock)
        {
            if (_disposed) return;
            // A watcher is disposed outside the lock, after its folder was removed or stopped: what it still reports
            // then would make a removed library wait for a scan.
            if (!_folders.TryGetValue(folder.Id, out var current) || current != folder
                || folder.Status.State is FolderWatchState.LibraryOff or FolderWatchState.Unavailable) return;
            if (!_pending.TryGetValue(folder.LibraryId, out var changes))
                _pending[folder.LibraryId] = changes = new PendingChanges(now);
            changes.Seen(now, path, oldPath);
        }
    }

    /// <summary>Whether a change at <paramref name="path"/> is one the scanner would see (see the class remarks).</summary>
    public static bool IsRelevant(string root, string path, string dataDir)
    {
        if (LibraryPaths.IsWithin(path, dataDir)) return false;
        var relative = Path.GetRelativePath(root, path);
        if (relative == "." || relative == ".." || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)) return false;
        var parts = relative.Split(Path.DirectorySeparatorChar);
        for (var i = 0; i < parts.Length; i++)
        {
            var name = parts[i];
            if (NamingRules.IsHidden(name) && !(i == parts.Length - 1 && NamingRules.IgnoreMarkers.Contains(name))) return false;
            if (NamingRules.SkippedFolders.Contains(name) || name.EndsWith(".trickplay", StringComparison.OrdinalIgnoreCase)) return false;
        }
        var leaf = parts[^1];
        return !PartialExtensions.Contains(Path.GetExtension(leaf)) && !JunkNames.Contains(leaf);
    }

    public void Dispose()
    {
        var toStop = new List<FileSystemWatcher>();
        lock (_lock)
        {
            _disposed = true;
            foreach (var folder in _folders.Values) Detach(folder, toStop);
            _folders.Clear();
            _pending.Clear();
        }
        foreach (var watcher in toStop) watcher.Dispose();
        _syncRequested.Dispose();
    }
}
