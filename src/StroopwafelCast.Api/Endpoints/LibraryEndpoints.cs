using System.Text.Json;
using StroopwafelCast.Api.Auth;
using StroopwafelCast.Core.Configuration;
using StroopwafelCast.Core.Data;
using StroopwafelCast.Core.Recordings;
using StroopwafelCast.Core.Entities;
using StroopwafelCast.Core.LiveTv;
using StroopwafelCast.Core.Metadata;
using StroopwafelCast.Core.Libraries;
using StroopwafelCast.Core.Scanning;
using StroopwafelCast.Core.Music;
using StroopwafelCast.Core.Segments;
using StroopwafelCast.Core.Trickplay;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace StroopwafelCast.Api.Endpoints;

public static class LibraryEndpoints
{
    public static void MapLibraryEndpoints(this IEndpointRouteBuilder api)
    {
        var group = api.MapGroup("/libraries").WithTags("Libraries").RequireAuthorization();

        group.MapGet("/", async (StroopwafelCastDbContext db, LibraryWatcher watcher, CancellationToken ct) =>
        {
            // The Recordings library is the recorder's own: never listed, edited, scanned or deleted.
            var libraries = await db.Libraries.AsNoTracking().Include(l => l.Folders).Where(l => l.Type != LibraryType.Recordings)
                .OrderBy(l => l.SortOrder).ThenBy(l => l.Name).ToListAsync(ct);
            var counts = await CountsAsync(db, null, ct);
            return libraries.Select(l => ToResponse(l, counts, watcher)).ToList();
        });

        group.MapGet("/{id:guid}", async Task<Results<Ok<LibraryResponse>, NotFound>> (Guid id, StroopwafelCastDbContext db, LibraryWatcher watcher, CancellationToken ct) =>
        {
            var library = await db.Libraries.AsNoTracking().Include(l => l.Folders).FirstOrDefaultAsync(l => l.Id == id && l.Type != LibraryType.Recordings, ct);
            return library is null ? TypedResults.NotFound() : TypedResults.Ok(ToResponse(library, await CountsAsync(db, id, ct), watcher));
        });

        group.MapPost("/", Create).RequireAuthorization(Policies.Admin);
        group.MapPut("/{id:guid}", Update).RequireAuthorization(Policies.Admin);

        group.MapDelete("/{id:guid}", async Task<Results<NoContent, NotFound>> (Guid id, StroopwafelCastDbContext db, ScanQueue queue, MetadataService metadata,
            LibraryWatcher watcher, CancellationToken ct) =>
        {
            // Stop a running scan first, so it can't write rows for a library that's gone.
            await queue.CancelAsync(id);
            // Folders, items, files, art and credits go with it through database cascades. Media files on disk are never touched.
            var deleted = await db.Libraries.Where(l => l.Id == id && l.Type != LibraryType.Recordings).ExecuteDeleteAsync(ct);
            if (deleted == 0) return TypedResults.NotFound();
            watcher.RequestSync();
            await metadata.RemoveOrphanPeopleAsync(ct); // people and collections aren't per library
            await metadata.RemoveOrphanCollectionsAsync(ct);
            return TypedResults.NoContent();
        }).RequireAuthorization(Policies.Admin);

        // Everything is fetched from TMDB again by the scan this queues (identified items keep their TMDB id).
        group.MapPost("/{id:guid}/refresh-metadata", async Task<Results<Accepted, NotFound, ProblemHttpResult>> (Guid id, StroopwafelCastDbContext db, ScanQueue queue,
            CancellationToken ct) =>
        {
            var library = await db.Libraries.AsNoTracking().FirstOrDefaultAsync(l => l.Id == id && l.Type != LibraryType.Recordings, ct);
            if (library is null) return TypedResults.NotFound();
            if (!library.FetchFromInternet)
                return TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: "This library doesn't fetch info from the internet.");
            await db.Items.Where(i => i.LibraryId == id).ExecuteUpdateAsync(s => s.SetProperty(i => i.MatchAttemptedAt, (DateTime?)null), ct);
            queue.Enqueue(id);
            return TypedResults.Accepted((string?)null);
        }).RequireAuthorization(Policies.Admin);

        group.MapPost("/{id:guid}/scan", async Task<Results<Accepted, NotFound>> (Guid id, StroopwafelCastDbContext db, ScanQueue queue, CancellationToken ct) =>
        {
            if (!await db.Libraries.AnyAsync(l => l.Id == id && l.Type != LibraryType.Recordings, ct)) return TypedResults.NotFound();
            queue.Enqueue(id);
            return TypedResults.Accepted((string?)null);
        }).RequireAuthorization(Policies.Admin);

        // The order the sidebar, Home and search list libraries in: this one right after another (or first).
        group.MapPost("/{id:guid}/move", async Task<Results<NoContent, NotFound, ValidationProblem>> (Guid id, MoveRequest request, StroopwafelCastDbContext db,
            CancellationToken ct) =>
        {
            var libraries = await db.Libraries.Where(l => l.Type != LibraryType.Recordings).OrderBy(l => l.SortOrder).ThenBy(l => l.Name).ToListAsync(ct);
            if (libraries.All(l => l.Id != id)) return TypedResults.NotFound();
            if (DisplayOrder.Move(libraries.Select(l => l.Id).ToList(), id, request.After) is not { } order)
                return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["after"] = ["That library doesn't exist."] });
            var byId = libraries.ToDictionary(l => l.Id);
            for (var i = 0; i < order.Count; i++) byId[order[i]].SortOrder = i;
            await db.SaveChangesAsync(ct);
            return TypedResults.NoContent();
        }).RequireAuthorization(Policies.Admin);

        group.MapPost("/validate-path", (ValidatePathRequest request) =>
        {
            var result = PathValidator.Validate(request.Path);
            return new ValidatePathResponse(result.IsValid, result.Error, result.EntryCount,
                result.IsValid ? LibraryWatcher.NetworkShareOf(request.Path) : null);
        }).RequireAuthorization(Policies.Admin);
    }

    private static async Task<Results<Created<LibraryResponse>, ValidationProblem>> Create(
        CreateLibraryRequest request, StroopwafelCastDbContext db, ScanQueue queue, LibraryWatcher watcher, RecorderSettingsStore recorder, IOptions<StroopwafelCastOptions> options,
        MetadataSettingsStore metadataSettings, CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        var name = ValidateName(request.Name, errors);
        if (request.Type is not (LibraryType.Movies or LibraryType.Shows or LibraryType.Music))
            errors["type"] = ["A library holds movies, shows or music."];
        var paths = (request.Paths ?? []).Select(LibraryPaths.Normalize).Where(p => p.Length > 0).Distinct(LibraryPaths.Comparer).ToList();
        if (paths.Count == 0)
            errors["paths"] = ["Add at least one folder."];
        await ValidateFoldersAsync(db, recorder, paths, null, "paths", errors, ct);
        if (errors.Count > 0)
            return TypedResults.ValidationProblem(errors);

        var library = new Library
        {
            Name = name,
            Type = request.Type,
            MetadataLanguage = Language(request.MetadataLanguage, metadataSettings.Current.DefaultLanguage),
            PreferLocalArt = request.PreferLocalArt,
            WatchFolders = request.WatchFolders,
            AutoCollections = request.AutoCollections,
            FetchFromInternet = request.FetchFromInternet,
            FetchLyrics = request.FetchLyrics,
            SeekPreviews = request.SeekPreviews,
            FindIntros = request.FindIntros,
            MeasureLoudness = request.MeasureLoudness,
            SortOrder = (await db.Libraries.MaxAsync(l => (int?)l.SortOrder, ct) ?? -1) + 1,
            Folders = paths.Select(p => new LibraryFolder { Path = p }).ToList(),
        };
        db.Libraries.Add(library);
        await db.SaveChangesAsync(ct);
        watcher.RequestSync();

        if (options.Value.Scan.AutoScan)
            queue.Enqueue(library.Id);
        return TypedResults.Created($"/api/libraries/{library.Id}", ToResponse(library, [], watcher));
    }

    private static async Task<Results<Ok<LibraryResponse>, NotFound, ValidationProblem>> Update(
        Guid id, UpdateLibraryRequest request, StroopwafelCastDbContext db, ScanQueue queue, LibraryScanner scanner, MetadataService metadata,
        LibraryWatcher watcher, RecorderSettingsStore recorder, TrickplayService trickplay, SegmentService segments, LoudnessService loudness,
        IOptions<StroopwafelCastOptions> options, CancellationToken ct)
    {
        var library = await db.Libraries.Include(l => l.Folders).FirstOrDefaultAsync(l => l.Id == id && l.Type != LibraryType.Recordings, ct);
        if (library is null) return TypedResults.NotFound();

        var errors = new Dictionary<string, string[]>();
        var name = ValidateName(request.Name, errors);
        var folders = (request.Folders ?? [])
            .Select(f => f with { Path = LibraryPaths.Normalize(f.Path ?? "") })
            .Where(f => f.Path.Length > 0)
            .DistinctBy(f => f.Path)
            .ToList();
        if (folders.Count == 0)
            errors["folders"] = ["Add at least one folder."];
        for (var i = 0; i < folders.Count; i++)
        {
            if (folders[i].Id is { } folderId && library.Folders.All(f => f.Id != folderId))
                errors[$"folders[{i}]"] = ["This folder doesn't belong to the library."];
        }
        await ValidateFoldersAsync(db, recorder, folders.Select(f => f.Path).ToList(), id, "folders", errors, ct);
        if (errors.Count > 0)
            return TypedResults.ValidationProblem(errors);

        // A running scan would write for folders that are about to change; a rename alone leaves it running.
        var foldersWillChange = library.Folders.Any(f => folders.All(r => r.Id != f.Id))
                                || folders.Any(f => f.Id is null || library.Folders.First(x => x.Id == f.Id).Path != f.Path);
        if (foldersWillChange) await queue.CancelAsync(id);

        var language = Language(request.MetadataLanguage, library.MetadataLanguage);
        var languageChanged = library.MetadataLanguage != language;
        var artChanged = library.PreferLocalArt != request.PreferLocalArt;
        library.Name = name;
        library.MetadataLanguage = language;
        library.PreferLocalArt = request.PreferLocalArt;
        var watchChanged = library.WatchFolders != request.WatchFolders;
        library.WatchFolders = request.WatchFolders;
        // Off: no new films go in; what's there stays. On again: the films go in now (each knows its TMDB collection).
        var collectionsOn = !library.AutoCollections && request.AutoCollections;
        library.AutoCollections = request.AutoCollections;
        // Off: nothing new is fetched, what was stays. On again: the next scan fetches what's missing.
        var fetchOn = !library.FetchFromInternet && request.FetchFromInternet;
        library.FetchFromInternet = request.FetchFromInternet;
        library.FetchLyrics = request.FetchLyrics; // looked up when a song plays: nothing to queue
        // Off: none are made any more, what's there stays. On again: a pass makes the rest.
        var previewsOn = !library.SeekPreviews && request.SeekPreviews;
        library.SeekPreviews = request.SeekPreviews;
        var introsOn = !library.FindIntros && request.FindIntros;
        library.FindIntros = request.FindIntros;
        var loudnessOn = !library.MeasureLoudness && request.MeasureLoudness;
        library.MeasureLoudness = request.MeasureLoudness;

        var foldersChanged = false;
        foreach (var removed in library.Folders.Where(f => folders.All(r => r.Id != f.Id)).ToList())
        {
            db.LibraryFolders.Remove(removed); // files, art and folder-based items cascade in the database
            foldersChanged = true;
        }
        foreach (var input in folders)
        {
            if (input.Id is { } folderId)
            {
                var folder = library.Folders.First(f => f.Id == folderId);
                if (folder.Path != input.Path)
                {
                    // Repointed (e.g. a gvfs mount becoming /media/...): items keep their ids and state.
                    folder.Path = input.Path;
                    folder.IsOffline = false;
                    foldersChanged = true;
                }
            }
            else
            {
                // Added explicitly: a client-generated key would otherwise make EF treat it as an existing row.
                db.LibraryFolders.Add(new LibraryFolder { Path = input.Path, LibraryId = library.Id });
                foldersChanged = true;
            }
        }
        await db.SaveChangesAsync(ct);

        if (foldersChanged || watchChanged) watcher.RequestSync();
        if (foldersChanged)
        {
            await scanner.RemoveOrphansAsync(id, ct);
            await metadata.RemoveOrphanPeopleAsync(ct);
            await metadata.RemoveOrphanCollectionsAsync(ct);
        }
        if (languageChanged) // everything is fetched again in the new language
            await db.Items.Where(i => i.LibraryId == id).ExecuteUpdateAsync(s => s.SetProperty(i => i.MatchAttemptedAt, (DateTime?)null), ct);
        if (artChanged)
            await metadata.ApplyArtPreferenceAsync(id, request.PreferLocalArt, ct);
        if (collectionsOn)
            await metadata.AddToTmdbCollectionsAsync(id, ct);
        if ((foldersChanged && options.Value.Scan.AutoScan) || languageChanged || fetchOn) queue.Enqueue(id);
        if (previewsOn) trickplay.Request();
        if (introsOn) segments.Request();
        if (loudnessOn) loudness.Request();
        return TypedResults.Ok(ToResponse(library, await CountsAsync(db, id, ct), watcher));
    }

    private static string ValidateName(string? requested, Dictionary<string, string[]> errors)
    {
        var name = requested?.Trim() ?? "";
        if (name.Length is 0 or > 128)
            errors["name"] = ["Name must be 1 to 128 characters."];
        return name;
    }

    /// <summary>A metadata language as asked (at most 16 characters), or <paramref name="fallback"/> when none is.</summary>
    internal static string Language(string? requested, string fallback) =>
        string.IsNullOrWhiteSpace(requested) ? fallback : requested.Trim()[..Math.Min(16, requested.Trim().Length)];

    /// <summary>Each folder must be readable, and may not overlap a folder of another library or another folder in the list.</summary>
    private static async Task ValidateFoldersAsync(StroopwafelCastDbContext db, RecorderSettingsStore recorder, List<string> paths, Guid? libraryId, string key,
        Dictionary<string, string[]> errors, CancellationToken ct)
    {
        var others = await db.LibraryFolders.AsNoTracking()
            .Where(f => libraryId == null || f.LibraryId != libraryId)
            .Select(f => new { f.Path, LibraryName = f.Library.Name, Recordings = f.Library.Type == LibraryType.Recordings }).ToListAsync(ct);
        // The folder recordings go to now, even before the first recording made it a folder of the Recordings library.
        others.Add(new { Path = LibraryPaths.Normalize(Path.GetFullPath(recorder.FolderOf(await recorder.GetAsync(ct)))), LibraryName = "", Recordings = true });
        for (var i = 0; i < paths.Count; i++)
        {
            if (others.FirstOrDefault(o => o.Recordings && LibraryPaths.Overlap(o.Path, paths[i])) is { } recordings)
            {
                errors[$"{key}[{i}]"] = [$"Overlaps with the recordings folder {recordings.Path}."];
                continue;
            }
            if (others.FirstOrDefault(o => LibraryPaths.Overlap(o.Path, paths[i])) is { } clash)
            {
                errors[$"{key}[{i}]"] = [LibraryPaths.Same(clash.Path, paths[i])
                    ? $"Already used by the library \"{clash.LibraryName}\"."
                    : $"Overlaps with {clash.Path} in the library \"{clash.LibraryName}\"."];
                continue;
            }
            var inner = paths.Where((p, j) => j != i && LibraryPaths.Overlap(p, paths[i])).FirstOrDefault();
            if (inner is not null)
            {
                errors[$"{key}[{i}]"] = [$"Overlaps with {inner}."];
                continue;
            }
            var result = PathValidator.Validate(paths[i]);
            if (!result.IsValid)
                errors[$"{key}[{i}]"] = [result.Error!];
        }
    }

    private sealed record KindCount(Guid LibraryId, ItemKind Kind, int Count);

    private static async Task<List<KindCount>> CountsAsync(StroopwafelCastDbContext db, Guid? libraryId, CancellationToken ct) =>
        await db.Items.AsNoTracking()
            .Where(i => (libraryId == null || i.LibraryId == libraryId) &&
                        (i.Kind == ItemKind.Movie || i.Kind == ItemKind.Series || i.Kind == ItemKind.Episode
                         || i.Kind == ItemKind.Artist || i.Kind == ItemKind.Album || i.Kind == ItemKind.Track))
            .GroupBy(i => new { i.LibraryId, i.Kind })
            .Select(g => new KindCount(g.Key.LibraryId, g.Key.Kind, g.Count()))
            .ToListAsync(ct);

    private static LibraryResponse ToResponse(Library l, List<KindCount> counts, LibraryWatcher watcher)
    {
        int Count(ItemKind kind) => counts.FirstOrDefault(c => c.LibraryId == l.Id && c.Kind == kind)?.Count ?? 0;
        ScanSummary? summary = null;
        if (l.LastScanSummary is { } json)
        {
            try { summary = JsonSerializer.Deserialize<ScanSummary>(json); }
            catch (JsonException) { summary = null; }
        }
        return new LibraryResponse(
            l.Id, l.Name, l.Type, l.MetadataLanguage, l.PreferLocalArt, l.WatchFolders, l.AutoCollections, l.FetchFromInternet, l.FetchLyrics, l.SeekPreviews, l.FindIntros,
            l.MeasureLoudness, l.Folders.Select(f => f.Path).ToList(),
            l.Folders.Select(f => new LibraryFolderResponse(f.Id, f.Path, f.IsOffline, watcher.Status(f.Id))).ToList(),
            new LibraryCounts(Count(ItemKind.Movie), Count(ItemKind.Series), Count(ItemKind.Episode),
                Count(ItemKind.Artist), Count(ItemKind.Album), Count(ItemKind.Track)),
            l.LastScanAt, l.LastScanStatus, summary);
    }
}
