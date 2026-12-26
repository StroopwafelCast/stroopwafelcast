using StroopwafelCast.Core.Configuration;
using StroopwafelCast.Core.Data;
using StroopwafelCast.Core.Entities;
using StroopwafelCast.Core.Images;
using Microsoft.EntityFrameworkCore;

namespace StroopwafelCast.Core.LiveTv.Tvheadend;

/// <summary>
/// The login of the tvheadend server a logo is on (its <c>imagecache/</c> asks for one): only a URL under a tvheadend
/// source's own address gets it. The sources are read again at most once a minute. And which images may be at home.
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

    public async Task<bool> IsFromHomeAsync(string url, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var sources = await db.M3uSources.Where(s => s.AtHome == true).Select(s => (Guid?)s.Id).ToListAsync(ct);
        var guides = await db.EpgSources.Where(g => g.M3uSourceId == null ? g.AtHome == true : sources.Contains(g.M3uSourceId)).Select(g => g.Id).ToListAsync(ct);
        return sources.Count > 0 && (await db.TvChannels.AnyAsync(c => c.LogoUrl == url && sources.Contains(c.M3uSourceId), ct)
                                     || await db.RadioStations.AnyAsync(s => s.LogoUrl == url && sources.Contains(s.M3uSourceId), ct))
               || guides.Count > 0 && (await db.EpgChannels.AnyAsync(c => c.IconUrl == url && guides.Contains(c.EpgSourceId), ct)
                                       || await db.Programmes.AnyAsync(p => p.IconUrl == url && guides.Contains(p.EpgSourceId), ct));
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
