using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using StroopwafelCast.Core.Data;
using StroopwafelCast.Core.Entities;

namespace StroopwafelCast.Api.Auth;

/// <summary>Of which sign-ins on a new device administrators get a notice (docs/devices.md).</summary>
public enum NewSignInNotices
{
    /// <summary>Those from outside the home network.</summary>
    Outside,
    Always,
    Never,
}

/// <summary>
/// Administration → Users → Security (docs/sign-in-security.md). <see cref="CodesFromAnywhere"/>: devices away from home may ask
/// for a sign-in code. <see cref="AdminsFromAnywhere"/>: administrators may sign in with their password away from home.
/// Both off by default: only at home. <see cref="AdminsNeedTwoFactor"/>: with <see cref="AdminsFromAnywhere"/>, only
/// administrators who have two-factor authentication. <see cref="TwoFactor"/>: who must have it (docs/two-factor.md).
/// <see cref="Notices"/>: which new sign-ins administrators hear of.
/// </summary>
public sealed record SignInSettings(bool CodesFromAnywhere = false, bool AdminsFromAnywhere = false, bool AdminsNeedTwoFactor = false,
    TwoFactorRequirement TwoFactor = TwoFactorRequirement.NotRequired, NewSignInNotices Notices = NewSignInNotices.Outside);

/// <summary>Reads and writes <see cref="SignInSettings"/> as JSON in the <c>signIn</c> server setting, cached.</summary>
public sealed class SignInSettingsStore(IDbContextFactory<StroopwafelCastDbContext> dbFactory)
{
    public const string Key = "signIn";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    private SignInSettings? _cached;

    public async Task<SignInSettings> GetAsync(CancellationToken ct)
    {
        if (_cached is { } cached) return cached;
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var json = await db.ServerSettings.AsNoTracking().Where(s => s.Key == Key).Select(s => s.Value).FirstOrDefaultAsync(ct);
        SignInSettings settings;
        try
        {
            settings = json is null ? new SignInSettings() : JsonSerializer.Deserialize<SignInSettings>(json, Json) ?? new SignInSettings();
        }
        catch (JsonException)
        {
            settings = new SignInSettings();
        }
        return _cached = settings;
    }

    public async Task SaveAsync(SignInSettings settings, CancellationToken ct)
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
