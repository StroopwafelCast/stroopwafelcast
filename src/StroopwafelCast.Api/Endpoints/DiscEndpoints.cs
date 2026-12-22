using System.Security.Claims;
using StroopwafelCast.Api.Auth;
using StroopwafelCast.Core.Data;
using StroopwafelCast.Core.Discs;
using StroopwafelCast.Core.Entities;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Microsoft.Net.Http.Headers;
using StroopwafelCast.Api.Infrastructure;

namespace StroopwafelCast.Api.Endpoints;

/// <summary>
/// DVD discs (M14): the disc's program for the browser's DVD virtual machine, its prepared menu cells and their
/// pictures and music, and each user's player state (so the disc's own Resume works next time).
/// </summary>
public static class DiscEndpoints
{
    public static void MapDiscEndpoints(this IEndpointRouteBuilder api)
    {
        var group = api.MapGroup("/discs/{fileId:guid}").WithTags("Discs").RequireAuthorization().RequireFileAccess("fileId");
        group.MapGet("/", ProgramAsync);
        group.MapGet("/cells/{key}", CellAsync);
        group.MapGet("/assets/{name}", AssetAsync).ExcludeFromDescription();
        group.MapPut("/state", SaveStateAsync);
        group.MapPost("/problems", ProblemAsync);
        group.MapGet("/subtitles", SubtitlesAsync);
        group.MapGet("/extras", ExtrasAsync);
        group.MapGet("/extras/picture", ExtraPictureAsync).ExcludeFromDescription();
    }

    /// <summary>The videos on a DVD or Blu-ray besides the film, for the item page (see <see cref="DiscExtras"/>).</summary>
    private static async Task<Results<Ok<List<DiscExtraResponse>>, ProblemHttpResult>> ExtrasAsync(
        Guid fileId, DiscExtras discs, CancellationToken ct)
    {
        try
        {
            var (extras, stamp) = await discs.ListAsync(fileId, ct);
            return TypedResults.Ok(extras.Select(e => new DiscExtraResponse(e.Title.ToString(), e.Number, e.Duration, e.Chapters,
                $"/api/discs/{fileId}/extras/picture?title={Uri.EscapeDataString(e.Title.ToString())}&v={stamp}")).ToList());
        }
        catch (Exception ex) when (ex is DvdException or IOException or UnauthorizedAccessException)
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status422UnprocessableEntity, title: $"The disc couldn't be read: {ex.Message}");
        }
    }

    /// <summary>A picture from an extra, made when first asked for; its address names the disc copy, so it's cached for good.</summary>
    private static async Task<IResult> ExtraPictureAsync(Guid fileId, string title, string v, HttpContext http, DiscExtras discs, CancellationToken ct)
    {
        try
        {
            if (!DvdTitleRef.TryParse(title, out var parsed) || await discs.PictureAsync(fileId, parsed, v, ct) is not { } path) return TypedResults.NotFound();
            http.Response.Headers.CacheControl = "private, max-age=31536000, immutable";
            return new SharedFileResult(path, "image/jpeg", enableRangeProcessing: false);
        }
        catch (Exception ex) when (ex is DvdException or IOException or UnauthorizedAccessException)
        {
            return TypedResults.NotFound();
        }
    }

    /// <summary>
    /// A title's subtitles for the player to draw: logical subpicture stream <paramref name="stream"/> of
    /// <paramref name="title"/> ("1:1") at <paramref name="angle"/>, the units read since byte <paramref name="offset"/>.
    /// The first ask starts reading the title from <paramref name="from"/> seconds in; until <c>complete</c>, ask again
    /// from <c>next</c>.
    /// </summary>
    private static async Task<Results<Ok<DvdSubtitlePage>, ProblemHttpResult>> SubtitlesAsync(
        Guid fileId, string title, int stream, int? angle, double? from, long? offset, DvdSubtitles subtitles, CancellationToken ct)
    {
        if (!DvdTitleRef.TryParse(title, out var parsed))
            return TypedResults.Problem(statusCode: StatusCodes.Status400BadRequest, title: "title must look like \"1:1\".");
        try
        {
            return TypedResults.Ok(await subtitles.PageAsync(fileId, parsed, angle ?? 1, stream, Math.Max(0, from ?? 0), Math.Max(0, offset ?? 0), ct));
        }
        catch (Exception ex) when (ex is DvdException or IOException or UnauthorizedAccessException)
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status422UnprocessableEntity, title: ex.Message);
        }
    }

    /// <summary>Everything the virtual machine runs: menus, program chains with their commands, titles, streams.</summary>
    private static async Task<Results<Ok<DvdProgram>, ProblemHttpResult>> ProgramAsync(
        Guid fileId, ClaimsPrincipal principal, StroopwafelCastDbContext db, DvdMenuPreparer preparer, DvdCatalog catalog, CancellationToken ct)
    {
        DvdDisc disc;
        Guid itemId;
        try
        {
            var (fullPath, size, modified) = await preparer.DiscFileAsync(fileId, ct);
            (_, disc) = await Task.Run(() => catalog.Get(fullPath, size, modified), ct);
            itemId = await db.MediaFiles.Where(f => f.Id == fileId).Select(f => f.ItemId).FirstAsync(ct);
        }
        catch (Exception ex) when (ex is DvdException or IOException or UnauthorizedAccessException)
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status422UnprocessableEntity, title: $"The disc couldn't be read: {ex.Message}");
        }
        var userId = principal.GetUserId();
        var user = await db.UserItemData.AsNoTracking().Where(d => d.UserId == userId && d.ItemId == itemId)
            .Select(d => new { d.DiscState, d.PositionTicks }).FirstOrDefaultAsync(ct);
        var main = DvdProbe.MainTitle(disc);
        return TypedResults.Ok(new DvdProgram(fileId, itemId, main?.ToString(), Vmg(disc.Vmg),
            disc.TitleSets.Select(TitleSet).ToList(), user?.DiscState, (user?.PositionTicks ?? 0) / (double)TimeSpan.TicksPerSecond));
    }

    private static async Task<Results<Ok<DvdMenuCell>, ProblemHttpResult>> CellAsync(
        Guid fileId, string key, DvdMenuPreparer preparer, CancellationToken ct)
    {
        try
        {
            return TypedResults.Ok(await preparer.CellAsync(fileId, key, ct));
        }
        catch (Exception ex) when (ex is DvdException or IOException or UnauthorizedAccessException)
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status422UnprocessableEntity, title: $"The menu couldn't be prepared: {ex.Message}");
        }
    }

    /// <summary>A prepared picture or music file; named by the disc copy's stamp, so it's cached for good.</summary>
    private static async Task<IResult> AssetAsync(Guid fileId, string name, HttpContext http, DvdMenuPreparer preparer, CancellationToken ct)
    {
        string? path;
        try
        {
            path = await preparer.AssetAsync(fileId, name, ct);
        }
        catch (DvdException ex)
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status404NotFound, title: ex.Message);
        }
        if (path is null) return TypedResults.NotFound();
        http.Response.Headers.CacheControl = "private, max-age=31536000, immutable";
        var type = Path.GetExtension(name) switch { ".jpg" => "image/jpeg", ".m4a" => "audio/mp4", _ => "video/mp4" };
        return new SharedFileResult(path, type, enableRangeProcessing: true);
    }

    /// <summary>The DVD player's state when this user left a title (registers, where to resume).</summary>
    private static async Task<Results<NoContent, NotFound, ProblemHttpResult>> SaveStateAsync(
        Guid fileId, DiscStateRequest request, ClaimsPrincipal principal, StroopwafelCastDbContext db, CancellationToken ct)
    {
        if (request.State.Length > 16 * 1024)
            return TypedResults.Problem(statusCode: StatusCodes.Status400BadRequest, title: "The disc state is too large.");
        var file = await db.MediaFiles.AsNoTracking().Where(f => f.Id == fileId).Select(f => new { f.ItemId, f.RelativePath }).FirstOrDefaultAsync(ct);
        if (file is null || !DvdProbe.IsDisc(file.RelativePath)) return TypedResults.NotFound();
        var userId = principal.GetUserId();
        var row = await db.UserItemData.FirstOrDefaultAsync(d => d.UserId == userId && d.ItemId == file.ItemId, ct);
        if (row is null)
        {
            row = new UserItemData { UserId = userId, ItemId = file.ItemId };
            db.UserItemData.Add(row);
        }
        row.DiscState = request.State;
        row.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        return TypedResults.NoContent();
    }

    /// <summary>
    /// A client couldn't show the disc's menu and played the film instead: written to the server's log (a warning
    /// naming the disc, the user and the client), so it can be looked into. Nothing is kept.
    /// </summary>
    private static async Task<Results<NoContent, NotFound>> ProblemAsync(
        Guid fileId, DiscProblemRequest request, HttpContext http, ClaimsPrincipal principal, StroopwafelCastDbContext db,
        ILoggerFactory loggers, CancellationToken ct)
    {
        var path = await db.MediaFiles.AsNoTracking().Where(f => f.Id == fileId).Select(f => f.RelativePath).FirstOrDefaultAsync(ct);
        if (path is null || !DvdProbe.IsDisc(path)) return TypedResults.NotFound();
        loggers.CreateLogger("StroopwafelCast.Discs").LogWarning(
            "The menu of {Path} failed for {User} ({Client}), the movie played instead: {Problem}",
            path, principal.FindFirstValue(ClaimTypes.Name) ?? "?", DiscProblems.Clean(http.Request.Headers.UserAgent.ToString(), 120),
            DiscProblems.Clean(request.Problem, DiscProblems.MaxLength));
        return TypedResults.NoContent();
    }

    // ---- The program ---------------------------------------------------------------------------

    private static DvdProgramVmg Vmg(DvdVmg vmg) => new(
        vmg.FirstPlay is { } fp ? Pgc(fp, 0, menu: true) : null,
        vmg.Titles.Select(t => new DvdProgramTitle(t.Vts, t.VtsTitle, t.Parts, t.Angles)).ToList(),
        Languages(vmg.Menus, 0),
        Video(vmg.MenuVideo),
        vmg.RegionMask);

    private static DvdProgramTitleSet TitleSet(DvdTitleSet vts) => new(
        vts.Number,
        Languages(vts.Menus, vts.Number),
        vts.Pgcs.Select(p => Pgc(p, vts.Number, menu: false)).ToList(),
        vts.Parts.Select(parts => (IReadOnlyList<DvdProgramPart>)parts.Select(p => new DvdProgramPart(p.Pgcn, p.Pgn)).ToList()).ToList(),
        Video(vts.Video),
        Video(vts.MenuVideo),
        vts.Audio.Select(a => new DvdProgramAudio(a.Language, a.Coding, a.Channels, a.Extension)).ToList(),
        vts.Subpictures.Select(s => new DvdProgramSubpicture(s.Language, s.Extension)).ToList());

    private static List<DvdProgramLanguage> Languages(IReadOnlyList<DvdMenuLanguage> menus, int vts) =>
        menus.Select(l => new DvdProgramLanguage(l.Language,
            l.Pgcs.Select(m => new DvdProgramMenu(m.MenuType, m.Entry, Pgc(m.Pgc, vts, menu: true))).ToList())).ToList();

    private static DvdProgramPgc Pgc(DvdPgc pgc, int vts, bool menu) => new(
        Math.Round(pgc.Duration, 3),
        pgc.ProgramCells,
        pgc.Cells.Select(c => new DvdProgramCell(Math.Round(c.Duration, 3), c.StillTime, c.Command,
            menu ? DvdMenuPreparer.MenuKey(vts, c) : null, c.BlockMode, c.BlockType)).ToList(),
        pgc.PreCommands.Select(Hex).ToList(),
        pgc.PostCommands.Select(Hex).ToList(),
        pgc.CellCommands.Select(Hex).ToList(),
        pgc.NextPgcn, pgc.PrevPgcn, pgc.GoUpPgcn, pgc.StillTime, pgc.PlaybackMode,
        pgc.AudioStreams,
        pgc.SubpictureStreams.Select(s => s is null ? null : new DvdProgramStreams(s.Normal, s.Wide, s.Letterbox, s.PanScan)).ToList(),
        pgc.Palette.Select(Rgb).ToList());

    private static DvdProgramVideo Video(DvdVideoAttributes v) => new(v.Widescreen, v.Pal, v.Width, v.Height);

    private static string Hex(byte[] command) => Convert.ToHexString(command).ToLowerInvariant();

    /// <summary>A palette entry (0x00YYCrCb, ITU-R BT.601 studio range) as "#rrggbb".</summary>
    internal static string Rgb(uint ycrcb) => "#" + DvdColours.Rgb(ycrcb);
}

/// <summary>
/// A DVD as its virtual machine runs it. <c>MainTitle</c>: the longest title's program chain ("1:1"). <c>State</c>: what
/// this user's player saved when they last left a title (opaque JSON); <c>Position</c>: their resume point in the main
/// title, in seconds (0: none).
/// </summary>
public sealed record DvdProgram(
    Guid FileId,
    Guid ItemId,
    string? MainTitle,
    DvdProgramVmg Vmg,
    IReadOnlyList<DvdProgramTitleSet> TitleSets,
    string? State,
    double Position);

/// <summary>
/// The video manager: first play, the title table and the top-level menus. <c>RegionMask</c>: a set bit forbids that
/// region (bit 0 region 1).
/// </summary>
public sealed record DvdProgramVmg(DvdProgramPgc? FirstPlay, IReadOnlyList<DvdProgramTitle> Titles, IReadOnlyList<DvdProgramLanguage> Menus,
    DvdProgramVideo MenuVideo, int RegionMask);

public sealed record DvdProgramTitle(int Vts, int VtsTitle, int Parts, int Angles);

/// <summary>The menus of one language (ISO 639-1, "" when the disc doesn't say).</summary>
public sealed record DvdProgramLanguage(string Language, IReadOnlyList<DvdProgramMenu> Pgcs);

/// <summary>A menu PGC. <c>MenuType</c> (entry PGCs): 2 title, 3 root, 4 subpicture, 5 audio, 6 angle, 7 chapters.</summary>
public sealed record DvdProgramMenu(int MenuType, bool Entry, DvdProgramPgc Pgc);

public sealed record DvdProgramTitleSet(
    int Number,
    IReadOnlyList<DvdProgramLanguage> Menus,
    IReadOnlyList<DvdProgramPgc> Pgcs,
    IReadOnlyList<IReadOnlyList<DvdProgramPart>> Parts,
    DvdProgramVideo Video,
    DvdProgramVideo MenuVideo,
    IReadOnlyList<DvdProgramAudio> Audio,
    IReadOnlyList<DvdProgramSubpicture> Subpictures);

/// <summary>A chapter: the PGC and program it starts at (both 1-based).</summary>
public sealed record DvdProgramPart(int Pgcn, int Pgn);

/// <summary>
/// A program chain: commands (16 hex digits each) around cells grouped into programs (<c>Programs</c>: each program's
/// first cell, 1-based). <c>Audio</c>: logical audio stream → physical (null: not available); <c>Subpictures</c> the
/// same per display; <c>Palette</c>: 16 colours for the subpictures.
/// </summary>
public sealed record DvdProgramPgc(
    double Duration,
    IReadOnlyList<int> Programs,
    IReadOnlyList<DvdProgramCell> Cells,
    IReadOnlyList<string> Pre,
    IReadOnlyList<string> Post,
    IReadOnlyList<string> CellCommands,
    int Next,
    int Prev,
    int GoUp,
    int Still,
    int Mode,
    IReadOnlyList<int?> Audio,
    IReadOnlyList<DvdProgramStreams?> Subpictures,
    IReadOnlyList<string> Palette);

/// <summary>
/// A cell. <c>Still</c>: 0 none, 1–254 seconds, 255 until a button is pressed. <c>Command</c>: the cell command run
/// after it (1-based, 0 none). <c>Key</c>: a menu cell's prepared form (<c>GET /api/discs/{file}/cells/{key}</c>).
/// </summary>
public sealed record DvdProgramCell(double Duration, int Still, int Command, string? Key, int BlockMode, int BlockType);

public sealed record DvdProgramStreams(int Normal, int Wide, int Letterbox, int PanScan);

public sealed record DvdProgramVideo(bool Widescreen, bool Pal, int Width, int Height);

/// <summary>Coding: ac3, mpeg1, mpeg2, lpcm, dts. Extension: 1 normal, 2 visually impaired, 3/4 director's comments.</summary>
public sealed record DvdProgramAudio(string? Language, string Coding, int Channels, int Extension);

public sealed record DvdProgramSubpicture(string? Language, int Extension);

public sealed record DiscStateRequest(string State);

/// <summary>What went wrong with a disc's menu (<c>POST /api/discs/{file}/problems</c>): a line for the log.</summary>
public sealed record DiscProblemRequest(string Problem);

/// <summary>Text a client sends for the log, made safe to write there.</summary>
public static class DiscProblems
{
    public const int MaxLength = 500;

    /// <summary>One line (control characters become spaces, runs of space one), at most <paramref name="max"/> long.</summary>
    public static string Clean(string? text, int max)
    {
        var spaced = new string((text ?? "").Select(c => char.IsControl(c) ? ' ' : c).ToArray());
        var line = string.Join(' ', spaced.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        return line.Length <= max ? line : line[..(max - 1)] + "…";
    }
}

/// <summary>
/// A disc's video besides the film: <c>Title</c> to play it with (a DVD's PGC, "1:3"; a Blu-ray's playlist, "0:121"),
/// <c>Number</c> to show, <c>Picture</c> the path of a picture from it (404 when it gives none).
/// </summary>
public sealed record DiscExtraResponse(string Title, int Number, double Duration, int Chapters, string Picture);
