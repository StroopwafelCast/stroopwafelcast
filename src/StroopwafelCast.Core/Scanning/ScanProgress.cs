using System.Collections.Concurrent;

namespace StroopwafelCast.Core.Scanning;

public enum ScanPhase
{
    Queued,
    Walking,
    Saving,
    Metadata,
    Probing,
}

/// <summary>Counts stored with the library after a scan.</summary>
public sealed record ScanSummary(
    int Movies,
    int Series,
    int Episodes,
    int Extras,
    int NewFiles,
    int ChangedFiles,
    int MissingFiles,
    int RemovedFiles,
    int Probed,
    int Issues,
    long DurationMs,
    int MetadataUpdated = 0,
    int Unmatched = 0,
    int Artists = 0,
    int Albums = 0,
    int Tracks = 0);

/// <summary>A moment-in-time view of one library's scan, for GET /api/scans.</summary>
public sealed record ScanSnapshot(
    Guid LibraryId,
    ScanPhase Phase,
    int FoldersDone,
    int FoldersTotal,
    int ProbesDone,
    int ProbesTotal,
    int MetadataDone,
    int MetadataTotal,
    int NewFiles,
    int ChangedFiles,
    int MissingFiles,
    string? CurrentPath,
    DateTime StartedAt);

/// <summary>Live progress of queued and running scans. Written by the scanner, read by the API.</summary>
public sealed class ScanProgress
{
    private readonly ConcurrentDictionary<Guid, State> _states = new();
    private long _generation;

    /// <summary>Goes up whenever a scan finishes; clients refetch library data when it changes.</summary>
    public long Generation => Interlocked.Read(ref _generation);

    public IReadOnlyList<ScanSnapshot> Snapshot() =>
        _states.Values.Select(s => s.ToSnapshot()).OrderBy(s => s.Phase == ScanPhase.Queued).ThenBy(s => s.StartedAt).ToList();

    public bool IsActive(Guid libraryId) => _states.ContainsKey(libraryId);

    public void Queued(Guid libraryId) => _states.TryAdd(libraryId, new State(libraryId));

    public State Start(Guid libraryId)
    {
        var state = _states.AddOrUpdate(libraryId, id => new State(id), (_, s) => s);
        state.Begin();
        return state;
    }

    /// <summary>Removes a library's entry (scan finished or dequeued) and bumps the generation.</summary>
    public void Finished(Guid libraryId)
    {
        _states.TryRemove(libraryId, out _);
        Interlocked.Increment(ref _generation);
    }

    public void Dequeued(Guid libraryId) => _states.TryRemove(libraryId, out _);

    public sealed class State(Guid libraryId)
    {
        private readonly Lock _lock = new();
        private ScanPhase _phase = ScanPhase.Queued;
        private DateTime _startedAt = DateTime.UtcNow;
        private string? _currentPath;
        private int _foldersDone, _foldersTotal, _probesDone, _probesTotal, _metadataDone, _metadataTotal, _new, _changed, _missing;

        public void Begin()
        {
            lock (_lock)
            {
                _phase = ScanPhase.Walking;
                _startedAt = DateTime.UtcNow;
            }
        }

        public void Phase(ScanPhase phase, int total = 0)
        {
            lock (_lock)
            {
                _phase = phase;
                if (phase == ScanPhase.Saving) (_foldersDone, _foldersTotal) = (0, total);
                if (phase == ScanPhase.Probing) (_probesDone, _probesTotal) = (0, total);
            }
        }

        public void Walking(string path)
        {
            lock (_lock) _currentPath = path;
        }

        public void FolderSaved(string path, int newFiles, int changedFiles)
        {
            lock (_lock)
            {
                _foldersDone++;
                _currentPath = path;
                _new += newFiles;
                _changed += changedFiles;
            }
        }

        public void Missing(int count)
        {
            lock (_lock) _missing += count;
        }

        public void Metadata(int done, int total)
        {
            lock (_lock)
            {
                _metadataDone = done;
                _metadataTotal = total;
            }
        }

        public void Probed(string path)
        {
            lock (_lock)
            {
                _probesDone++;
                _currentPath = path;
            }
        }

        public ScanSnapshot ToSnapshot()
        {
            lock (_lock)
                return new ScanSnapshot(libraryId, _phase, _foldersDone, _foldersTotal, _probesDone, _probesTotal,
                    _metadataDone, _metadataTotal, _new, _changed, _missing, _currentPath, _startedAt);
        }
    }
}
