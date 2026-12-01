using System.Buffers.Text;
using System.Collections.Concurrent;
using System.Security.Cryptography;
using StroopwafelCast.Core.Configuration;
using Microsoft.Extensions.Logging;

namespace StroopwafelCast.Core.Import.Jellyfin;

/// <summary>
/// Signing in to Jellyfin or Emby for the import (M11), like <see cref="Plex.PlexSignIns"/>: the password goes to the
/// server once and is never kept; the access token it gives stays here, in memory only, and the browser holds a random
/// handle that only the admin who signed in can use. A sign-in ends, and is signed out there (<c>Sessions/Logout</c>),
/// when the import is done, when the admin signs out, after 30 minutes unused, or when the app stops. The server lists
/// one "StroopwafelCast" device per install: the device id is made once and kept in <c>data/import</c>.
/// </summary>
public sealed class JellyfinSignIns : IAsyncDisposable, IDisposable
{
    public static readonly TimeSpan IdleTimeout = TimeSpan.FromMinutes(30);

    private readonly IHttpClientFactory _http;
    private readonly InstallId _deviceId;
    private readonly TimeProvider _time;
    private readonly ILogger<JellyfinSignIns> _log;
    private readonly ConcurrentDictionary<string, Session> _sessions = new(StringComparer.Ordinal);
    private readonly ITimer _sweep;

    public JellyfinSignIns(IHttpClientFactory http, StroopwafelCastPaths paths, TimeProvider time, ILogger<JellyfinSignIns> log)
    {
        _http = http;
        _deviceId = new InstallId(Path.Combine(paths.DataDir, "import", "jellyfin-device-id"));
        _time = time;
        _log = log;
        _sweep = time.CreateTimer(_ => _ = SweepAsync(), null, TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(1));
    }

    private sealed class Session(string id, Guid owner, JellyfinLogin login, DateTime now)
    {
        public string Id { get; } = id;
        public Guid Owner { get; } = owner;
        public JellyfinLogin Login { get; } = login;
        public DateTime LastUsed { get; set; } = now;
    }

    private DateTime Now => _time.GetUtcNow().UtcDateTime;

    public int Count => _sessions.Count;

    /// <summary>This install's device id there.</summary>
    public string DeviceId => _deviceId.Value;

    /// <summary>Signs in at the server and keeps the sign-in for <paramref name="admin"/>: its handle and what it is.</summary>
    public async Task<(string Session, JellyfinLogin Login)> StartAsync(Guid admin, string? url, string? username, string? password,
        CancellationToken ct)
    {
        var login = await JellyfinClient.SignInAsync(HttpClient(), url, username, password, DeviceId, ct);
        var id = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
        _sessions[id] = new Session(id, admin, login, Now);
        _log.LogInformation("Import: signed in to {Host} ({Product})", login.Server.Host, login.Product);
        return (id, login);
    }

    /// <summary>The sign-in behind a handle (for this admin only); using it keeps it alive. Null: there's none.</summary>
    public JellyfinLogin? Login(string id, Guid admin) => Find(id, admin)?.Login;

    /// <summary>A client for a sign-in: nothing is asked until it's used.</summary>
    public JellyfinClient Open(JellyfinLogin login) => JellyfinClient.Resume(HttpClient(), login);

    /// <summary>Ends a sign-in and signs it out there. False: there was none (for this admin).</summary>
    public async Task<bool> EndAsync(string id, Guid? admin = null)
    {
        if (admin is { } owner && Find(id, owner) is null) return false;
        if (!_sessions.TryRemove(id, out var session)) return false;
        await SignOutAsync(session);
        return true;
    }

    private HttpClient HttpClient() => _http.CreateClient(JellyfinClient.HttpClientName);

    private Session? Find(string id, Guid admin)
    {
        if (string.IsNullOrEmpty(id) || !_sessions.TryGetValue(id, out var session) || session.Owner != admin)
            return null;
        session.LastUsed = Now;
        return session;
    }

    private async Task SignOutAsync(Session session)
    {
        var host = session.Login.Server.Host;
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await Open(session.Login).SignOutAsync(cts.Token);
            _log.LogInformation("Import: signed out of {Host}", host);
        }
        catch (Exception ex) when (ex is ImportException or OperationCanceledException)
        {
            _log.LogWarning("Import: couldn't sign out of {Host}: {Message}", host, ex.Message);
        }
    }

    /// <summary>Ends sign-ins nobody used for <see cref="IdleTimeout"/>.</summary>
    public async Task SweepAsync()
    {
        var now = Now;
        foreach (var session in _sessions.Values)
        {
            if (now - session.LastUsed >= IdleTimeout && _sessions.TryRemove(session.Id, out _))
                await SignOutAsync(session);
        }
    }

    /// <summary>Disposed synchronously, only the sweep stops: signing out needs the server, so only <see cref="DisposeAsync"/> does.</summary>
    public void Dispose() => _sweep.Dispose();

    public async ValueTask DisposeAsync()
    {
        await _sweep.DisposeAsync();
        var all = _sessions.Values.ToList();
        _sessions.Clear();
        await Task.WhenAny(Task.WhenAll(all.Select(SignOutAsync)), Task.Delay(TimeSpan.FromSeconds(3)));
    }
}
