using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using StroopwafelCast.Core.Configuration;
using StroopwafelCast.Core.Data;

namespace StroopwafelCast.Api.Legacy;

/// <summary>
/// What is inside the database from before 0.9.0. Runs after migrating, at every start: values already carried over are
/// left as they are, so a start that was cut off is simply finished by the next.
/// </summary>
public static class LegacyData
{
    public static async Task UpgradeAsync(IServiceProvider services, CancellationToken ct = default)
    {
        var factory = services.GetRequiredService<IDbContextFactory<StroopwafelCastDbContext>>();
        var current = services.GetRequiredService<ISecretProtector>();
        var legacy = services.GetRequiredService<LegacyDataProtection>().Protector(LegacyNames.SecretsPurpose);
        var logger = services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(LegacyData));
        await using var db = await factory.CreateDbContextAsync(ct);

        int moved = 0, unreadable = 0;
        string Carry(string value)
        {
            if (current.Unprotect(value) is not null) return value;
            try
            {
                var secret = legacy.Unprotect(value);
                moved++;
                return current.Protect(secret);
            }
            catch (CryptographicException)
            {
                unreadable++; // made with keys that are gone, as it was before
                return value;
            }
        }

        foreach (var user in await db.Users.Where(u => u.ProtectedAppPassword != null).ToListAsync(ct))
            user.ProtectedAppPassword = Carry(user.ProtectedAppPassword!);
        foreach (var source in await db.M3uSources.Where(s => s.ProtectedPassword != null).ToListAsync(ct))
            source.ProtectedPassword = Carry(source.ProtectedPassword!);
        await db.SaveChangesAsync(ct);
        if (moved > 0) logger.LogInformation("Re-encrypted {Count} saved passwords under the new name", moved);
        if (unreadable > 0) logger.LogWarning("{Count} saved passwords can't be read; enter them again", unreadable);

        // Messages stored on recordings name the app.
        await db.Database.ExecuteSqlAsync(
            $"UPDATE Recordings SET Problem = replace(Problem, {LegacyNames.ProductName}, 'StroopwafelCast') WHERE instr(Problem, {LegacyNames.ProductName}) > 0", ct);
    }
}
