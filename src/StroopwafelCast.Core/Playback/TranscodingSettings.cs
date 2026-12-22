using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using StroopwafelCast.Core.Data;
using StroopwafelCast.Core.Entities;

namespace StroopwafelCast.Core.Playback;

/// <summary>
/// Administration → System → Status, Transcoding: what converts video. <see cref="Hardware"/> is
/// <c>auto</c> (NVIDIA, else Intel/AMD, else the processor), <c>nvenc</c>, <c>vaapi:&lt;PCI address&gt;</c> or <c>cpu</c>;
/// null when no one chose (then <c>StroopwafelCast:Transcoding:Hardware</c> decides, as before). <see cref="Hdr"/>: where Intel and AMD graphics convert HDR, <c>auto</c> (null too: by
/// measuring), <c>cpu</c> (better colours) or <c>graphics</c> (faster).
/// </summary>
public sealed record TranscodingSettings(string? Hardware = null, string? Hdr = null);

/// <summary>Reads and writes <see cref="TranscodingSettings"/> as JSON in the <c>transcoding</c> server setting, cached.</summary>
public sealed class TranscodingSettingsStore(IDbContextFactory<StroopwafelCastDbContext> dbFactory)
{
    public const string Key = "transcoding";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private TranscodingSettings? _cached;

    public async Task<TranscodingSettings> GetAsync(CancellationToken ct)
    {
        if (_cached is { } cached) return cached;
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var json = await db.ServerSettings.AsNoTracking().Where(s => s.Key == Key).Select(s => s.Value).FirstOrDefaultAsync(ct);
        TranscodingSettings settings;
        try
        {
            settings = json is null ? new TranscodingSettings() : JsonSerializer.Deserialize<TranscodingSettings>(json, Json) ?? new TranscodingSettings();
        }
        catch (JsonException)
        {
            settings = new TranscodingSettings();
        }
        return _cached = settings;
    }

    public async Task SaveAsync(TranscodingSettings settings, CancellationToken ct)
    {
        var json = JsonSerializer.Serialize(settings, Json);
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var row = await db.ServerSettings.FirstOrDefaultAsync(s => s.Key == Key, ct);
        if (row is null) db.ServerSettings.Add(new ServerSetting { Key = Key, Value = json });
        else row.Value = json;
        await db.SaveChangesAsync(ct);
        _cached = settings;
    }
}
