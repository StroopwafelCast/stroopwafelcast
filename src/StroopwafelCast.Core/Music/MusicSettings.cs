using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using StroopwafelCast.Core.Data;
using StroopwafelCast.Core.Entities;

namespace StroopwafelCast.Core.Music;

/// <summary>
/// Administration → Music. <see cref="MusicApps"/>: whether music apps may use the Subsonic API.
/// <see cref="ConversionGigabytes"/>: the space converted songs may take (<see cref="AudioConversions"/>).
/// <see cref="ListenBrainz"/>: whether people may have their plays sent to their ListenBrainz account.
/// </summary>
public sealed record MusicSettings(bool MusicApps = true, int ConversionGigabytes = MusicSettings.DefaultConversionGigabytes,
    bool ListenBrainz = false)
{
    public const int DefaultConversionGigabytes = 2;
    public const int MaxConversionGigabytes = 1000;

    public long ConversionBytes => Math.Clamp(ConversionGigabytes, 1, MaxConversionGigabytes) * 1024L * 1024 * 1024;
}

/// <summary>
/// Reads and writes <see cref="MusicSettings"/> as JSON in the <c>music</c> server setting, cached. Turned off, every
/// <c>/rest</c> request is refused before anyone signs in, radio links answer 404 and no new app password is made; the
/// app passwords people have stay, so turning it on again brings their apps back.
/// </summary>
public sealed class MusicSettingsStore(IDbContextFactory<StroopwafelCastDbContext> dbFactory)
{
    public const string Key = "music";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private MusicSettings? _cached;

    public async Task<MusicSettings> GetAsync(CancellationToken ct)
    {
        if (_cached is { } cached) return cached;
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var json = await db.ServerSettings.AsNoTracking().Where(s => s.Key == Key).Select(s => s.Value).FirstOrDefaultAsync(ct);
        MusicSettings settings;
        try
        {
            settings = json is null ? new MusicSettings() : JsonSerializer.Deserialize<MusicSettings>(json, Json) ?? new MusicSettings();
        }
        catch (JsonException)
        {
            settings = new MusicSettings();
        }
        return _cached = settings;
    }

    public async Task SaveAsync(MusicSettings settings, CancellationToken ct)
    {
        var json = JsonSerializer.Serialize(settings, Json);
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var row = await db.ServerSettings.FirstOrDefaultAsync(s => s.Key == Key, ct);
        if (row is null) db.ServerSettings.Add(new ServerSetting { Key = Key, Value = json });
        else row.Value = json;
        await db.SaveChangesAsync(ct);
        _cached = settings;
    }

    /// <summary>What an app is told while music apps are off.</summary>
    public const string TurnedOff = "Music apps are turned off on this server.";
}
