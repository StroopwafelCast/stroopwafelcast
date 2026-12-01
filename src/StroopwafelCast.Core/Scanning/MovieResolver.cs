using StroopwafelCast.Core.Entities;
using StroopwafelCast.Core.Naming;
using StroopwafelCast.Core.Nfo;

namespace StroopwafelCast.Core.Scanning;

/// <summary>
/// Turns the entries of a Movies library folder into movies. Identity fallbacks, highest first: NFO, id hint tags,
/// the folder name, the file name. The folder usually wins over the file because files are often named badly
/// ("Skyfal 2012.mp4", "B1_t00.mkv") while the folder was named by a person.
/// </summary>
public static class MovieResolver
{
    public static List<TopLevelResult> ResolveRoot(FsDir root, NfoSource readNfo)
    {
        var results = new List<TopLevelResult>();
        foreach (var file in root.Files.Where(f => f.IsVideo))
            results.Add(ResolveLooseFile(root, file, readNfo));
        foreach (var dir in root.Dirs.Where(d => !NamingRules.SidecarFolders.Contains(d.Name)))
            results.Add(ResolveEntry(dir, readNfo));
        return results;
    }

    public static TopLevelResult ResolveEntry(FsDir dir, NfoSource readNfo)
    {
        var result = new TopLevelResult(dir.RelativePath);
        ResolveFolder(dir, readNfo, result);
        return result;
    }

    public static TopLevelResult ResolveLooseFile(FsDir root, FsFile file, NfoSource readNfo)
    {
        var result = new TopLevelResult(file.RelativePath);
        if (NamingRules.ExtraSuffixType(file.BaseName) is not null)
        {
            result.Issues.Add(new(ScanIssueKind.OnlyExtras, file.RelativePath, "Extra without a movie next to it."));
            return result;
        }
        var nfo = Nfo(root, file.BaseName + ".nfo", readNfo);
        var parsed = NameParser.Parse(file.BaseName);
        result.Movies.Add(new ResolvedMovie
        {
            FolderPath = null,
            Title = nfo?.Title ?? parsed.Title,
            Year = nfo?.Year ?? parsed.Year,
            Ids = (nfo?.Ids ?? ProviderIds.None).Or(parsed.Ids),
            Nfo = nfo,
            ResolvedBy = nfo?.Title is not null ? "nfo" : "file",
            Files = [file],
            Art = ArtFinder.ForItemFolder(root, file.BaseName)
                .Where(a => a.File.BaseName.StartsWith(file.BaseName + "-", StringComparison.OrdinalIgnoreCase)).ToList(),
        });
        return result;
    }

    private static void ResolveFolder(FsDir dir, NfoSource readNfo, TopLevelResult result)
    {
        var mains = new List<(FsFile File, FsDir Dir, string Child)>();
        var extras = new List<ResolvedExtra>();
        Collect(dir, dir, null, null, mains, extras);

        if (mains.Count == 0)
        {
            result.Issues.Add(extras.Count > 0
                ? new(ScanIssueKind.OnlyExtras, dir.RelativePath, $"Only extras ({extras.Count}), no movie file.")
                : new(ScanIssueKind.EmptyFolder, dir.RelativePath, "No video files."));
            return;
        }

        // Several movies in their own subfolders and nothing directly in this folder: a collection folder.
        var children = mains.Select(m => m.Child).Distinct().ToList();
        if (mains.Count > 1 && children.Count > 1 && !children.Contains(""))
        {
            foreach (var child in dir.Dirs.Where(d => children.Contains(d.Name)))
                ResolveFolder(child, readNfo, result);
            return;
        }

        var ordered = mains.OrderByDescending(m => m.File.Size).ThenBy(m => m.File.Name, StringComparer.OrdinalIgnoreCase).ToList();
        var (mainFile, mainDir, _) = ordered[0];
        if (mains.Count > 1)
            result.Issues.Add(new(ScanIssueKind.MultipleVideos, dir.RelativePath,
                $"{mains.Count} movie files in one folder; shown as one movie with {mains.Count} files."));

        var nfo = Nfo(mainDir, mainFile.BaseName + ".nfo", readNfo)
                  ?? Nfo(mainDir, "movie.nfo", readNfo)
                  ?? (mainDir != dir ? Nfo(dir, "movie.nfo", readNfo) ?? Nfo(dir, dir.Name + ".nfo", readNfo) : null);
        var fromFolder = NameParser.Parse(dir.Name);
        var fromFile = NameParser.Parse(mainFile.BaseName);

        string title, resolvedBy;
        if (nfo?.Title is { } nfoTitle) (title, resolvedBy) = (nfoTitle, "nfo");
        else if (fromFolder.Title.Length > 0) (title, resolvedBy) = (fromFolder.Title, "folder");
        else (title, resolvedBy) = (fromFile.Title, "file");

        int? altYear = null;
        if (nfo?.Year is null && fromFolder.Year is { } fy && fromFile.Year is { } fileYear && fy != fileYear)
        {
            altYear = fileYear;
            result.Issues.Add(new(ScanIssueKind.YearMismatch, mainFile.RelativePath,
                $"Folder says {fy}, file says {fileYear}. Using {fy}."));
        }

        var art = ArtFinder.ForItemFolder(dir, mainFile.BaseName);
        if (mainDir != dir)
            art.AddRange(ArtFinder.ForItemFolder(mainDir, mainFile.BaseName));

        var movie = new ResolvedMovie
        {
            FolderPath = dir.RelativePath,
            Title = title,
            Year = nfo?.Year ?? fromFolder.Year ?? fromFile.Year,
            AltYear = altYear,
            Ids = (nfo?.Ids ?? ProviderIds.None).Or(fromFolder.Ids).Or(fromFile.Ids),
            Nfo = nfo,
            ResolvedBy = resolvedBy,
            Files = ordered.Select(m => m.File).ToList(),
            Art = art,
        };
        movie.Extras.AddRange(extras);
        result.Movies.Add(movie);
    }

    /// <summary>Collects main videos and extras below a movie folder. Extras folders are recognised below it, not at it.</summary>
    private static void Collect(FsDir top, FsDir dir, ExtraType? extraType, string? child,
        List<(FsFile, FsDir, string)> mains, List<ResolvedExtra> extras)
    {
        foreach (var file in dir.Files.Where(f => f.IsVideo))
        {
            var type = extraType ?? NamingRules.ExtraSuffixType(file.BaseName);
            if (type is { } t)
                extras.Add(new ResolvedExtra(file, t, ExtraTitle(file), null));
            else
                mains.Add((file, dir, child ?? ""));
        }
        foreach (var sub in dir.Dirs)
        {
            if (NamingRules.SidecarFolders.Contains(sub.Name)) continue;
            var type = NamingRules.ExtrasFolderType(sub.Name) ?? extraType;
            Collect(top, sub, type, child ?? sub.Name, mains, extras);
        }
    }

    public static string ExtraTitle(FsFile file)
    {
        var title = file.BaseName.Trim();
        return title.Length > 0 ? title : file.Name;
    }

    private static NfoData? Nfo(FsDir dir, string name, NfoSource readNfo) =>
        dir.FindFile(name) is { } file ? readNfo(file) : null;
}
