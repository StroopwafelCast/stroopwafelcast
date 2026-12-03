using System.Collections.Concurrent;
using StroopwafelCast.Core.Configuration;
using StroopwafelCast.Core.Data;
using StroopwafelCast.Core.Entities;
using StroopwafelCast.Core.LiveTv;
using StroopwafelCast.Core.LiveTv.Hls;
using StroopwafelCast.Core.LiveTv.Tuners;
using StroopwafelCast.Core.Playback;
using StroopwafelCast.Core.Probing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using StroopwafelCast.Core.IO;

namespace StroopwafelCast.Core.Recordings;

/// <summary>
/// Records: each recording holds its channel's live conversion, the one viewers watch (<see cref="TunerHub.RecordAsync"/>,
/// <see cref="PlaylistHub.RecordAsync"/>: one tuner or connection and one transcode for everyone), follows its HLS by
/// date (<see cref="HlsSegmentFollower"/>) from the padded start to the padded end, and writes the segments into one
/// file (<see cref="TsRecordingWriter"/>). When the channel can't be had, it tries again every
/// <see cref="RetryAfter"/> until the end (starting late); when the stream stops, it takes the channel again. A
/// recording stopped by the app stopping stays <see cref="RecordingStatus.Recording"/> and resumes into the same file.
/// </summary>
public sealed class Recorder(
    IDbContextFactory<StroopwafelCastDbContext> dbFactory,
    TunerHub tuners,
    PlaylistHub playlists,
    RecorderSettingsStore settingsStore,
    ISecretProtector secrets,
    FfmpegLocator locator,
    RecordingFinisher finisher,
    IFreeSpace freeSpace,
    TimeProvider time,
    ILogger<Recorder> logger) : IAsyncDisposable
{
    /// <summary>How long to wait before trying a busy or failing channel again.</summary>
    public static TimeSpan RetryAfter { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>How often the conversion's playlist is read.</summary>
    public static TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(1);

    private static readonly TimeSpan[] RejoinDelays = [TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(30)];
    private static readonly TimeSpan ReloadEvery = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan SpaceEvery = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan BytesEvery = TimeSpan.FromMinutes(1);

    // The sessions reach these (a nested class can't use the primary constructor's parameters).
    private readonly IDbContextFactory<StroopwafelCastDbContext> _dbFactory = dbFactory;
    private readonly TunerHub _tuners = tuners;
    private readonly PlaylistHub _playlists = playlists;
    private readonly RecorderSettingsStore _settingsStore = settingsStore;
    private readonly ISecretProtector _secrets = secrets;
    private readonly FfmpegLocator _locator = locator;
    private readonly RecordingFinisher _finisher = finisher;
    private readonly IFreeSpace _freeSpace = freeSpace;
    private readonly ILogger<Recorder> _logger = logger;

    private readonly ConcurrentDictionary<Guid, Session> _sessions = new();
    private readonly CancellationTokenSource _shutdown = new();

    private DateTime Now => time.GetUtcNow().UtcDateTime;

    public bool IsRunning(Guid id) => _sessions.ContainsKey(id);

    public ICollection<Guid> Running => _sessions.Keys;

    /// <summary>
    /// Starts a scheduled recording, or resumes one that was recording when the app stopped. False when it runs already
    /// or isn't scheduled any more.
    /// </summary>
    public async Task<bool> StartAsync(Guid id, CancellationToken ct)
    {
        if (_shutdown.IsCancellationRequested || _sessions.ContainsKey(id)) return false;
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        var status = await db.Recordings.AsNoTracking().Where(r => r.Id == id).Select(r => (RecordingStatus?)r.Status).FirstOrDefaultAsync(ct);
        if (status is not (RecordingStatus.Scheduled or RecordingStatus.Recording)) return false;
        var session = new Session(this, id, resume: status == RecordingStatus.Recording);
        if (!_sessions.TryAdd(id, session)) return false;
        // Recording from now on, before this returns: the guide and the live player say so at once.
        if (status == RecordingStatus.Scheduled)
            await db.Recordings.Where(r => r.Id == id && r.Status == RecordingStatus.Scheduled)
                .ExecuteUpdateAsync(u => u.SetProperty(r => r.Status, RecordingStatus.Recording).SetProperty(r => r.StartedAt, Now), ct);
        session.Run = Task.Run(async () =>
        {
            try
            {
                await session.RunAsync();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Recording {Id} failed", id);
            }
            finally
            {
                _sessions.TryRemove(id, out _);
            }
        }, CancellationToken.None);
        return true;
    }

    /// <summary>Stops a recording now (someone pressed Stop): what's recorded is kept. Waits until it's finished.</summary>
    public async Task StopAsync(Guid id, string reason)
    {
        if (!_sessions.TryGetValue(id, out var session)) return;
        session.RequestStop(reason);
        if (session.Run is { } run) await run.WaitAsync(TimeSpan.FromSeconds(60));
    }

    /// <summary>
    /// A recording past its programme's end on <paramref name="resource"/> (a tuner device or playlist) stops, so
    /// <paramref name="forId"/> can have its tuner or connection: padding never wins over a programme. False when none is.
    /// </summary>
    private async Task<bool> YieldPaddingAsync(string resource, Guid forId)
    {
        var now = Now;
        var padding = _sessions.Values
            .Where(s => s.Id != forId && s.Holding && s.Resource == resource && s.ProgrammeEnd is { } end && end <= now)
            .OrderBy(s => s.ProgrammeEnd)
            .FirstOrDefault();
        if (padding is null) return false;
        _logger.LogInformation("Recording {Id} ends at its programme's end: another recording needs the {Resource}", padding.Id, resource);
        padding.RequestStop("Ended at the programme's end: another recording needed the tuner.");
        for (var waited = TimeSpan.Zero; padding.Holding && waited < TimeSpan.FromSeconds(10); waited += TimeSpan.FromMilliseconds(100))
            await Task.Delay(100);
        return true;
    }

    /// <summary>The app stops: recordings let go of their channels and keep their files; they resume at the next start.</summary>
    public async ValueTask DisposeAsync()
    {
        await _shutdown.CancelAsync();
        var running = _sessions.Values.Select(s => s.Run).OfType<Task>().ToArray();
        try
        {
            await Task.WhenAll(running).WaitAsync(TimeSpan.FromSeconds(20));
        }
        catch (Exception ex) when (ex is TimeoutException or OperationCanceledException)
        {
        }
    }

    /// <summary>One recording being made.</summary>
    private sealed class Session(Recorder owner, Guid id, bool resume)
    {
        private readonly CancellationTokenSource _stop = new();
        private readonly List<string> _problems = [];
        private readonly string _holder = $"rec-{id:N}";
        private string? _stopReason;
        private Guid? _channelId;
        private bool _tuner;
        private bool _held;
        private Recording? _rec;
        private Acquired? _acquired;
        private RecordingFormat _format;
        private bool _wrote;
        private bool _subtitles = true;
        private readonly TapQueue _queue = new();

        public Task? Run { get; set; }

        public Guid Id => id;

        /// <summary>What it holds: <c>tuner:{device}</c> or <c>playlist:{source}</c> (as <see cref="RecordingResources"/> says).</summary>
        public string? Resource { get; private set; }

        public bool Holding => _held || _acquired?.Tap is { IsEnded: false };

        public DateTime? ProgrammeEnd => _rec?.ProgrammeEndUtc;

        public void RequestStop(string reason)
        {
            _stopReason = reason;
            _stop.Cancel();
        }

        private DateTime Now => owner.Now;

        private void Note(string problem)
        {
            if (!_problems.Contains(problem)) _problems.Add(problem);
        }

        public async Task RunAsync()
        {
            var shutdown = owner._shutdown.Token;
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(shutdown, _stop.Token);
            var state = new State();
            try
            {
                await RecordAsync(state, linked.Token, shutdown);
            }
            catch (OperationCanceledException) when (shutdown.IsCancellationRequested)
            {
                // The app stops: keep the file, resume at the next start.
                await CloseAsync(state.Writer);
                Release();
                return;
            }
            catch (OperationCanceledException) when (_stop.IsCancellationRequested)
            {
                // Stopped by someone: keep what's there.
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                owner._logger.LogWarning(ex, "Recording {Id} stopped", id);
                Note($"Stopped: {ex.Message}");
                state.StoppedEarly = true;
            }
            await CloseAsync(state.Writer);
            Release();
            var progress = state.Progress;
            if (_stopReason is not null && state.Recording is { } rec && (progress is null || progress.Cursor < rec.ProgrammeEndUtc - TimeSpan.FromMinutes(1)))
            {
                state.StoppedEarly = true;
                Note(_stopReason);
            }
            if (_queue.DroppedBytes > 0) Note($"{_queue.DroppedBytes / 1e6:0} MB of the broadcast dropped: the disk couldn't keep up.");
            var outcome = new RecordingOutcome(progress?.FirstUtc, progress?.Cursor ?? Now, progress?.Missed ?? TimeSpan.Zero, state.StoppedEarly, resume,
                _problems);
            await owner._finisher.FinishAsync(id, outcome, CancellationToken.None);
        }

        private sealed class State
        {
            public Recording? Recording;
            public TsRecordingWriter? Writer;
            public IRecordingProgress? Progress;
            public bool StoppedEarly;
        }

        /// <summary>
        /// What the recording copies from: the channel's conversion (Converted: its HLS, followed by date), or the
        /// broadcast's bytes (as broadcast: a tuner's <see cref="ServiceTap"/>, or a raw-TS conversion's input tap, into
        /// <see cref="_queue"/>).
        /// </summary>
        private sealed record Acquired(LiveConversion? Conversion, ServiceTap? Tap, IDisposable? InputTap)
        {
            public bool IsEnded => Tap?.IsEnded ?? Conversion!.IsEnded;
            public string? EndReason => Tap is { } tap ? tap.EndReason : Conversion!.StopReason;
        }

        private async Task RecordAsync(State state, CancellationToken ct, CancellationToken shutdown)
        {
            var settings = await owner._settingsStore.GetAsync(shutdown);
            var (rec, path) = await PrepareAsync(settings, shutdown);
            state.Recording = _rec = rec;
            var (start, end) = Window(rec, settings);
            if (path is null) return;
            _channelId = rec.ChannelId;
            if (resume) Note("Interrupted: StroopwafelCast restarted while recording.");

            var acquired = await AcquireAsync(rec, settings, end, ct);
            if (acquired is null) return;
            await SaveFormatAsync(shutdown);
            var ffmpeg = owner._locator.FfmpegPath!;
            state.Writer = await TsRecordingWriter.OpenAsync(ffmpeg, owner._locator.FfprobePath, path, _format, _subtitles, shutdown);
            HlsSegmentFollower? follower = null;
            TapProgress? tapped = null;
            state.Progress = _format == RecordingFormat.Original
                ? tapped = new TapProgress()
                : follower = new HlsSegmentFollower(resume ? Now - TimeSpan.FromSeconds(10) : start, end);
            owner._logger.LogInformation("Recording {Title} on {Channel}{Format}", rec.Title, rec.ChannelName,
                _format == RecordingFormat.Original ? " as broadcast" : "");

            var lastReload = Now;
            var lastSpace = DateTime.MinValue;
            var lastBytes = Now;
            var rejoins = 0;
            while (true)
            {
                await Task.Delay(PollInterval, ct);
                var now = Now;
                if (now - lastReload >= ReloadEvery)
                {
                    lastReload = now;
                    // The guide moved the programme, or it was stopped: the end follows.
                    if (await ReloadAsync(rec, settings, shutdown) is { } reloaded)
                    {
                        end = reloaded;
                        follower?.SetUntil(end);
                    }
                }
                if (now - lastSpace >= SpaceEvery)
                {
                    lastSpace = now;
                    if (LowOnSpace(settings, Path.GetDirectoryName(path)!) is { } low)
                    {
                        Note($"Stopped: the disk is full ({low}).");
                        state.StoppedEarly = true;
                        return;
                    }
                }
                if (acquired.IsEnded)
                {
                    Note($"The stream stopped ({acquired.EndReason ?? "unknown reason"}).");
                    // What came before it stopped goes in first.
                    if (tapped is not null) state.Writer = await DrainAsync(tapped, state.Writer, path, start, shutdown);
                    Release();
                    await Task.Delay(RejoinDelays[Math.Min(rejoins++, RejoinDelays.Length - 1)], ct);
                    acquired = await AcquireAsync(rec, settings, end, ct);
                    if (acquired is null) return;
                    continue;
                }
                rejoins = 0;
                if (tapped is not null)
                {
                    state.Writer = await DrainAsync(tapped, state.Writer, path, start, shutdown);
                    if (now >= end) return;
                    continue;
                }
                state.Writer = await CopyAsync(acquired.Conversion!, follower!, state.Writer, path, shutdown);
                if (follower!.Finished) return;
                // The stream stopped delivering (stuck): stop a little after the end.
                if (now > end + TimeSpan.FromSeconds(30))
                {
                    Note("The stream stopped delivering before the end.");
                    return;
                }
                if (now - lastBytes >= BytesEvery)
                {
                    lastBytes = now;
                    await SaveBytesAsync(state.Writer.Bytes, shutdown);
                }
            }
        }

        /// <summary>What the taps queued, into the file (nothing before the padded start).</summary>
        private async Task<TsRecordingWriter> DrainAsync(TapProgress progress, TsRecordingWriter writer, string path, DateTime start, CancellationToken ct)
        {
            var now = Now;
            if (now < start)
            {
                _queue.Clear();
                return writer;
            }
            using var batch = new MemoryStream();
            while (_queue.TryTake(out var chunk))
            {
                batch.Write(chunk);
                if (batch.Length < 1024 * 1024) continue;
                writer = await WriteAsync(writer, batch, path, ct);
            }
            if (batch.Length > 0) writer = await WriteAsync(writer, batch, path, ct);
            else return writer;
            progress.Took(now, PollInterval);
            return writer;
        }

        private async Task<TsRecordingWriter> WriteAsync(TsRecordingWriter writer, MemoryStream batch, string path, CancellationToken ct)
        {
            if (writer.HasFailed)
            {
                owner._logger.LogWarning("Recording {Id}: the writer stopped ({Error}); continuing the file", id, writer.ErrorTail);
                // A broadcast's subtitles or teletext ffmpeg can't copy: on without them.
                if (_format == RecordingFormat.Original && _subtitles && writer.Produced == 0)
                {
                    _subtitles = false;
                    Note("Recorded without subtitles: they couldn't be copied.");
                }
                await writer.DisposeAsync();
                writer = await TsRecordingWriter.OpenAsync(owner._locator.FfmpegPath!, owner._locator.FfprobePath, path, _format, _subtitles, ct);
            }
            await writer.WriteAsync(batch.GetBuffer().AsMemory(0, (int)batch.Length), ct);
            batch.SetLength(0);
            _wrote = true;
            return writer;
        }

        /// <summary>The format it's made in, once known (a channel that can't be recorded as broadcast is converted).</summary>
        private async Task SaveFormatAsync(CancellationToken ct)
        {
            if (_rec is null || _rec.Format == _format) return;
            _rec.Format = _format;
            await using var db = await owner._dbFactory.CreateDbContextAsync(ct);
            await db.Recordings.Where(r => r.Id == id).ExecuteUpdateAsync(u => u.SetProperty(r => r.Format, _format), ct);
        }

        /// <summary>The recording's row marked as recording, with its file's place (chosen now, unless it's resuming); null path: it can't start.</summary>
        private async Task<(Recording, string?)> PrepareAsync(RecorderSettings settings, CancellationToken ct)
        {
            await using var db = await owner._dbFactory.CreateDbContextAsync(ct);
            var rec = await db.Recordings.FirstAsync(r => r.Id == id, ct);
            string? path = null;
            if (rec.RelativePath is not null && rec.LibraryFolderId is { } folderId
                && await db.LibraryFolders.AsNoTracking().Where(f => f.Id == folderId).Select(f => f.Path).FirstOrDefaultAsync(ct) is { } existing)
            {
                path = Path.Combine(existing, rec.RelativePath);
            }
            else
            {
                var folder = owner._settingsStore.FolderOf(settings);
                if (owner._settingsStore.Prepare(folder) is { } error) Note(error);
                else if (LowOnSpace(settings, folder) is { } low) Note($"Not recorded: the disk is full ({low}).");
                else
                {
                    rec.LibraryFolderId = await RecordingLibrary.FolderIdAsync(db, folder, ct);
                    rec.RelativePath = Unique(folder, RecordingRules.RelativePath(rec.Title, rec.ProgrammeStartUtc, TimeZoneInfo.Local));
                    path = Path.Combine(folder, rec.RelativePath);
                }
            }
            rec.Status = RecordingStatus.Recording;
            rec.StartedAt ??= Now;
            // A file already begun keeps its format; a new one takes the setting.
            _wrote = path is not null && File.Exists(path) && new FileInfo(path).Length > 0;
            if (!_wrote) rec.Format = settings.Format;
            _format = rec.Format;
            await db.SaveChangesAsync(ct);
            return (rec, path);
        }

        /// <summary>A path no other recording has, as .ts or as the .mp4 it may become: " (2)", " (3)"… before the extension.</summary>
        private static string Unique(string folder, string relative)
        {
            var candidate = relative;
            for (var n = 2; File.Exists(Path.Combine(folder, candidate)) || File.Exists(Path.Combine(folder, Path.ChangeExtension(candidate, ".mp4"))); n++)
                candidate = Path.Combine(Path.GetDirectoryName(relative) ?? "", $"{Path.GetFileNameWithoutExtension(relative)} ({n}){Path.GetExtension(relative)}");
            return candidate;
        }

        private static (DateTime Start, DateTime End) Window(Recording rec, RecorderSettings settings) =>
            RecordingRules.Padded(rec.ProgrammeStartUtc, rec.ProgrammeEndUtc, rec.PaddingBeforeMinutes ?? settings.PaddingBeforeMinutes,
                rec.PaddingAfterMinutes ?? settings.PaddingAfterMinutes);

        /// <summary>The padded end as the database says now (the guide may have moved the programme), or null when unchanged or gone.</summary>
        private async Task<DateTime?> ReloadAsync(Recording rec, RecorderSettings settings, CancellationToken ct)
        {
            await using var db = await owner._dbFactory.CreateDbContextAsync(ct);
            var row = await db.Recordings.AsNoTracking().Where(r => r.Id == id)
                .Select(r => new { r.ProgrammeStartUtc, r.ProgrammeEndUtc, r.PaddingBeforeMinutes, r.PaddingAfterMinutes })
                .FirstOrDefaultAsync(ct);
            if (row is null) return null;
            rec.ProgrammeEndUtc = row.ProgrammeEndUtc;
            rec.PaddingAfterMinutes = row.PaddingAfterMinutes;
            return Window(rec, settings).End;
        }

        /// <summary>"3.2 GB free" when the disk has less than the settings keep free, else null.</summary>
        private string? LowOnSpace(RecorderSettings settings, string folder)
        {
            if (settings.MinFreeGb <= 0 || owner._freeSpace.AvailableBytes(folder) is not { } free) return null;
            return free < settings.MinFreeGb * 1_000_000_000L ? $"{free / 1e9:0.0} GB free" : null;
        }

        /// <summary>
        /// Takes the channel, trying again while it's busy or failing, until the end: Converted, its conversion (held for
        /// this recording); as broadcast, a tuner's service tap, or a raw-TS conversion's input. A new recording of a
        /// channel that can't be had as broadcast (HLS) is converted; a tuner channel with no transcode slot free is
        /// recorded as broadcast.
        /// </summary>
        private async Task<Acquired?> AcquireAsync(Recording rec, RecorderSettings settings, DateTime until, CancellationToken ct)
        {
            string? waitedFor = null;
            while (Now < until)
            {
                ResolvedChannel resolved;
                await using (var db = await owner._dbFactory.CreateDbContextAsync(ct))
                {
                    resolved = rec.ChannelId is { } channelId
                        ? await ChannelResolver.ResolveAsync(db, owner._secrets, channelId, includeHidden: true, convert: false, ct)
                        : new ResolvedChannel.Missing();
                }
                switch (resolved)
                {
                    case ResolvedChannel.Missing:
                        Note("The channel is gone.");
                        return null;
                    case ResolvedChannel.Unsupported:
                        Note("This channel can't be recorded.");
                        return null;
                    case ResolvedChannel.Conflict conflict:
                        Note(conflict.Title);
                        return null;
                }
                var evict = settings.Policy == RecorderPolicy.RecordingWins;
                try
                {
                    var acquired = await TakeAsync(resolved, evict, ct);
                    if (acquired is null) return null;
                    if (waitedFor is not null) Note(waitedFor);
                    return _acquired = acquired;
                }
                catch (Exception ex) when (IsExpected(ex) && !ct.IsCancellationRequested)
                {
                    Release();
                    // Every tuner or connection is recording: one past its programme's end gives way, whoever wins otherwise.
                    if (ex is TunerBusyException or SourceBusyException && Resource is { } resource && await owner.YieldPaddingAsync(resource, id))
                        continue;
                    // No transcode slot for a tuner channel: as broadcast needs none (while nothing is written yet).
                    if (ex is RemuxException { Busy: true } && resolved is ResolvedChannel.Tuner && _format == RecordingFormat.Converted && !_wrote)
                    {
                        _format = RecordingFormat.Original;
                        Note("Recorded as broadcast: no transcode slot was free.");
                        continue;
                    }
                    // Otherwise a recording that wins takes one from someone watching live TV (never a film).
                    if (ex is RemuxException { Busy: true } && evict
                        && (await owner._tuners.GiveUpTranscodeAsync("a recording needed its transcode") || await owner._playlists.GiveUpTranscodeAsync("a recording needed its transcode")))
                        continue;
                    if (waitedFor is null) owner._logger.LogInformation("Recording {Title} waits: {Reason}", rec.Title, ex.Message);
                    waitedFor = ex is RemuxException { Busy: true } ? "Waited for a free transcode slot." : $"Waited: {ex.Message}";
                    await Task.Delay(RetryAfter, ct);
                }
            }
            Note(waitedFor ?? "The channel couldn't be recorded in time.");
            return null;
        }

        /// <summary>One try at the channel in the recording's format; null when it can't be recorded in it any more.</summary>
        private async Task<Acquired?> TakeAsync(ResolvedChannel resolved, bool evict, CancellationToken ct)
        {
            if (resolved is ResolvedChannel.Tuner tuner)
            {
                _tuner = true;
                Resource = "tuner:" + tuner.Channel.DeviceKey;
                if (_format == RecordingFormat.Original)
                    return new Acquired(null, await owner._tuners.TapAsync(tuner.Channel, _holder, evict, _queue.Push, ct), null);
                _held = true;
                return new Acquired(await owner._tuners.RecordAsync(tuner.Channel, _holder, evict, ct), null, null);
            }
            var playlist = (ResolvedChannel.Playlist)resolved;
            _tuner = false;
            Resource = "playlist:" + playlist.Channel.SourceId;
            if (_format == RecordingFormat.Original && playlist.Kind != ChannelKind.Ts && !Converted()) return null;
            _held = true;
            var conversion = await owner._playlists.RecordAsync(playlist.Channel, _holder, evict, ct);
            if (_format == RecordingFormat.Converted) return new Acquired(conversion, null, null);
            // As broadcast: what the connection brings, before ffmpeg (one connection for the recording and viewers).
            if (!conversion.InputPiped)
                return Converted() ? new Acquired(conversion, null, null) : null;
            return new Acquired(conversion, null, conversion.TapInput(_queue.Push));
        }

        /// <summary>
        /// The channel can't be had as broadcast (ffmpeg reads its HLS itself): a new recording is converted instead; one
        /// begun as broadcast can't go on in this file.
        /// </summary>
        private bool Converted()
        {
            if (_wrote)
            {
                Note("Stopped: the channel can't be recorded as broadcast any more.");
                return false;
            }
            _format = RecordingFormat.Converted;
            return true;
        }

        private static bool IsExpected(Exception ex) =>
            ex is TunerBusyException or SourceBusyException or RemuxException or StreamUnreachableException or NoSignalException
                or ChannelUnavailableException or TunerException or TimeoutException
            || (ex is OperationCanceledException);

        /// <summary>The new finished segments into the file; a writer whose ffmpeg failed is opened again (it continues the file).</summary>
        private async Task<TsRecordingWriter> CopyAsync(LiveConversion conversion, HlsSegmentFollower follower, TsRecordingWriter writer, string path,
            CancellationToken ct)
        {
            string text;
            try
            {
                text = await SharedFile.ReadAllTextAsync(Path.Combine(conversion.Folder, HlsFfmpeg.PlaylistName), ct);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return writer; // not written yet, or being replaced
            }
            foreach (var segment in follower.Next(conversion.Folder, text))
            {
                if (writer.HasFailed)
                {
                    owner._logger.LogWarning("Recording {Id}: the writer stopped ({Error}); continuing the file", id, writer.ErrorTail);
                    await writer.DisposeAsync();
                    writer = await TsRecordingWriter.OpenAsync(owner._locator.FfmpegPath!, owner._locator.FfprobePath, path, _format, _subtitles, ct);
                }
                try
                {
                    await writer.WriteFileAsync(segment.Path, ct);
                    follower.Took(segment);
                }
                catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
                {
                    follower.Lost(segment);
                }
            }
            return writer;
        }

        private async Task SaveBytesAsync(long bytes, CancellationToken ct)
        {
            await using var db = await owner._dbFactory.CreateDbContextAsync(ct);
            await db.Recordings.Where(r => r.Id == id).ExecuteUpdateAsync(u => u.SetProperty(r => r.Bytes, bytes), ct);
        }

        private void Release()
        {
            if (_acquired is { } acquired)
            {
                _acquired = null;
                acquired.InputTap?.Dispose();
                acquired.Tap?.Dispose();
            }
            if (!_held || _channelId is not { } channelId) return;
            _held = false;
            if (_tuner) owner._tuners.Release(channelId, _holder);
            else owner._playlists.Release(channelId, _holder);
        }

        private static async Task CloseAsync(TsRecordingWriter? writer)
        {
            if (writer is null) return;
            await writer.CloseAsync();
            await writer.DisposeAsync();
        }
    }
}
