using StroopwafelCast.Core.Configuration;
using StroopwafelCast.Core.Data;
using StroopwafelCast.Core.Entities;
using StroopwafelCast.Core.Images;
using Microsoft.EntityFrameworkCore;

namespace StroopwafelCast.Core.LiveTv.Tvheadend;

/// <summary>
/// The login of the tvheadend server a logo is on (its <c>imagecache/</c> asks for one): only a URL under a tvheadend
/// source's own address gets it. The sources are read again at most once a minute.
/// </summary>
public sealed class TvheadendImageLogins(IDbContextFactory<StroopwafelCastDbContext> dbFactory, ISecretProtector secrets, TimeProvider time)
    : IRemoteImageLogins
{
    private static readonly TimeSpan Fresh = TimeSpan.FromMinutes(1);
    private readonly SemaphoreSlim _gate = new(1, 1);
    private (DateTime At, IReadOnlyList<TvheadendCredentials> Servers)? _cache;

    public async ValueTask<HttpLogin?> FindAsync(Uri url, CancellationToken ct)
    {
        foreach (var server in await ServersAsync(ct))
        {
            if (server.Login is not null && Under(url, server.Server)) return server.Login;
        }
        return null;
    }

    /// <summary>The same scheme, host and port, and a path inside the server's.</summary>
    public static bool Under(Uri url, Uri server) =>
        url.Scheme.Equals(server.Scheme, StringComparison.OrdinalIgnoreCase)
        && url.Host.Equals(server.Host, StringComparison.OrdinalIgnoreCase)
        && url.Port == server.Port
        && url.AbsolutePath.StartsWith(server.AbsolutePath, StringComparison.Ordinal);

    /// <summary>Forgets the sources (one was added, changed or removed).</summary>
    public void Invalidate() => _cache = null;

    private async Task<IReadOnlyList<TvheadendCredentials>> ServersAsync(CancellationToken ct)
    {
        var now = time.GetUtcNow().UtcDateTime;
        if (_cache is { } cached && now - cached.At < Fresh) return cached.Servers;
        await _gate.WaitAsync(ct);
        try
        {
            if (_cache is { } again && now - again.At < Fresh) return again.Servers;
            await using var db = await dbFactory.CreateDbContextAsync(ct);
            var sources = await db.M3uSources.AsNoTracking().Where(s => s.Kind == PlaylistKind.Tvheadend).ToListAsync(ct);
            var servers = sources.Select(s => TvheadendSources.Credentials(s, secrets)).OfType<TvheadendCredentials>().ToList();
            _cache = (now, servers);
            return servers;
        }
        finally
        {
            _gate.Release();
        }
    }
}
