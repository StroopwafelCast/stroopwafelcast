using StroopwafelCast.Core.Naming;

namespace StroopwafelCast.Core.Scanning;

/// <summary>A file found by the walker. Paths are relative to the library folder, with '/' separators.</summary>
public sealed record FsFile(string Name, string RelativePath, long Size, DateTime ModifiedUtc)
{
    public string BaseName => Path.GetFileNameWithoutExtension(Name);
    public string Extension => Path.GetExtension(Name);
    public bool IsVideo => NamingRules.IsVideo(Name);
    public bool IsImage => NamingRules.IsImage(Name);
    public bool IsAudio => NamingRules.IsAudio(Name);
    public bool IsNfo => NamingRules.IsNfo(Name);
}

/// <summary>A folder found by the walker, with everything below it already listed.</summary>
public sealed class FsDir(string name, string relativePath)
{
    public string Name { get; } = name;

    /// <summary>"" for the library folder itself.</summary>
    public string RelativePath { get; } = relativePath;

    public List<FsDir> Dirs { get; } = [];
    public List<FsFile> Files { get; } = [];

    /// <summary>Listing this folder failed: nothing below it may be treated as missing.</summary>
    public bool Unreadable { get; set; }

    public FsFile? FindFile(string name) =>
        Files.FirstOrDefault(f => f.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    public FsDir? FindDir(string name) =>
        Dirs.FirstOrDefault(d => d.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    public IEnumerable<FsFile> AllFiles() => Files.Concat(Dirs.SelectMany(d => d.AllFiles()));

    public IEnumerable<FsDir> AllDirs() => Dirs.Concat(Dirs.SelectMany(d => d.AllDirs()));

    public static string Combine(string parent, string name) => parent.Length == 0 ? name : $"{parent}/{name}";

    /// <summary>Builds a tree from relative paths, e.g. a test corpus ("Films/A (2000)/A.mkv"). Directories end up implied.</summary>
    public static FsDir FromPaths(IEnumerable<string> filePaths, IEnumerable<string>? dirPaths = null, DateTime? modified = null)
    {
        var root = new FsDir("", "");
        var time = modified ?? new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        foreach (var dir in dirPaths ?? [])
            Ensure(root, dir.Split('/'));
        foreach (var path in filePaths)
        {
            var parts = path.Split('/');
            var parent = Ensure(root, parts[..^1]);
            parent.Files.Add(new FsFile(parts[^1], path, 0, time));
        }
        return root;
    }

    private static FsDir Ensure(FsDir root, string[] parts)
    {
        var current = root;
        foreach (var part in parts)
        {
            var next = current.FindDir(part);
            if (next is null || next.Name != part)
            {
                next = new FsDir(part, Combine(current.RelativePath, part));
                current.Dirs.Add(next);
            }
            current = next;
        }
        return current;
    }
}
