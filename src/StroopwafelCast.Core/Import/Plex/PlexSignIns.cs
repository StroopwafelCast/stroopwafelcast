using System.Buffers.Text;
using System.Collections.Concurrent;
using System.Security.Cryptography;
using Microsoft.Extensions.Logging;

namespace StroopwafelCast.Core.Import.Plex;

public enum PlexSignInState
{
    Waiting,
    SignedIn,
    Expired,
}

/// <summary>A server the signed-in account reaches.</summary>
public sealed record PlexServerChoice(string Id, string Name, bool Owned, string? Owner, string? Version, bool Online);

public sealed record PlexSignInStatus(PlexSignInState State, string? Account, IReadOnlyList<PlexServerChoice> Servers, string? Error);

public sealed record PlexSignInStart(string Session, string AuthUrl, DateTime ExpiresAt);

/// <summary>
/// "Sign in with Plex" sessions (M11), in memory only: the browser holds a random handle, the token stays here and is
/// never stored, logged or sent anywhere but plex.tv and the chosen server. A session belongs to the admin who
/// started it. It ends, and its token is signed out at plex.tv, when the import is done, when the admin signs out,
/// after 30 minutes unused, or when the app stops; a PIN nobody signed in with expires.
/// </summary>
public sealed class PlexSignIns : IAsyncDisposable, IDisposable
{
    public static readonly TimeSpan IdleTimeout = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan CheckEvery = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan ServersFor = TimeSpan.FromMinutes(1);

    private readonly PlexTv _tv;
    private readonly TimeProvider _time;
    private readonly ILogger<PlexSignIns> _log;
    private readonly ConcurrentDictionary<string, Session> _sessions = new(StringComparer.Ordinal);
    private readonly ITimer _sweep;

    public PlexSignIns(PlexTv tv, TimeProvider time, ILogger<PlexSignIns> log)
    {
        _tv = tv;
        _time = time;
        _log = log;
        _sweep = time.CreateTimer(_ => _ = SweepAsync(), null, TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(1));
    }

    private sealed class Session(string id, Guid owner, long pinId, DateTime expiresAt, DateTime now)
    {
        public string Id { get; } = id;
        public Guid Owner { get; } = owner;
        public long PinId { get; } = pinId;
        public DateTime ExpiresAt { get; set; } = expiresAt;
        public string? Token { get; set; }
        public PlexAccount? Account { get; set; }
        public DateTime LastUsed { get; set; } = now;
        public DateTime LastChecked { get; set; } = DateTime.MinValue;
        public List<PlexResource>? Servers { get; set; }
        public DateTime ServersAt { get; set; }
        public SemaphoreSlim Gate { get; } = new(1, 1);
    }

    private DateTime Now => _time.GetUtcNow().UtcDateTime;

    public int Count => _sessions.Count;

    /// <summary>Asks plex.tv for a PIN and gives the page to sign in on; plex.tv sends the browser on to <paramref name="forwardUrl"/>.</summary>
    public async Task<PlexSignInStart> StartAsync(Guid admin, string? forwardUrl, CancellationToken ct)
    {
        var pin = await _tv.CreatePinAsync(ct);
        var now = Now;
        var expires = pin.ExpiresIn is > 0 and var seconds ? now.AddSeconds(seconds)
            : pin.ExpiresAt is { } at ? at.ToUniversalTime() : now.AddMinutes(15);
        var id = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
        _sessions[id] = new Session(id, admin, pin.Id, expires, now);
        var forward = Uri.TryCreate(forwardUrl, UriKind.Absolute, out var url) && url.Scheme is "http" or "https" ? url.ToString() : null;
        return new PlexSignInStart(id, _tv.AuthUrl(pin.Code!, forward), expires);
    }

    /// <summary>Where a sign-in is (checking plex.tv at most once a second), and the servers once signed in. Null: no such session.</summary>
    public async Task<PlexSignInStatus?> StatusAsync(string id, Guid admin, CancellationToken ct)
    {
        if (Find(id, admin) is not { } session) return null;
        await session.Gate.WaitAsync(ct);
        try
        {
            var now = Now;
            if (session.Token is null)
            {
                if (now >= session.ExpiresAt)
                    return new PlexSignInStatus(PlexSignInState.Expired, null, [], null);
                if (now - session.LastChecked < CheckEvery)
                    return new PlexSignInStatus(PlexSignInState.Waiting, null, [], null);
                session.LastChecked = now;
                var pin = await _tv.PinAsync(session.PinId, ct);
                if (pin is null)
                {
                    session.ExpiresAt = now;
                    return new PlexSignInStatus(PlexSignInState.Expired, null, [], null);
                }
                if (pin.AuthToken is not { Length: > 0 } token)
                    return new PlexSignInStatus(PlexSignInState.Waiting, null, [], null);
                session.Token = token;
                session.Account = await _tv.AccountAsync(token, ct);
                _log.LogInformation("Import: signed in with Plex");
            }

            if (session.Servers is null || now - session.ServersAt > ServersFor)
            {
                session.Servers = await _tv.ServersAsync(session.Token, ct);
                session.ServersAt = now;
            }
            return new PlexSignInStatus(PlexSignInState.SignedIn, session.Account?.Name,
                [.. session.Servers
                    .OrderByDescending(r => r.Owned).ThenBy(r => r.Name, StringComparer.OrdinalIgnoreCase)
                    .Select(r => new PlexServerChoice(r.ClientIdentifier!, r.Name ?? r.ClientIdentifier!, r.Owned,
                        r.Owned ? null : r.SourceTitle, PlexJson.ShortVersion(r.ProductVersion), r.Presence))],
                null);
        }
        catch (ImportException ex)
        {
            return new PlexSignInStatus(session.Token is null ? PlexSignInState.Waiting : PlexSignInState.SignedIn,
                session.Account?.Name, [], ex.Message);
        }
        finally
        {
            session.Gate.Release();
        }
    }

    /// <summary>The session's token once signed in (for this admin only); using it keeps the session alive.</summary>
    public string? Token(string id, Guid admin) => Find(id, admin)?.Token;

    /// <summary>Ends a sign-in and signs its token out at plex.tv. False: there was none (for this admin).</summary>
    public async Task<bool> EndAsync(string id, Guid? admin = null)
    {
        if (admin is { } owner && Find(id, owner) is null) return false;
        if (!_sessions.TryRemove(id, out var session)) return false;
        await SignOutAsync(session);
        return true;
    }

    private Session? Find(string id, Guid admin)
    {
        if (string.IsNullOrEmpty(id) || !_sessions.TryGetValue(id, out var session) || session.Owner != admin)
            return null;
        session.LastUsed = Now;
        return session;
    }

    private async Task SignOutAsync(Session session)
    {
        if (session.Token is not { } token) return;
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await _tv.SignOutAsync(token, cts.Token);
            _log.LogInformation("Import: signed out of Plex");
        }
        catch (Exception ex) when (ex is ImportException or OperationCanceledException)
        {
            _log.LogWarning("Import: couldn't sign out of Plex: {Message}", ex.Message);
        }
    }

    /// <summary>Ends sessions nobody used for <see cref="IdleTimeout"/> and PINs nobody signed in with.</summary>
    public async Task SweepAsync()
    {
        var now = Now;
        foreach (var session in _sessions.Values)
        {
            var expired = session.Token is null && now >= session.ExpiresAt + TimeSpan.FromMinutes(1);
            if ((expired || now - session.LastUsed >= IdleTimeout) && _sessions.TryRemove(session.Id, out _))
                await SignOutAsync(session);
        }
    }

    /// <summary>Disposed synchronously, only the sweep stops: signing out needs plex.tv, so only <see cref="DisposeAsync"/> does.</summary>
    public void Dispose() => _sweep.Dispose();

    public async ValueTask DisposeAsync()
    {
        await _sweep.DisposeAsync();
        var all = _sessions.Values.ToList();
        _sessions.Clear();
        await Task.WhenAny(Task.WhenAll(all.Select(SignOutAsync)), Task.Delay(TimeSpan.FromSeconds(3)));
    }
}
