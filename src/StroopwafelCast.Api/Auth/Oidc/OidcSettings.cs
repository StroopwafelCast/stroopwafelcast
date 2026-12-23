using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using StroopwafelCast.Core.Data;
using StroopwafelCast.Core.Entities;

namespace StroopwafelCast.Api.Auth.Oidc;

/// <summary>The sign-in provider (docs/sign-in-provider.md): an OpenID Connect server such as Authentik.</summary>
/// <param name="Preset">Which form the web app shows for it; the server treats all alike.</param>
/// <param name="Name">What the sign-in button calls it.</param>
/// <param name="Issuer">Exactly as the provider spells it: links and tokens name it.</param>
/// <param name="ProtectedSecret">Encrypted (<c>ISecretProtector</c>). Null: a public client, with PKCE alone.</param>
public sealed record OidcSettings(string Preset, string Name, string Issuer, string ClientId, string? ProtectedSecret);

/// <summary>Reads and writes <see cref="OidcSettings"/> as JSON in the <c>signInProvider</c> server setting, cached. Null: none.</summary>
public sealed class OidcSettingsStore(IDbContextFactory<StroopwafelCastDbContext> dbFactory)
{
    public const string Key = "signInProvider";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private sealed record Cached(OidcSettings? Settings);
    private volatile Cached? _cached;

    public async ValueTask<OidcSettings?> GetAsync(CancellationToken ct)
    {
        if (_cached is { } cached) return cached.Settings;
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var json = await db.ServerSettings.AsNoTracking().Where(s => s.Key == Key).Select(s => s.Value).FirstOrDefaultAsync(ct);
        OidcSettings? settings = null;
        try
        {
            settings = json is null ? null : JsonSerializer.Deserialize<OidcSettings>(json, Json);
        }
        catch (JsonException) { }
        _cached = new Cached(settings);
        return settings;
    }

    public async Task SaveAsync(OidcSettings? settings, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var row = await db.ServerSettings.FirstOrDefaultAsync(s => s.Key == Key, ct);
        if (settings is null)
        {
            if (row is not null) db.ServerSettings.Remove(row);
        }
        else
        {
            var json = JsonSerializer.Serialize(settings, Json);
            if (row is null) db.ServerSettings.Add(new ServerSetting { Key = Key, Value = json });
            else row.Value = json;
        }
        await db.SaveChangesAsync(ct);
        _cached = new Cached(settings);
    }
}
