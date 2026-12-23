using System.Text.Json;
using System.Text.Json.Serialization;
using StroopwafelCast.Core.Configuration;
using StroopwafelCast.Core.Data;
using StroopwafelCast.Core.Entities;
using Microsoft.EntityFrameworkCore;

namespace StroopwafelCast.Core.Recordings;

/// <summary>
/// The recorder's settings (Administration → Live TV → Recording). <see cref="Folder"/> null: the data directory's
/// <c>recordings</c> folder (<c>/config/recordings</c> in Docker).
/// </summary>
public sealed record RecorderSettings(
    string? Folder = null,
    int PaddingBeforeMinutes = 1,
    int PaddingAfterMinutes = 5,
    RecorderPolicy Policy = RecorderPolicy.RecordingWins,
    int MinFreeGb = 10,
    RecordingFormat Format = RecordingFormat.Converted);

/// <summary>
/// Reads and writes <see cref="RecorderSettings"/> as JSON in the <c>recorder</c> server setting, cached; and the
/// folder recordings go to.
/// </summary>
public sealed class RecorderSettingsStore(IDbContextFactory<StroopwafelCastDbContext> dbFactory, StroopwafelCastPaths paths)
{
    public const string Key = "recorder";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    private RecorderSettings? _cached;

    public string DefaultFolder => Path.Combine(paths.DataDir, "recordings");

    public async Task<RecorderSettings> GetAsync(CancellationToken ct)
    {
        if (_cached is { } cached) return cached;
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var json = await db.ServerSettings.AsNoTracking().Where(s => s.Key == Key).Select(s => s.Value).FirstOrDefaultAsync(ct);
        RecorderSettings settings;
        try
        {
            settings = json is null ? new RecorderSettings() : JsonSerializer.Deserialize<RecorderSettings>(json, Json) ?? new RecorderSettings();
        }
        catch (JsonException)
        {
            settings = new RecorderSettings();
        }
        return _cached = settings;
    }

    public async Task SaveAsync(RecorderSettings settings, CancellationToken ct)
    {
        var json = JsonSerializer.Serialize(settings, Json);
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var row = await db.ServerSettings.FirstOrDefaultAsync(s => s.Key == Key, ct);
        if (row is null) db.ServerSettings.Add(new ServerSetting { Key = Key, Value = json });
        else row.Value = json;
        await db.SaveChangesAsync(ct);
        _cached = settings;
    }

    /// <summary>The folder recordings are written to now.</summary>
    public string FolderOf(RecorderSettings settings) => settings.Folder is { Length: > 0 } folder ? folder : DefaultFolder;

    /// <summary>
    /// Makes sure the folder can take a recording: the default one is created when missing; one the admin chose must
    /// exist (a missing one is usually a disk that isn't mounted, and creating it would fill the system disk). Null when
    /// it's fine, else why not.
    /// </summary>
    public string? Prepare(string folder)
    {
        try
        {
            if (Path.GetFullPath(folder) == Path.GetFullPath(DefaultFolder)) Directory.CreateDirectory(folder);
            if (!Directory.Exists(folder)) return "The recordings folder doesn't exist (is its disk mounted?).";
            var probe = Path.Combine(folder, $".stroopwafelcast-{Guid.NewGuid():N}.tmp");
            File.WriteAllBytes(probe, []);
            File.Delete(probe);
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return $"StroopwafelCast can't write in the recordings folder: {ex.Message}";
        }
    }
}
