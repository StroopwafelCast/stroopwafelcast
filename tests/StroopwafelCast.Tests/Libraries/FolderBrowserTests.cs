using System.Runtime.Versioning;
using StroopwafelCast.Core.Libraries;
using StroopwafelCast.Core.Scanning;

namespace StroopwafelCast.Tests.Libraries;

/// <summary>The admin's folder picker: listing folders (and playlist or guide files), places, New folder.</summary>
[SupportedOSPlatform("linux")]
public sealed class FolderBrowserTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "stroopwafelcast-browse-" + Guid.NewGuid().ToString("N"));

    public FolderBrowserTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        foreach (var dir in Directory.EnumerateDirectories(_root, "*", SearchOption.AllDirectories))
            new DirectoryInfo(dir).UnixFileMode |= UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
        Directory.Delete(_root, recursive: true);
    }

    private string Make(string relative, bool file = false)
    {
        var path = Path.Combine(_root, relative);
        Directory.CreateDirectory(file ? Path.GetDirectoryName(path)! : path);
        if (file) File.WriteAllText(path, "x");
        return path;
    }

    [Fact]
    public async Task Lists_folders_in_number_order_without_hidden_ones()
    {
        foreach (var name in new[] { "Season 10", "season 2", "Alpha", ".hidden", "@eaDir", "#recycle", "Season 1" }) Make(name);
        Make("film.mkv", file: true);
        var listing = await FolderBrowser.BrowseAsync(_root, BrowseFiles.None, default);
        Assert.Equal(_root, listing.Path);
        Assert.Equal(Path.GetDirectoryName(_root), listing.Parent);
        Assert.Equal(["Alpha", "Season 1", "season 2", "Season 10"], listing.Entries.Select(e => e.Name));
        Assert.All(listing.Entries, e => Assert.True(e.IsFolder));
        Assert.Null(listing.Error);
    }

    [Fact]
    public async Task Shows_the_files_that_fit_after_the_folders()
    {
        Make("sub");
        Make("tv.m3u8", file: true);
        Make("radio.PLS", file: true);
        Make("guide.xml.gz", file: true);
        Make("notes.txt", file: true);
        var playlists = await FolderBrowser.BrowseAsync(_root, BrowseFiles.Playlist, default);
        Assert.Equal(["sub", "radio.PLS", "tv.m3u8"], playlists.Entries.Select(e => e.Name));
        Assert.Equal(1, playlists.Entries.Single(e => e.Name == "tv.m3u8").Size);
        var guides = await FolderBrowser.BrowseAsync(_root, BrowseFiles.Guide, default);
        Assert.Equal(["sub", "guide.xml.gz"], guides.Entries.Select(e => e.Name));
    }

    [Fact]
    public async Task A_symlinked_folder_is_a_folder()
    {
        var target = Make("real");
        File.CreateSymbolicLink(Path.Combine(_root, "link"), target);
        var listing = await FolderBrowser.BrowseAsync(_root, BrowseFiles.None, default);
        Assert.True(listing.Entries.Single(e => e.Name == "link").IsFolder);
    }

    [Fact]
    public async Task A_missing_path_opens_its_nearest_parent_and_a_file_its_folder()
    {
        var films = Make("films");
        var missing = await FolderBrowser.BrowseAsync(Path.Combine(films, "gone", "deeper"), BrowseFiles.None, default);
        Assert.Equal(films, missing.Path);

        var guide = Make("guides/nl.xml", file: true);
        var file = await FolderBrowser.BrowseAsync(guide, BrowseFiles.Guide, default);
        Assert.Equal(Path.Combine(_root, "guides"), file.Path);
        Assert.Equal("nl.xml", file.Selected);

        Assert.Equal("/", (await FolderBrowser.BrowseAsync("", BrowseFiles.None, default)).Path);
        Assert.Null((await FolderBrowser.BrowseAsync("/", BrowseFiles.None, default)).Parent);
        await Assert.ThrowsAsync<ArgumentException>(() => FolderBrowser.BrowseAsync("media/films", BrowseFiles.None, default));
    }

    [Fact]
    public async Task A_folder_it_may_not_read_says_so()
    {
        Assert.SkipWhen(Environment.UserName == "root", "root reads everything");
        var locked = Make("locked");
        Make("locked/inside");
        new DirectoryInfo(locked).UnixFileMode = UnixFileMode.None;
        var listing = await FolderBrowser.BrowseAsync(locked, BrowseFiles.None, default);
        Assert.Equal(locked, listing.Path);
        Assert.Equal("No permission to read this folder.", listing.Error);
        Assert.Empty(listing.Entries);
    }

    [Fact]
    public async Task A_huge_folder_is_cut_off()
    {
        var big = Make("big");
        for (var i = 0; i < FolderBrowser.MaxEntries + 3; i++) Directory.CreateDirectory(Path.Combine(big, $"d{i}"));
        var listing = await FolderBrowser.BrowseAsync(big, BrowseFiles.None, default);
        Assert.True(listing.Truncated);
        Assert.Equal(FolderBrowser.MaxEntries, listing.Entries.Count);
    }

    [Fact]
    public void New_folder_is_made_but_never_inside_a_media_folder()
    {
        var disk = Make("disk");
        var films = Make("disk/films");
        List<(string, string)> media = [("Films", films)];

        var (made, _, _) = FolderBrowser.CreateFolder(disk, " Recordings ", media);
        Assert.Equal(Path.Combine(disk, "Recordings"), made);
        Assert.True(Directory.Exists(made));

        Assert.Equal(("name", $"Inside {films} of the library \"Films\": media folders are only read."),
            Problem(FolderBrowser.CreateFolder(films, "tv", media)));
        Assert.Equal(("name", "There's already something called Recordings here."), Problem(FolderBrowser.CreateFolder(disk, "Recordings", media)));
        Assert.Equal(("name", "Use a plain folder name."), Problem(FolderBrowser.CreateFolder(disk, "a/b", media)));
        Assert.Equal(("name", "Use a plain folder name."), Problem(FolderBrowser.CreateFolder(disk, "..", media)));
        Assert.Equal(("name", "Enter a name."), Problem(FolderBrowser.CreateFolder(disk, " ", media)));
        Assert.Equal(("parent", "Use an absolute path."), Problem(FolderBrowser.CreateFolder("disk", "x", media)));
        Assert.Equal(("parent", "Folder not found or not reachable."), Problem(FolderBrowser.CreateFolder(Path.Combine(_root, "nope"), "x", media)));

        static (string?, string?) Problem((string? Path, string? Field, string? Error) result)
        {
            Assert.Null(result.Path);
            return (result.Field, result.Error);
        }
    }

    [Fact]
    public void Places_start_with_media_and_list_libraries_and_disks_once()
    {
        var data = Make("data");
        var recordings = Make("data/recordings");
        var films = Make("films");
        var usb = Make("usb");
        var shares = Make("gvfs");
        Make("gvfs/smb-share:server=nas,share=home");
        var places = FolderBrowser.Places(data, recordings, [("Films", films), ("Gone", Path.Combine(_root, "gone"))],
            [new Mount(usb, "8:17", "ext4", "/dev/sdb1"), new Mount(films, "0:60", "cifs", "//nas/films"), new Mount(shares, "0:55", "fuse.gvfsd-fuse", "gvfsd-fuse")],
            inContainer: true);

        Assert.Contains(new BrowsePlace("Recordings", recordings, "places", false), places);
        Assert.Contains(new BrowsePlace("StroopwafelCast data", data, "places", false, ServerData: true), places);
        Assert.Contains(new BrowsePlace("Computer", "/", "places", false), places);
        Assert.DoesNotContain(places, p => p.Label == "Home"); // not in a container
        Assert.Contains(new BrowsePlace("Films", films, "libraries", false), places);
        Assert.DoesNotContain(places, p => p.Label == "Gone"); // doesn't exist
        Assert.Contains(new BrowsePlace("usb", usb, "disks", false), places);
        Assert.Contains(new BrowsePlace("home on nas", Path.Combine(shares, "smb-share:server=nas,share=home"), "disks", true), places);
        Assert.Single(places, p => p.Path == films); // the library, not again as a disk
    }

    [Fact]
    public void Places_outside_a_container_start_at_home_without_media()
    {
        var places = FolderBrowser.Places(Make("data"), Make("data/recordings"), [], [], inContainer: false);

        Assert.DoesNotContain(places, p => p.Path.StartsWith("/media", StringComparison.Ordinal));
        Assert.Equal("Home", places[0].Label);
    }

    [Fact]
    public void Places_on_a_synology_are_its_shared_folders()
    {
        if (OperatingSystem.IsWindows()) return; // no DSM there, and no Unix permissions
        var root = Make("nas");
        foreach (var folder in new[] { "volume1/@appdata", "volume1/#recycle", "volume1/films", "volume1/closed", "volumeUSB1/usbshare", "var/log" })
            Make($"nas/{folder}");
        var closed = Path.Combine(root, "volume1/closed");
        File.SetUnixFileMode(closed, UnixFileMode.None);
        try
        {
            var places = FolderBrowser.Places(Make("data"), Make("data/recordings"), [],
                [new Mount(Path.Combine(root, "volume1/films"), "0:40", "btrfs", "/dev/vg1")], inContainer: false, synologyRoot: root);

            // Root (a container) can read every folder, so only their order depends on it.
            Assert.Equal(["closed", "films", "usbshare"], places.Take(3).Select(p => p.Label).Order(StringComparer.Ordinal));
            if (!Environment.IsPrivilegedProcess) Assert.Equal("closed", places[2].Label);
            Assert.DoesNotContain(places, p => p.Label == "Home" || p.Group == "disks");
        }
        finally
        {
            File.SetUnixFileMode(closed, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    [Theory]
    [InlineData("smb-share:server=nas,share=home", "home on nas")]
    [InlineData("sftp:host=example.com", "example.com")]
    [InlineData("plain", "plain")]
    public void Names_gnome_shares(string name, string label) => Assert.Equal(label, FolderBrowser.ShareLabel(name));
}
