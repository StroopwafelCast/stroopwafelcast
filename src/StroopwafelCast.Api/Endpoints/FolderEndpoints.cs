using StroopwafelCast.Api.Auth;
using StroopwafelCast.Core.Configuration;
using StroopwafelCast.Core.Data;
using StroopwafelCast.Core.Entities;
using StroopwafelCast.Core.Libraries;
using StroopwafelCast.Core.Recordings;
using StroopwafelCast.Core.Scanning;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;

namespace StroopwafelCast.Api.Endpoints;

/// <summary>
/// The admin's folder picker (library folders, the recordings folder, playlist and guide files): places to start from,
/// a folder's contents, and New folder for recordings. Listing only enumerates; what's picked is validated where it's
/// saved, as when it's typed.
/// </summary>
public static class FolderEndpoints
{
    public static void MapFolderEndpoints(this IEndpointRouteBuilder api)
    {
        var system = api.MapGroup("/system").WithTags("System").RequireAuthorization(Policies.Admin);
        system.MapGet("/places", PlacesAsync);
        system.MapGet("/browse", BrowseAsync);
        system.MapPost("/folders", CreateFolderAsync);
    }

    private static async Task<List<BrowsePlaceResponse>> PlacesAsync(
        StroopwafelCastDbContext db, StroopwafelCastPaths paths, RecorderSettingsStore recorder, CancellationToken ct)
    {
        var folders = await LibraryFoldersAsync(db, ct);
        var recordings = recorder.FolderOf(await recorder.GetAsync(ct));
        var mounts = await Task.Run(MountTable.All, ct);
        var inContainer = Environment.GetEnvironmentVariable("DOTNET_RUNNING_IN_CONTAINER") == "true";
        // Set by the Synology package (synology/scripts/start-stop-status).
        var synologyRoot = Environment.GetEnvironmentVariable("STROOPWAFELCAST_PACKAGE") == "synology" ? "/" : null;
        // Stat calls on a share that hangs mustn't hold the dialog: what's known after a few seconds.
        var places = await Task.Run(() => FolderBrowser.Places(paths.DataDir, recordings, folders, mounts, inContainer, synologyRoot), CancellationToken.None)
            .WaitAsync(FolderBrowser.Timeout, ct);
        return places.Select(p => new BrowsePlaceResponse(p.Label, p.Path, p.Group, p.Network, p.ServerData)).ToList();
    }

    /// <summary>A folder's subfolders, and with <paramref name="files"/> (<c>playlist</c>, <c>guide</c>) the files that fit.</summary>
    private static async Task<Results<Ok<BrowseResponse>, ValidationProblem>> BrowseAsync(string? path, string? files, CancellationToken ct)
    {
        var kind = files switch
        {
            "playlist" => BrowseFiles.Playlist,
            "guide" => BrowseFiles.Guide,
            null or "" => BrowseFiles.None,
            _ => (BrowseFiles?)null,
        };
        if (kind is null) return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["files"] = ["Use playlist or guide."] });
        try
        {
            var listing = await FolderBrowser.BrowseAsync(path, kind.Value, ct);
            return TypedResults.Ok(new BrowseResponse(listing.Path, listing.Parent,
                listing.Entries.Select(e => new BrowseEntryResponse(e.Name, e.Path, e.IsFolder, e.Size)).ToList(),
                listing.Truncated, listing.Selected, listing.Error));
        }
        catch (ArgumentException ex)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["path"] = [ex.Message] });
        }
    }

    private static async Task<Results<Ok<CreatedFolderResponse>, ValidationProblem>> CreateFolderAsync(
        CreateFolderRequest request, StroopwafelCastDbContext db, CancellationToken ct)
    {
        var media = await LibraryFoldersAsync(db, ct);
        var (path, field, error) = FolderBrowser.CreateFolder(request.Parent, request.Name, media);
        return path is not null
            ? TypedResults.Ok(new CreatedFolderResponse(path))
            : TypedResults.ValidationProblem(new Dictionary<string, string[]> { [field!] = [error!] });
    }

    /// <summary>Every media library's folders (not the recordings library's: those are our own).</summary>
    private static async Task<List<(string Library, string Path)>> LibraryFoldersAsync(StroopwafelCastDbContext db, CancellationToken ct)
    {
        var rows = await db.LibraryFolders.AsNoTracking()
            .Where(f => f.Library.Type != LibraryType.Recordings)
            .Select(f => new { f.Path, f.Library.Name }).ToListAsync(ct);
        return rows.Select(r => (r.Name, r.Path)).ToList();
    }
}
