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

/// <summary>
/// A place to start browsing from. <see cref="Group"/>: places, libraries or disks. <see cref="ServerData"/>: the
/// server's own data folder, which isn't offered for a library (no media in it).
/// </summary>
public sealed record BrowsePlace(string Label, string Path, string Group, bool Network, bool ServerData = false);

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
    /// The top: <c>/</c>, or on Windows "Computer", the empty path, whose folders are the drives (Windows has no one root).
    /// </summary>
    public static string Top { get; } = OperatingSystem.IsWindows() ? "" : "/";

    /// <summary>
    /// Lists <paramref name="path"/> (empty: the <see cref="Top"/>). A path that doesn't exist lists its nearest existing
    /// parent; a file lists its folder with the file selected. Throws <see cref="ArgumentException"/> for a relative path.
    /// </summary>
    public static async Task<BrowseListing> BrowseAsync(string? path, BrowseFiles files, CancellationToken ct, TimeSpan? timeout = null)
    {
        var asked = string.IsNullOrWhiteSpace(path) ? Top : LibraryPaths.Normalize(path);
        if (asked != Top)
        {
            if (!Path.IsPathFullyQualified(asked)) throw new ArgumentException("Use an absolute path.", nameof(path));
            asked = Path.GetFullPath(asked); // "/media/films/../series" → "/media/series"
        }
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
        if (folder.Length == 0) return Drives();
        var parent = ParentOf(folder);
        try
        {
            var folders = new List<BrowseEntry>();
            var matches = new List<BrowseEntry>();
            var truncated = false;
            foreach (var info in new DirectoryInfo(folder).EnumerateFileSystemInfos("*", Enumeration))
            {
                if (IsHidden(info)) continue;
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

    /// <summary>Windows' Computer: the drives, each a folder named like Explorer does ("Films (D:)").</summary>
    private static BrowseListing Drives() => new(Top, null,
        MountTable.All().Select(d => new BrowseEntry(DriveLabel(d), d.MountPoint, true, null)).ToList(), false, null, null);

    /// <summary>"Films (D:)", or "D:" for a drive without a label.</summary>
    private static string DriveLabel(Mount drive)
    {
        var letter = Path.TrimEndingDirectorySeparator(drive.MountPoint);
        return drive.Source.Length > 0 && drive.Source != drive.MountPoint ? $"{drive.Source} ({letter})" : letter;
    }

    /// <summary>The folder to list for a path: itself, a file's folder (with its name), else its nearest existing parent.</summary>
    private static (string Folder, string? Selected) Existing(string path)
    {
        if (path == Top || Directory.Exists(path)) return (path, null);
        if (File.Exists(path)) return (ParentOf(path) ?? Top, Path.GetFileName(path));
        var at = ParentOf(path);
        while (at is not null && at != Top && !Directory.Exists(at)) at = ParentOf(at);
        return (at ?? Top, null);
    }

    /// <summary>The folder above; above a drive (<c>C:\</c>, <c>\\nas\films</c>) Windows' Computer; nothing above the top.</summary>
    private static string? ParentOf(string path) => path == Top ? null : Path.GetDirectoryName(path) ?? Top;

    /// <summary>A dot name, and on Windows also what Explorer hides (the Hidden or System attribute: $RECYCLE.BIN, …).</summary>
    private static bool IsHidden(FileSystemInfo info) =>
        info.Name.StartsWith('.') || info.Name is "@eaDir" or "#recycle" // DSM's own, in each shared folder
        || (OperatingSystem.IsWindows() && (info.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0);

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
    /// Where to start: <c>/media</c> and its folders (in a container: Docker's convention) or the home folder (outside
    /// one), the recordings and data folders, the <see cref="Top"/>, every library's folders, and mounted disks and
    /// shares. Only folders that exist, each once. On Windows the drives are the disks.
    /// </summary>
    public static IReadOnlyList<BrowsePlace> Places(
        string dataDir, string recordingsDir, IEnumerable<(string Library, string Path)> libraryFolders, IEnumerable<Mount> mounts, bool inContainer,
        string? synologyRoot = null)
    {
        var places = new List<BrowsePlace>();
        var seen = new HashSet<string>(LibraryPaths.Comparer);
        void Add(string label, string path, string group, bool network = false, bool serverData = false)
        {
            path = LibraryPaths.Normalize(path);
            if (path.Length == 0 || !seen.Add(path) || !SafeExists(path)) return;
            places.Add(new BrowsePlace(label, path, group, network, serverData));
        }

        var windows = OperatingSystem.IsWindows();
        // The Synology package (docs/synology.md): the shared folders, those it can read first. Its home folder is empty,
        // and the mounts are DSM's own, with each encrypted or Docker folder twice.
        if (synologyRoot is not null)
        {
            foreach (var share in SharedFolders(synologyRoot).OrderByDescending(CanList)) Add(Path.GetFileName(share), share, "places");
            mounts = [];
        }
        if (inContainer && !windows)
        {
            Add("media", "/media", "places");
            foreach (var folder in SafeFolders("/media")) Add(Path.GetFileName(folder), folder, "places");
        }
        // Not a service's own profile (LocalSystem's is in C:\Windows): only a person's.
        if (!inContainer && synologyRoot is null && Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) is { Length: > 0 } home && home != "/"
            && !(windows && LibraryPaths.IsWithin(home, Environment.GetFolderPath(Environment.SpecialFolder.Windows))))
            Add("Home", home, "places");
        Add("Recordings", recordingsDir, "places");
        if (!windows) Add("Recordings", "/recordings", "places");
        Add("StroopwafelCast data", dataDir, "places", serverData: true);
        if (windows) places.Add(new BrowsePlace("Computer", Top, "places", false));
        else Add("Computer", "/", "places");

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
            var label = windows ? DriveLabel(mount) : mount.MountPoint == "/" ? "/" : Path.GetFileName(mount.MountPoint);
            Add(label, mount.MountPoint, "disks", MountTable.IsNetwork(mount.Type));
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

    /// <summary>DSM's shared folders: what is in <c>/volume1</c>, <c>/volumeUSB1</c> and so on, but not its own <c>@</c> and <c>#</c> folders.</summary>
    private static IEnumerable<string> SharedFolders(string root) =>
        SafeFolders(root).Where(f => Path.GetFileName(f).StartsWith("volume", StringComparison.Ordinal))
            .SelectMany(SafeFolders).Where(f => Path.GetFileName(f)[0] is not ('@' or '#'));

    private static bool CanList(string path)
    {
        try
        {
            using var entries = Directory.EnumerateFileSystemEntries(path).GetEnumerator();
            entries.MoveNext();
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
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
    /// Windows refuses a name ending in a dot or space, and the old device names (CON, NUL, COM1…), with any extension.
    /// </summary>
    private static bool WindowsCanName(string name)
    {
        if (name.EndsWith('.') || name.EndsWith(' ')) return false;
        var stem = name.Split('.')[0].TrimEnd().ToUpperInvariant();
        return stem is not ("CON" or "PRN" or "AUX" or "NUL")
            && !(stem.Length == 4 && (stem.StartsWith("COM", StringComparison.Ordinal) || stem.StartsWith("LPT", StringComparison.Ordinal)) && stem[3] is >= '0' and <= '9' or '¹' or '²' or '³');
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
        if (name is "." or ".." || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.Length > 255 || (OperatingSystem.IsWindows() && !WindowsCanName(name)))
            return (null, "name", "Use a plain folder name.");
        if (!Directory.Exists(at)) return (null, "parent", "Folder not found or not reachable.");
        var path = Path.Combine(at, name);
        foreach (var (library, folder) in mediaFolders)
        {
            var media = LibraryPaths.Normalize(folder);
            if (LibraryPaths.IsWithin(path, media))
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
