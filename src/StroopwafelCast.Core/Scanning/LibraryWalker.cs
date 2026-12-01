using StroopwafelCast.Core.Naming;

namespace StroopwafelCast.Core.Scanning;

/// <summary>
/// Lists a library folder into an <see cref="FsDir"/> tree. Read-only: only enumerates and stats. Each folder is
/// listed on its own, so a failing folder (SMB hiccup, permissions) is marked unreadable instead of silently vanishing.
/// </summary>
public static class LibraryWalker
{
    private static readonly EnumerationOptions Options = new()
    {
        RecurseSubdirectories = false,
        IgnoreInaccessible = false,
        ReturnSpecialDirectories = false,
        AttributesToSkip = 0,
        MatchType = MatchType.Simple,
    };

    public static FsDir Walk(string rootPath, CancellationToken ct = default, Action<string>? onFolder = null)
    {
        var root = new FsDir("", "");
        WalkInto(new DirectoryInfo(rootPath), root, ct, onFolder);
        return root;
    }

    private static void WalkInto(DirectoryInfo dir, FsDir node, CancellationToken ct, Action<string>? onFolder)
    {
        ct.ThrowIfCancellationRequested();
        onFolder?.Invoke(node.RelativePath);
        List<FileSystemInfo> entries;
        try
        {
            entries = dir.EnumerateFileSystemInfos("*", Options).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            node.Unreadable = true;
            return;
        }

        if (entries.Any(e => e is FileInfo && NamingRules.IgnoreMarkers.Contains(e.Name)))
            return;

        foreach (var entry in entries.OrderBy(e => e.Name, StringComparer.Ordinal))
        {
            if (NamingRules.IsHidden(entry.Name)) continue;
            try
            {
                switch (entry)
                {
                    case DirectoryInfo sub:
                        if (NamingRules.SkippedFolders.Contains(sub.Name) || sub.Name.EndsWith(".trickplay", StringComparison.OrdinalIgnoreCase))
                            continue;
                        if (sub.LinkTarget is not null) continue; // symlinked folders can loop
                        var child = new FsDir(sub.Name, FsDir.Combine(node.RelativePath, sub.Name));
                        node.Dirs.Add(child);
                        WalkInto(sub, child, ct, onFolder);
                        break;
                    case FileInfo file:
                        // A symlinked file counts as what it points at (a disc image linked in from elsewhere).
                        var target = file.LinkTarget is null ? file : file.ResolveLinkTarget(returnFinalTarget: true) as FileInfo ?? file;
                        node.Files.Add(new FsFile(file.Name, FsDir.Combine(node.RelativePath, file.Name), target.Length,
                            DateTime.SpecifyKind(target.LastWriteTimeUtc, DateTimeKind.Utc)));
                        break;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // A single entry that can't be stat'ed: mark the folder so nothing in it is treated as missing.
                node.Unreadable = true;
            }
        }

        // A DVD's VIDEO_TS.IFO stands for its folder: the folder's size (versions are sorted largest first) and its newest
        // time (a disc copied in again is read again).
        var ifo = node.Files.FindIndex(f => f.Name.Equals("VIDEO_TS.IFO", StringComparison.OrdinalIgnoreCase));
        if (ifo >= 0)
            node.Files[ifo] = node.Files[ifo] with
            {
                Size = node.Files.Sum(f => f.Size),
                ModifiedUtc = node.Files.Max(f => f.ModifiedUtc),
            };
    }
}
