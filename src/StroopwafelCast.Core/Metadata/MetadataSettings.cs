using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using StroopwafelCast.Core.Configuration;
using StroopwafelCast.Core.Data;
using StroopwafelCast.Core.Entities;

namespace StroopwafelCast.Core.Metadata;

/// <summary>
/// Administration → Metadata fetching (docs/metadata.md): what the server fetches and from where, for every library.
/// <see cref="DefaultLanguage"/>: a new library's metadata language. <see cref="Tmdb"/> off: nothing is asked of TMDB.
/// <see cref="TmdbApiKey"/> null: the built-in key. <see cref="Lyrics"/> off: LRCLIB isn't asked (a library's
/// <c>FetchLyrics</c> too). <see cref="LrclibUrl"/> null: lrclib.net, else a self-hosted LRCLIB.
/// </summary>
public sealed record MetadataSettings(
    string DefaultLanguage = "en-US",
    bool Tmdb = true,
    string? TmdbApiKey = null,
    bool Lyrics = true,
    string? LrclibUrl = null)
{
    /// <summary>
    /// StroopwafelCast's own TMDB v3 key (the project's TMDB account), built in so metadata works out of the box. It's
    /// public like every built-in key, and only reads public data. Never logged: it travels in the query string, so the
    /// TMDB HttpClients have no loggers and <c>TmdbClient</c> logs paths only.
    /// </summary>
    public const string BuiltInTmdbApiKey = "0bb46d6244ef651d7b1ef08c6e175f29";

    public const string DefaultLrclibUrl = "https://lrclib.net/";

    /// <summary>The key TMDB is asked with: null while TMDB is off.</summary>
    public string? TmdbKey => !Tmdb ? null : string.IsNullOrWhiteSpace(TmdbApiKey) ? BuiltInTmdbApiKey : TmdbApiKey.Trim();

    /// <summary>The LRCLIB that's asked, ending in a slash.</summary>
    public string Lrclib => string.IsNullOrWhiteSpace(LrclibUrl) ? DefaultLrclibUrl : LrclibUrl.TrimEnd('/') + "/";
}

/// <summary>
/// Reads and writes <see cref="MetadataSettings"/> as JSON in the <c>metadata</c> server setting, cached; read on every
/// TMDB and LRCLIB request, so <see cref="Current"/> is synchronous (loaded once). An own TMDB key is kept encrypted
/// (<see cref="ISecretProtector"/>, like saved passwords); one that can't be read any more (the keys folder lost) falls
/// back to the built-in key.
/// </summary>
public sealed class MetadataSettingsStore(IDbContextFactory<StroopwafelCastDbContext> dbFactory, ISecretProtector secrets)
{
    public const string Key = "metadata";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private MetadataSettings? _cached;

    public MetadataSettings Current => _cached ??= Load();

    private MetadataSettings Load()
    {
        using var db = dbFactory.CreateDbContext();
        var json = db.ServerSettings.AsNoTracking().Where(s => s.Key == Key).Select(s => s.Value).FirstOrDefault();
        if (json is null) return new MetadataSettings();
        try
        {
            var stored = JsonSerializer.Deserialize<MetadataSettings>(json, Json) ?? new MetadataSettings();
            return stored with { TmdbApiKey = stored.TmdbApiKey is { Length: > 0 } key ? secrets.Unprotect(key) : null };
        }
        catch (JsonException)
        {
            return new MetadataSettings();
        }
    }

    public async Task SaveAsync(MetadataSettings settings, CancellationToken ct)
    {
        var stored = settings with { TmdbApiKey = settings.TmdbApiKey is { Length: > 0 } key ? secrets.Protect(key) : null };
        var json = JsonSerializer.Serialize(stored, Json);
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var row = await db.ServerSettings.FirstOrDefaultAsync(s => s.Key == Key, ct);
        if (row is null) db.ServerSettings.Add(new ServerSetting { Key = Key, Value = json });
        else row.Value = json;
        await db.SaveChangesAsync(ct);
        _cached = settings;
    }
}
