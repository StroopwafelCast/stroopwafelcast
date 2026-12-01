using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using StroopwafelCast.Core.Data;
using StroopwafelCast.Core.Entities;

namespace StroopwafelCast.Api.Infrastructure;

/// <summary>
/// This server's id: made once and kept as JSON in the <c>server</c> server setting, so apps know it again at another
/// address (the Xbox app finds a moved server by it, docs/discovery.md) and don't list it twice when found two ways.
/// Made at startup (<see cref="EnsureAsync"/>), so <c>/api/health</c> never writes. A restored backup keeps it.
/// </summary>
public sealed class ServerIdentity(IDbContextFactory<StroopwafelCastDbContext> dbFactory)
{
    public const string Key = "server";

    private sealed record Stored(string? Id);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly SemaphoreSlim _gate = new(1, 1);
    private string? _id;

    /// <summary>The id, 32 hex characters; made and saved the first time.</summary>
    public async Task<string> EnsureAsync(CancellationToken ct)
    {
        if (_id is { } id) return id;
        await _gate.WaitAsync(ct);
        try
        {
            if (_id is { } made) return made;
            await using var db = await dbFactory.CreateDbContextAsync(ct);
            var row = await db.ServerSettings.FirstOrDefaultAsync(s => s.Key == Key, ct);
            if (Parse(row?.Value) is { } kept) return _id = kept;
            var fresh = Guid.NewGuid().ToString("N");
            var json = JsonSerializer.Serialize(new Stored(fresh), Json);
            if (row is null) db.ServerSettings.Add(new ServerSetting { Key = Key, Value = json });
            else row.Value = json;
            await db.SaveChangesAsync(ct);
            return _id = fresh;
        }
        finally
        {
            _gate.Release();
        }
    }

    private static string? Parse(string? json)
    {
        if (json is null) return null;
        try
        {
            return JsonSerializer.Deserialize<Stored>(json, Json)?.Id is { Length: 32 } id && id.All(char.IsAsciiHexDigitLower) ? id : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
