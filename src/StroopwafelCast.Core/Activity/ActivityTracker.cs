using System.Collections.Concurrent;

namespace StroopwafelCast.Core.Activity;

/// <summary>What a player plays: a film, episode or recording; a TV channel; a radio station; songs.</summary>
public enum ActivityKind
{
    Video,
    Live,
    Radio,
    Music,
}

/// <summary>How a video or song reaches the player (see the player's plan): the file itself, copied, sound converted, transcoded.</summary>
public enum ActivityMethod
{
    Direct,
    Remux,
    Audio,
    Transcode,
}

/// <summary>A player's latest report (<c>Player</c> is its own id: the session id converted streams carry too).</summary>
public sealed record ActivitySession(
    Guid UserId,
    string Player,
    ActivityKind Kind,
    Guid? ItemId,
    Guid? ChannelId,
    Guid? StationId,
    long? PositionTicks,
    bool Paused,
    ActivityMethod? Method,
    string? Address,
    string? UserAgent,
    DateTime StartedAt,
    DateTime LastSeen,
    DateTime? Until = null)
{
    /// <summary>Where it is by now: players report every 15 s, so while it plays the time since then is added.</summary>
    public long? PositionAt(DateTime now) => Paused ? PositionTicks : PositionTicks + Math.Max(0, (now - LastSeen).Ticks);
}

/// <summary>
/// What's playing now (Administration → System → Activity), in memory: every player reports while it's open, paused
/// too, and says when it stops. One silent for <see cref="Expiry"/> is gone (a closed tab, a phone that slept);
/// Chrome runs a hidden tab's timers once a minute, so that's longer than a minute.
/// </summary>
public sealed class ActivityTracker(TimeProvider time)
{
    public static TimeSpan Expiry { get; set; } = TimeSpan.FromSeconds(90);
    private const int MaxPerUser = 20;

    private readonly ConcurrentDictionary<(Guid User, string Player), ActivitySession> _sessions = new();

    /// <summary>Records a player's state; <c>StartedAt</c> stays while it plays the same thing.</summary>
    public void Report(ActivitySession report)
    {
        var now = time.GetUtcNow().UtcDateTime;
        var key = (report.UserId, report.Player);
        if (!_sessions.ContainsKey(key) && _sessions.Keys.Count(k => k.User == report.UserId) >= MaxPerUser) return;
        _sessions.AddOrUpdate(key, _ => report with { StartedAt = now, LastSeen = now },
            (_, old) => report with
            {
                StartedAt = old.Kind == report.Kind && old.ItemId == report.ItemId && old.ChannelId == report.ChannelId && old.StationId == report.StationId
                    ? old.StartedAt
                    : now,
                LastSeen = now,
            });
    }

    /// <summary>How long ago a player reported, or null when it isn't open (or never reports).</summary>
    public TimeSpan? SilentFor(Guid userId, string player) =>
        _sessions.TryGetValue((userId, player), out var session) ? time.GetUtcNow().UtcDateTime - session.LastSeen : null;

    public void Stop(Guid userId, string player) => _sessions.TryRemove((userId, player), out _);

    /// <summary>
    /// The players heard from lately, longest playing first. A session with <c>Until</c> (a music app, which says what
    /// it plays once per song) stays until then, however long ago it was heard from.
    /// </summary>
    public IReadOnlyList<ActivitySession> Sessions()
    {
        var now = time.GetUtcNow().UtcDateTime;
        var cutoff = now - Expiry;
        foreach (var (key, session) in _sessions)
            if (session.LastSeen < cutoff && !(session.Until > now))
                _sessions.TryRemove(new KeyValuePair<(Guid, string), ActivitySession>(key, session));
        return _sessions.Values.OrderBy(s => s.StartedAt).ToList();
    }
}
