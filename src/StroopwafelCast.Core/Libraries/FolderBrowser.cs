using System.Globalization;
using StroopwafelCast.Core.Scanning;

namespace StroopwafelCast.Core.Libraries;

/// <summary>Which files a listing shows besides folders.</summary>
public enum BrowseFiles
{
    None,

    /// <summary>M3U and PLS playlists.</summary>
    Playlist,

    /// <summary>XMLTV guides, plain or gzipped.</summary>
    Guide,
}

public sealed record BrowseEntry(string Name, string Path, bool IsFolder, long? Size);

/// <summary>
/// A folder's contents. <see cref="Selected"/>: the file asked for, when the path given was a file (its folder is
/// listed). <see cref="Error"/>: why the folder couldn't be listed (it's still the folder shown, so Up works).
/// </summary>
public sealed record BrowseListing(string Path, string? Parent, IReadOnlyList<BrowseEntry> Entries, bool Truncated, string? Selected, string? Error);

/// <summary>A place to start browsing from. <see cref="Group"/>: places, libraries or disks.</summary>
public sealed record BrowsePlace(string Label, string Path, string Group, bool Network);

/// <summary>
/// The admin's folder picker: lists folders (and playlist or guide files) on the server. It only enumerates: no file is
/// opened, nothing is written (except <see cref="CreateFolder"/>, for the recordings folder).
/// </summary>
public static class FolderBrowser
{
    public const int MaxEntries = 5000;

    /// <summary>A listing that takes longer (a network share that hangs) gives up.</summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    private static readonly StringComparer Order =
        CultureInfo.InvariantCulture.CompareInfo.GetStringComparer(CompareOptions.IgnoreCase | CompareOptions.NumericOrdering);

    // Not IgnoreInaccessible: that also hides a folder that can't be read at all (the listing doesn't recurse).
    private static readonly EnumerationOptions Enumeration = new()
    {
        IgnoreInaccessible = false,
        AttributesToSkip = 0,
        RecurseSubdirectories = false,
        ReturnSpecialDirectories = false,
    };

    /// <summary>
    /// Lists <paramref name="path"/> (empty: <c>/</c>). A path that doesn't exist lists its nearest existing parent; a
    /// file lists its folder with the file selected. Throws <see cref="ArgumentException"/> for a relative path.
    /// </summary>
    public static async Task<BrowseListing> BrowseAsync(string? path, BrowseFiles files, CancellationToken ct, TimeSpan? timeout = null)
    {
        var asked = string.IsNullOrWhiteSpace(path) ? "/" : LibraryPaths.Normalize(path);
        if (!Path.IsPathFullyQualified(asked)) throw new ArgumentException("Use an absolute path.", nameof(path));
        asked = Path.GetFullPath(asked); // "/media/films/../series" → "/media/series"
        try
        {
            return await Task.Run(() => List(asked, files), CancellationToken.None).WaitAsync(timeout ?? Timeout, ct);
        }
        catch (TimeoutException)
        {
            return new BrowseListing(asked, ParentOf(asked), [], false, null, "This folder didn't answer in time.");
        }
    }

    private static BrowseListing List(string asked, BrowseFiles files)
    {
        var (folder, selected) = Existing(asked);
        var parent = ParentOf(folder);
        try
        {
            var folders = new List<BrowseEntry>();
            var matches = new List<BrowseEntry>();
            var truncated = false;
            foreach (var info in new DirectoryInfo(folder).EnumerateFileSystemInfos("*", Enumeration))
            {
                if (info.Name.StartsWith('.')) continue;
                if (folders.Count + matches.Count >= MaxEntries)
                {
                    truncated = true;
                    break;
                }
                if (IsFolder(info)) folders.Add(new BrowseEntry(info.Name, info.FullName, true, null));
                else if (files != BrowseFiles.None && Matches(info.Name, files))
                    matches.Add(new BrowseEntry(info.Name, info.FullName, false, SizeOf(info)));
            }
            folders.Sort((a, b) => Order.Compare(a.Name, b.Name));
            matches.Sort((a, b) => Order.Compare(a.Name, b.Name));
            return new BrowseListing(folder, parent, [.. folders, .. matches], truncated,
                selected is not null && matches.Any(m => m.Name == selected) ? selected : null, null);
        }
        catch (UnauthorizedAccessException)
        {
            return new BrowseListing(folder, parent, [], false, null, "No permission to read this folder.");
        }
        catch (IOException ex)
        {
            return new BrowseListing(folder, parent, [], false, null, $"Could not read folder: {ex.Message}");
        }
    }

    /// <summary>The folder to list for a path: itself, a file's folder (with its name), else its nearest existing parent.</summary>
    private static (string Folder, string? Selected) Existing(string path)
    {
        if (Directory.Exists(path)) return (path, null);
        if (File.Exists(path)) return (ParentOf(path) ?? "/", Path.GetFileName(path));
        var at = ParentOf(path);
        while (at is not null && !Directory.Exists(at)) at = ParentOf(at);
        return (at ?? "/", null);
    }

    private static string? ParentOf(string path) => path == "/" ? null : Path.GetDirectoryName(path) ?? "/";

    /// <summary>A folder, or a symlink that leads to one.</summary>
    private static bool IsFolder(FileSystemInfo info)
    {
        if (info is DirectoryInfo) return true;
        if (info.LinkTarget is null) return false;
        try
        {
            return Directory.Exists(info.FullName);
        }
        catch (IOException)
        {
            return false;
        }
    }

    private static long? SizeOf(FileSystemInfo info)
    {
        try
        {
            return info is FileInfo f ? f.Length : null;
        }
        catch (IOException)
        {
            return null;
        }
    }

    public static bool Matches(string name, BrowseFiles files) => files switch
    {
        BrowseFiles.Playlist => HasExtension(name, ".m3u", ".m3u8", ".pls"),
        BrowseFiles.Guide => HasExtension(name, ".xml", ".xmltv", ".gz"),
        _ => false,
    };

    private static bool HasExtension(string name, params string[] extensions) =>
        extensions.Any(e => name.EndsWith(e, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Where to start: <c>/media</c> and its folders (Docker's convention), the recordings and data folders, every
    /// library's folders, mounted disks and shares, the home folder (outside a container) and <c>/</c>. Only folders that
    /// exist, each once.
    /// </summary>
    public static IReadOnlyList<BrowsePlace> Places(
        string dataDir, string recordingsDir, IEnumerable<(string Library, string Path)> libraryFolders, IEnumerable<Mount> mounts, bool inContainer)
    {
        var places = new List<BrowsePlace>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        void Add(string label, string path, string group, bool network = false)
        {
            path = LibraryPaths.Normalize(path);
            if (path.Length == 0 || !seen.Add(path) || !SafeExists(path)) return;
            places.Add(new BrowsePlace(label, path, group, network));
        }

        Add("media", "/media", "places");
        foreach (var folder in SafeFolders("/media")) Add(Path.GetFileName(folder), folder, "places");
        Add("Recordings", recordingsDir, "places");
        Add("Recordings", "/recordings", "places");
        Add("StroopwafelCast data", dataDir, "places");
        if (!inContainer && Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) is { Length: > 0 } home && home != "/")
            Add("Home", home, "places");
        Add("Computer", "/", "places");

        foreach (var (library, path) in libraryFolders.OrderBy(f => f.Library, Order).ThenBy(f => f.Path, Order))
            Add(library, path, "libraries");

        foreach (var mount in mounts)
        {
            if (mount.Type == "fuse.gvfsd-fuse")
            {
                // GNOME's network shares: one mount, a folder per share ("smb-share:server=nas,share=home").
                foreach (var share in SafeFolders(mount.MountPoint)) Add(ShareLabel(Path.GetFileName(share)), share, "disks", true);
                continue;
            }
            Add(mount.MountPoint == "/" ? "/" : Path.GetFileName(mount.MountPoint), mount.MountPoint, "disks", MountTable.IsNetwork(mount.Type));
        }
        return places;
    }

    /// <summary>"smb-share:server=nas,share=home" → "home on nas"; other gvfs names as they are.</summary>
    public static string ShareLabel(string name)
    {
        var colon = name.IndexOf(':');
        if (colon < 0) return name;
        var parts = name[(colon + 1)..].Split(',')
            .Select(p => p.Split('=', 2)).Where(p => p.Length == 2).ToDictionary(p => p[0], p => p[1]);
        return parts.TryGetValue("share", out var share) && parts.TryGetValue("server", out var server) ? $"{share} on {server}"
            : parts.TryGetValue("host", out var host) ? host
            : name;
    }

    private static bool SafeExists(string path)
    {
        try
        {
            return Directory.Exists(path);
        }
        catch (IOException)
        {
            return false;
        }
    }

    private static IEnumerable<string> SafeFolders(string path)
    {
        try
        {
            return Directory.Exists(path)
                ? Directory.EnumerateDirectories(path, "*", Enumeration).Where(f => !Path.GetFileName(f).StartsWith('.')).Order(Order).ToList()
                : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>
    /// Makes folder <paramref name="name"/> in <paramref name="parent"/> (the recordings picker's New folder). Returns its
    /// path, or the problem as (field, message). Never inside a media folder: those are only read.
    /// </summary>
    public static (string? Path, string? Field, string? Error) CreateFolder(string? parent, string? name, IEnumerable<(string Library, string Path)> mediaFolders)
    {
        if (string.IsNullOrWhiteSpace(parent) || !Path.IsPathFullyQualified(parent.Trim())) return (null, "parent", "Use an absolute path.");
        var at = Path.GetFullPath(LibraryPaths.Normalize(parent));
        name = name?.Trim();
        if (string.IsNullOrEmpty(name)) return (null, "name", "Enter a name.");
        if (name is "." or ".." || name.IndexOfAny(['/', '\0']) >= 0 || name.Length > 255) return (null, "name", "Use a plain folder name.");
        if (!Directory.Exists(at)) return (null, "parent", "Folder not found or not reachable.");
        var path = Path.Combine(at, name);
        foreach (var (library, folder) in mediaFolders)
        {
            var media = LibraryPaths.Normalize(folder);
            if (path.StartsWith(media.EndsWith('/') ? media : media + "/", StringComparison.Ordinal))
                return (null, "name", $"Inside {media} of the library \"{library}\": media folders are only read.");
        }
        if (Directory.Exists(path) || File.Exists(path)) return (null, "name", $"There's already something called {name} here.");
        try
        {
            Directory.CreateDirectory(path);
            return (path, null, null);
        }
        catch (UnauthorizedAccessException)
        {
            return (null, "name", "No permission to make a folder here.");
        }
        catch (IOException ex)
        {
            return (null, "name", $"Could not make the folder: {ex.Message}");
        }
    }
}
