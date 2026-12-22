using StroopwafelCast.Api.Auth;
using StroopwafelCast.Core.Data;
using StroopwafelCast.Core.Entities;
using StroopwafelCast.Core.Metadata;
using StroopwafelCast.Core.Playback;
using StroopwafelCast.Core.Probing;
using StroopwafelCast.Core.Scanning;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;

namespace StroopwafelCast.Api.Endpoints;

public static class ScanEndpoints
{
    /// <summary>"E17–E20, E23".</summary>
    private static string EpisodeRanges(IEnumerable<int> episodes)
    {
        var sorted = episodes.Distinct().Order().ToList();
        var parts = new List<string>();
        for (var i = 0; i < sorted.Count; i++)
        {
            var start = sorted[i];
            while (i + 1 < sorted.Count && sorted[i + 1] == sorted[i] + 1) i++;
            parts.Add(start == sorted[i] ? $"E{start:00}" : $"E{start:00}–E{sorted[i]:00}");
        }
        return string.Join(", ", parts);
    }

    internal static TmdbStatusResponse TmdbOf(MetadataService metadata, TmdbStatus tmdb) =>
        new(metadata.IsConfigured, tmdb.LastError, tmdb.LastErrorAt, tmdb.KeyRejected);

    internal static TranscodingStatus TranscodingOf(FfmpegLocator ffmpeg, TranscodeHardware hardware, Remuxer remuxer) =>
        new(ffmpeg.FfmpegPath is not null, hardware.Known?.Encoder, hardware.Known?.Device, remuxer.Transcoding, hardware.Known?.MaxTranscodes ?? 0);

    public static void MapScanEndpoints(this IEndpointRouteBuilder api)
    {
        var scans = api.MapGroup("/scans").WithTags("Scans").RequireAuthorization();

        // Everyone may see progress (the library page shows "Scanning…"); starting and stopping is for admins.
        // Of their own libraries: a scan's current path names what's in it.
        scans.MapGet("/", async (StroopwafelCastDbContext db, ScanProgress progress, LibraryWatcher watcher, FfmpegLocator ffmpeg, MetadataService metadata, TmdbStatus tmdb, TranscodeHardware hardware,
            Remuxer remuxer, CancellationToken ct) =>
        {
            var own = db.Access.Libraries is null ? null : await db.Libraries.Select(l => l.Id).ToListAsync(ct);
            return new ScansResponse(progress.Generation, new FfprobeStatus(ffmpeg.FfprobePath is not null, ffmpeg.Version),
                TmdbOf(metadata, tmdb), TranscodingOf(ffmpeg, hardware, remuxer), 
                progress.Snapshot().Where(s => own?.Contains(s.LibraryId) ?? true).ToList(), watcher.Waiting().Where(w => own?.Contains(w.LibraryId) ?? true).ToList());
        });

        scans.MapPost("/", async (StroopwafelCastDbContext db, ScanQueue queue, CancellationToken ct) =>
        {
            foreach (var id in await db.Libraries.Where(l => l.Type != LibraryType.Recordings).OrderBy(l => l.SortOrder).Select(l => l.Id).ToListAsync(ct))
                queue.Enqueue(id);
            return TypedResults.Accepted((string?)null);
        }).RequireAuthorization(Policies.Admin);

        scans.MapDelete("/{libraryId:guid}", async (Guid libraryId, ScanQueue queue) =>
        {
            await queue.CancelAsync(libraryId);
            return TypedResults.NoContent();
        }).RequireAuthorization(Policies.Admin);

        var admin = api.MapGroup("").WithTags("Administration").RequireAuthorization(Policies.Admin);

        admin.MapGet("/issues", async (Guid? libraryId, StroopwafelCastDbContext db, CancellationToken ct) =>
        {
            var stored = await db.ScanIssues.AsNoTracking()
                .Where(i => libraryId == null || i.LibraryId == libraryId)
                .Join(db.Libraries, i => i.LibraryId, l => l.Id, (i, l) => new { Issue = i, LibraryName = l.Name, Folder = db.LibraryFolders.Where(f => f.Id == i.LibraryFolderId).Select(f => f.Path).FirstOrDefault() })
                .ToListAsync(ct);
            var probeFailures = await db.MediaFiles.AsNoTracking()
                .Where(f => f.ProbeError != null && f.MissingSince == null && f.Item.Kind != ItemKind.Recording
                            && (libraryId == null || f.Item.LibraryId == libraryId))
                .Select(f => new { f.Id, f.Item.LibraryId, LibraryName = db.Libraries.Where(l => l.Id == f.Item.LibraryId).Select(l => l.Name).First(),
                    Folder = db.LibraryFolders.Where(lf => lf.Id == f.LibraryFolderId).Select(lf => lf.Path).First(), f.RelativePath, f.ProbeError, f.ItemId })
                .ToListAsync(ct);

            // Derived from the items (never stored, so scans and metadata don't rewrite each other's issues).
            var unmatched = await db.Items.AsNoTracking()
                .Where(i => (i.Kind == ItemKind.Movie || i.Kind == ItemKind.Series) && i.MatchAttemptedAt != null && i.MetadataRefreshedAt == null
                            && (libraryId == null || i.LibraryId == libraryId))
                .Select(i => new { i.Id, i.LibraryId, i.Title, i.Year, i.RelativePath,
                    LibraryName = db.Libraries.Where(l => l.Id == i.LibraryId).Select(l => l.Name).First(),
                    Folder = db.LibraryFolders.Where(f => f.Id == i.LibraryFolderId).Select(f => f.Path).FirstOrDefault() })
                .ToListAsync(ct);
            var notOnTmdb = await db.Items.AsNoTracking()
                .Where(e => e.Kind == ItemKind.Episode && e.EpisodeNumber != null && e.MatchAttemptedAt != null && e.MetadataSource != MetadataSource.Tmdb
                            && (libraryId == null || e.LibraryId == libraryId)
                            && db.Items.Any(s => s.Id == e.SeriesId && s.MetadataRefreshedAt != null))
                .Select(e => new { e.SeriesId, e.ParentId, e.SeasonNumber, Episode = e.EpisodeNumber!.Value, e.LibraryId })
                .ToListAsync(ct);
            var seriesIds = notOnTmdb.Select(e => e.SeriesId).Distinct().ToList();
            var series = await db.Items.AsNoTracking().Where(s => seriesIds.Contains(s.Id))
                .Select(s => new { s.Id, s.Title, s.RelativePath, LibraryName = db.Libraries.Where(l => l.Id == s.LibraryId).Select(l => l.Name).First(),
                    Folder = db.LibraryFolders.Where(f => f.Id == s.LibraryFolderId).Select(f => f.Path).FirstOrDefault() })
                .ToDictionaryAsync(s => s.Id, ct);

            return stored
                .Select(s => new IssueResponse(s.Issue.Id, s.Issue.LibraryId, s.LibraryName, s.Issue.Kind, s.Issue.RelativePath, s.Folder ?? "", s.Issue.Message, s.Issue.ItemId))
                .Concat(probeFailures.Select(p => new IssueResponse(p.Id, p.LibraryId, p.LibraryName, ScanIssueKind.ProbeFailed, p.RelativePath, p.Folder, $"ffprobe: {p.ProbeError}", p.ItemId)))
                .Concat(unmatched.Select(u => new IssueResponse(u.Id, u.LibraryId, u.LibraryName, ScanIssueKind.NoMatch, u.RelativePath ?? "", u.Folder ?? "",
                    $"TMDB found no match for \"{u.Title}\"{(u.Year is { } y ? $" ({y})" : "")}. Identify it to pick the right one.", u.Id)))
                .Concat(notOnTmdb.GroupBy(e => (e.SeriesId, e.ParentId, e.SeasonNumber)).Where(g => g.Key.SeriesId is { } sid && series.ContainsKey(sid)).Select(g =>
                {
                    var s = series[g.Key.SeriesId!.Value];
                    return new IssueResponse(g.Key.ParentId ?? s.Id, g.First().LibraryId, s.LibraryName, ScanIssueKind.EpisodesNotOnTmdb, s.RelativePath ?? "", s.Folder ?? "",
                        $"{s.Title} S{g.Key.SeasonNumber:00}: {EpisodeRanges(g.Select(e => e.Episode))} not on TMDB, so they keep the titles from the files. If the files follow another order (DVD, absolute), choose it under Episode order on the show's page.",
                        s.Id);
                }))
                .OrderBy(i => i.LibraryName).ThenBy(i => i.Kind).ThenBy(i => i.Path, StringComparer.OrdinalIgnoreCase)
                .ToList();
        });
    }
}
