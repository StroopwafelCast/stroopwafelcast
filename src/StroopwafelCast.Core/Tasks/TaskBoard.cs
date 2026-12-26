using System.Collections.Concurrent;
using System.Text.Json;
using StroopwafelCast.Core.Configuration;
using Microsoft.Extensions.Logging;
using StroopwafelCast.Core.IO;

namespace StroopwafelCast.Core.Tasks;

public enum TaskResult
{
    Ok,
    Partial,
    Failed,
}

/// <summary>How a background job's last run went.</summary>
public sealed record TaskLastRun(DateTime StartedAt, DateTime FinishedAt, TaskResult Result, string? Summary);

/// <summary>What a run works on now (a video, a season, a disc), and how far that is: <c>Done</c> of <c>Total</c> steps.</summary>
public sealed record TaskItem(string Name, int Done, int Total)
{
    /// <summary>A film's title, "Series S01E02" for an episode, "Series: Title" for what else a series has.</summary>
    public static string NameOf(string title, string? series, int? season, int? episode) =>
        series is null ? title : episode is { } e ? $"{series} S{season ?? 0:00}E{e:00}" : $"{series}: {title}";
}

/// <summary>
/// A run in progress: <c>Done</c> of <c>Total</c> (0 when it doesn't count); <c>Waiting</c> while another job has its turn;
/// <c>Item</c> for a job whose items take long enough to follow.
/// </summary>
public sealed record TaskProgress(DateTime StartedAt, int Done, int Total, bool Waiting = false, TaskItem? Item = null);

/// <summary>
/// What the background jobs without a row of their own (artwork downloads, artist lookups, DVD menus, recording
/// planning) are doing and how they last went, for Administration → System → Tasks. Last runs are kept in
/// <c>data/tasks.json</c>, so they survive a restart; a broken file is ignored.
/// </summary>
public sealed class TaskBoard
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>
    /// How often a run that went as the one before is saved. Recording planning runs every 15 minutes, mostly with nothing
    /// to do: a write each time would keep the disks of an idle server awake.
    /// </summary>
    public static readonly TimeSpan SaveSameEvery = TimeSpan.FromHours(6);

    private readonly string _file;
    private readonly TimeProvider _time;
    private readonly ILogger<TaskBoard> _logger;
    private readonly ConcurrentDictionary<string, TaskProgress> _running = new(StringComparer.Ordinal);
    private readonly Dictionary<string, TaskLastRun> _last;
    private Dictionary<string, TaskLastRun> _saved; // as they are in the file
    private readonly Lock _gate = new();

    public TaskBoard(StroopwafelCastPaths paths, TimeProvider time, ILogger<TaskBoard> logger)
    {
        _file = Path.Combine(paths.DataDir, "tasks.json");
        _time = time;
        _logger = logger;
        _last = Load();
        _saved = new(_last);
    }

    /// <summary>Starts a run; dispose it when done (a run that wasn't finished, stopped by shutting down, records nothing).</summary>
    public TaskRun Begin(string key)
    {
        var started = _time.GetUtcNow().UtcDateTime;
        _running[key] = new TaskProgress(started, 0, 0);
        return new TaskRun(this, key, started);
    }

    public TaskProgress? Running(string key) => _running.GetValueOrDefault(key);

    public TaskLastRun? Last(string key)
    {
        lock (_gate) return _last.GetValueOrDefault(key);
    }

    /// <summary>Records a failure that ended a run outside it (an exception the job's loop caught).</summary>
    public void Fail(string key, string message)
    {
        var now = _time.GetUtcNow().UtcDateTime;
        Record(key, new TaskLastRun(_running.GetValueOrDefault(key)?.StartedAt ?? now, now, TaskResult.Failed, message));
    }

    internal void Report(string key, DateTime started, int done, int total) => _running[key] = new TaskProgress(started, done, total);

    internal void Report(string key, TaskItem item)
    {
        if (_running.TryGetValue(key, out var progress)) _running[key] = progress with { Item = item };
    }

    internal void Wait(string key)
    {
        if (_running.TryGetValue(key, out var progress)) _running[key] = progress with { Waiting = true };
    }

    internal void Finish(string key, DateTime started, TaskResult result, string? summary) =>
        Record(key, new TaskLastRun(started, _time.GetUtcNow().UtcDateTime, result, summary));

    internal void End(string key) => _running.TryRemove(key, out _);

    private void Record(string key, TaskLastRun run)
    {
        lock (_gate)
        {
            _last[key] = run;
            if (_saved.TryGetValue(key, out var saved) && saved.Result == run.Result && saved.Summary == run.Summary
                && run.FinishedAt - saved.FinishedAt < SaveSameEvery) return;
            try
            {
                var temp = _file + ".tmp";
                File.WriteAllText(temp, JsonSerializer.Serialize(_last, Json));
                SharedFile.Replace(temp, _file);
                _saved = new(_last);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.LogWarning("Couldn't save the tasks' last runs: {Message}", ex.Message);
            }
        }
    }

    private Dictionary<string, TaskLastRun> Load()
    {
        try
        {
            if (File.Exists(_file))
                return JsonSerializer.Deserialize<Dictionary<string, TaskLastRun>>(File.ReadAllText(_file), Json) ?? [];
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            _logger.LogWarning("Ignoring the tasks' last runs: {Message}", ex.Message);
        }
        return [];
    }
}

/// <summary>One run of a job on the <see cref="TaskBoard"/>.</summary>
public sealed class TaskRun(TaskBoard board, string key, DateTime started) : IDisposable
{
    public void Report(int done, int total) => board.Report(key, started, done, total);

    /// <summary>How far the item is that it works on, until the next <see cref="Report(int, int)"/>.</summary>
    public void Item(string name, int done, int total) => board.Report(key, new TaskItem(name, done, total));

    /// <summary>Shows it as queued until the next <see cref="Report(int, int)"/>.</summary>
    public void Wait() => board.Wait(key);

    public void Finish(TaskResult result, string? summary) => board.Finish(key, started, result, summary);

    public void Dispose() => board.End(key);
}
