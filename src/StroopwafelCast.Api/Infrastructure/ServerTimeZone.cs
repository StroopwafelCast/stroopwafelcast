using Microsoft.EntityFrameworkCore;
using StroopwafelCast.Core.Data;
using StroopwafelCast.Core.Entities;

namespace StroopwafelCast.Api.Infrastructure;

/// <summary>
/// The server's time zone, for what's written in local time: recordings' file names and dates, Jellyfin's .nfo dates
/// and the log. Setup keeps the browser's zone (an IANA id such as <c>Europe/Amsterdam</c>) in the <c>timeZone</c>
/// server setting, and startup applies it, so <c>compose.yaml</c> needs no <c>TZ</c>. A <c>TZ</c> set on the process
/// wins (the image sets none; its <c>/etc/localtime</c> is UTC). Applied process-wide by setting <c>TZ</c> and clearing
/// .NET's cached zone, so <see cref="TimeZoneInfo.Local"/>, <see cref="DateTime.Now"/> and the log's times follow.
/// On Windows .NET takes the zone from Windows and ignores <c>TZ</c>: the zone is kept but not applied (Windows' own is
/// the computer's, which is what's wanted there).
/// </summary>
public sealed class ServerTimeZone(IDbContextFactory<StroopwafelCastDbContext> dbFactory, ILogger<ServerTimeZone> logger)
{
    public const string Key = "timeZone";

    /// <summary>The <c>TZ</c> the process started with, read before this class sets one.</summary>
    private readonly string? _fromEnvironment = Environment.GetEnvironmentVariable("TZ") is { Length: > 0 } tz ? tz : null;

    /// <summary>Applies the kept zone, unless <c>TZ</c> was set on the process. Run at startup.</summary>
    public async Task ApplyStoredAsync(CancellationToken ct)
    {
        if (_fromEnvironment is not null || OperatingSystem.IsWindows()) return;
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var kept = await db.ServerSettings.AsNoTracking().Where(s => s.Key == Key).Select(s => s.Value).FirstOrDefaultAsync(ct);
        if (Valid(kept) is { } id) Apply(id);
    }

    /// <summary>Keeps the zone setup was done in and applies it; an unknown id is ignored.</summary>
    public async Task SaveAsync(string? id, CancellationToken ct)
    {
        if (Valid(id) is not { } zone) return;
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var row = await db.ServerSettings.FirstOrDefaultAsync(s => s.Key == Key, ct);
        if (row is null) db.ServerSettings.Add(new ServerSetting { Key = Key, Value = zone });
        else row.Value = zone;
        await db.SaveChangesAsync(ct);
        if (_fromEnvironment is null && !OperatingSystem.IsWindows()) Apply(zone);
    }

    private void Apply(string id)
    {
        if (TimeZoneInfo.Local.Id == id) return;
        Environment.SetEnvironmentVariable("TZ", id);
        TimeZoneInfo.ClearCachedData();
        logger.LogInformation("Time zone: {TimeZone}", TimeZoneInfo.Local.Id);
    }

    private static string? Valid(string? id) =>
        id is { Length: > 0 and <= 64 } && !id.Contains("..") && TimeZoneInfo.TryFindSystemTimeZoneById(id, out var zone) && zone.HasIanaId
            ? zone.Id
            : null;
}
