using System.Linq.Expressions;
using StroopwafelCast.Core.Data;
using StroopwafelCast.Core.Entities;
using StroopwafelCast.Core.Images;
using StroopwafelCast.Core.LiveTv;
using Microsoft.EntityFrameworkCore;

namespace StroopwafelCast.Api.Endpoints;

/// <summary>What an admin edits in the same way on a TV channel and a radio station: the name, the group and the logo.</summary>
internal static class ChannelEdits
{
    public const string TooLarge = "At most 20 MB.";
    public const string NotAPicture = "That isn't a picture this server can read.";

    /// <summary>
    /// The text to show and whether it is the admin's. Empty, or the same as the source's own: back to the source's
    /// (when it isn't known yet, the current text stays until the next refresh or scan).
    /// </summary>
    public static (string? Value, bool Locked) Text(string given, string? own, string? current)
    {
        var text = given.Trim();
        return text.Length == 0 || text == own ? (own ?? current, false) : (text, true);
    }

    /// <summary>A picture sent as the request's body; null when it's over the limit.</summary>
    public static async Task<byte[]?> ReadPictureAsync(HttpRequest http, CancellationToken ct)
    {
        if (http.ContentLength > StoredPicture.MaxBytes) return null;
        using var buffer = new MemoryStream();
        await http.Body.CopyToAsync(buffer, ct);
        return buffer.Length > StoredPicture.MaxBytes ? null : buffer.ToArray();
    }

    /// <summary>
    /// Saves the logo in the request's body over the channel's own. Returns its row (the caller shows it and saves), or
    /// what is wrong with the picture. <paramref name="rows"/> are the channel's logos.
    /// </summary>
    public static async Task<(Artwork? Logo, string? Problem)> ChooseLogoAsync(HttpRequest http, StroopwafelCastDbContext db, ChannelLogos logos,
        Expression<Func<Artwork, bool>> rows, Func<string, Artwork> create, CancellationToken ct)
    {
        if (await ReadPictureAsync(http, ct) is not { } bytes) return (null, TooLarge);
        if (logos.Save(bytes) is not { } saved) return (null, NotAPicture);
        var row = await db.Artwork.Where(rows).FirstOrDefaultAsync(ChannelLogos.Chosen, ct);
        if (row is null) db.Artwork.Add(row = create(saved.Hash));
        row.RelativePath = saved.RelativePath;
        row.Hash = saved.Hash;
        row.Width = saved.Width;
        row.Height = saved.Height;
        row.ModifiedAt = DateTime.UtcNow;
        return (row, null);
    }

    /// <summary>The logo that shows without an admin's.</summary>
    public static ImageRef? OwnLogo(IEnumerable<Artwork> rows) =>
        rows.FirstOrDefault(a => !ChannelLogos.IsChosen(a)) is { } own ? ItemQueries.Ref(own.Id, own.Hash) : null;

    /// <summary>Takes the chosen logo away. Returns the channel's own, or null (the caller shows it and saves).</summary>
    public static async Task<Artwork?> OwnLogoAsync(StroopwafelCastDbContext db, Expression<Func<Artwork, bool>> rows, CancellationToken ct)
    {
        var all = await db.Artwork.Where(rows).ToListAsync(ct);
        db.Artwork.RemoveRange(all.Where(ChannelLogos.IsChosen));
        return all.FirstOrDefault(a => !ChannelLogos.IsChosen(a));
    }
}
