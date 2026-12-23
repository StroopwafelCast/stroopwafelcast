using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using SkiaSharp;
using StroopwafelCast.Core.Configuration;
using StroopwafelCast.Core.Data;
using StroopwafelCast.Core.Entities;
using StroopwafelCast.Core.Images;

namespace StroopwafelCast.Core.Branding;

/// <summary>
/// What an administrator made of this server's looks (docs/branding.md); null is StroopwafelCast's own. The pictures are
/// file names in data/images/branding, named by their contents, so the name without its extension is also the version.
/// </summary>
public sealed record BrandingSettings(string? Name = null, string? Icon = null, string? Banner = null)
{
    public string? IconVersion => Path.GetFileNameWithoutExtension(Icon);
    public string? BannerVersion => Path.GetFileNameWithoutExtension(Banner);
}

/// <summary>Reads and writes <see cref="BrandingSettings"/> as JSON in the <c>branding</c> server setting, cached: health has them.</summary>
public sealed class BrandingStore(IDbContextFactory<StroopwafelCastDbContext> dbFactory, StroopwafelCastPaths paths)
{
    public const string Key = "branding";
    public const string ProductName = "StroopwafelCast";
    public const string Folder = "branding";
    public const int MaxName = 40;
    public const int IconSize = 512;
    public const int BannerWidth = 800, BannerHeight = 200;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly SemaphoreSlim _gate = new(1, 1);
    private volatile BrandingSettings? _cached;

    public async Task<BrandingSettings> GetAsync(CancellationToken ct)
    {
        if (_cached is { } cached) return cached;
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var json = await db.ServerSettings.AsNoTracking().Where(s => s.Key == Key).Select(s => s.Value).FirstOrDefaultAsync(ct);
        try
        {
            return _cached = json is null ? new BrandingSettings() : JsonSerializer.Deserialize<BrandingSettings>(json, Json) ?? new BrandingSettings();
        }
        catch (JsonException)
        {
            return _cached = new BrandingSettings();
        }
    }

    /// <summary>A name as it's kept: one line, null when it's empty or the product's own.</summary>
    public static string? CleanName(string? name)
    {
        var clean = string.Join(' ', new string([.. (name ?? "").Select(c => char.IsControl(c) ? ' ' : c)]).Split(' ', StringSplitOptions.RemoveEmptyEntries));
        return clean.Length == 0 || clean == ProductName ? null : clean;
    }

    public Task<BrandingSettings> SetNameAsync(string? name, CancellationToken ct) => ChangeAsync(s => s with { Name = CleanName(name) }, ct);

    /// <summary>The server's icon (null: the product's own again); false when it isn't a picture.</summary>
    public async Task<bool> SetIconAsync(byte[]? bytes, CancellationToken ct)
    {
        string? file = null;
        if (bytes is not null && (file = SaveSquare(bytes)) is null) return false;
        await ChangeAsync(s => s with { Icon = file }, ct);
        return true;
    }

    /// <summary>The picture in place of the logo and name (null: those again); false when it isn't a picture.</summary>
    public async Task<bool> SetBannerAsync(byte[]? bytes, CancellationToken ct)
    {
        string? file = null;
        if (bytes is not null && (file = Save(bytes, BannerWidth, BannerHeight)?.File) is null) return false;
        await ChangeAsync(s => s with { Banner = file }, ct);
        return true;
    }

    /// <summary>The file of a picture that is set, or null when it's gone.</summary>
    public string? PathOf(string? file) =>
        file is not null && Path.GetFileName(file) == file && Path.Combine(paths.ImagesDir, Folder, file) is var path && File.Exists(path) ? path : null;

    private async Task<BrandingSettings> ChangeAsync(Func<BrandingSettings, BrandingSettings> change, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var old = await GetAsync(ct);
            var settings = change(old);
            await using var db = await dbFactory.CreateDbContextAsync(ct);
            var row = await db.ServerSettings.FirstOrDefaultAsync(s => s.Key == Key, ct);
            var json = JsonSerializer.Serialize(new { settings.Name, settings.Icon, settings.Banner }, Json);
            if (row is null) db.ServerSettings.Add(new ServerSetting { Key = Key, Value = json });
            else row.Value = json;
            await db.SaveChangesAsync(ct);
            _cached = settings;
            foreach (var file in new[] { old.Icon, old.Banner })
                if (file is not null && file != settings.Icon && file != settings.Banner) Delete(file);
            return settings;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>An icon that isn't square gets see-through edges, so nothing of it is cut off and no page stretches it.</summary>
    private string? SaveSquare(byte[] bytes)
    {
        if (Save(bytes, IconSize, IconSize) is not { } saved) return null;
        if (saved.Width == saved.Height) return saved.File;
        var side = Math.Max(saved.Width, saved.Height);
        using var picture = SKBitmap.Decode(Path.Combine(paths.ImagesDir, Folder, saved.File));
        using var square = new SKBitmap(new SKImageInfo(side, side, SKColorType.Rgba8888, SKAlphaType.Premul));
        using (var canvas = new SKCanvas(square))
        {
            canvas.Clear(SKColors.Transparent);
            canvas.DrawBitmap(picture, (side - saved.Width) / 2f, (side - saved.Height) / 2f, SKSamplingOptions.Default);
        }
        using var image = SKImage.FromBitmap(square);
        using var png = image.Encode(SKEncodedImageFormat.Png, 100);
        Delete(saved.File);
        return Save(png.ToArray(), IconSize, IconSize)?.File;
    }

    private (string File, int Width, int Height)? Save(byte[] bytes, int maxWidth, int maxHeight) =>
        StoredPicture.Save(bytes, paths.ImagesDir, Folder, maxWidth, maxHeight, SKEncodedImageFormat.Png) is { } saved
            ? (Path.GetFileName(saved.RelativePath), saved.Width, saved.Height)
            : null;

    private void Delete(string file)
    {
        if (PathOf(file) is not { } path) return;
        try { File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
