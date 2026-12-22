using System.Diagnostics;
using System.Text.Json;
using StroopwafelCast.Core.Configuration;
using StroopwafelCast.Core.Data;
using StroopwafelCast.Core.Entities;
using StroopwafelCast.Core.Images;
using StroopwafelCast.Core.Probing;
using StroopwafelCast.Core.Scanning;
using StroopwafelCast.Tests.Support;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using SkiaSharp;

namespace StroopwafelCast.Tests.Images;

/// <summary>An episode or extra without a picture shows a frame of its own video; any other picture wins.</summary>
public sealed class EpisodeFramesTests : IAsyncLifetime
{
    private const int Seconds = 20;
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "swc-frames-" + Guid.NewGuid().ToString("N"));
    private readonly CapturingLogger<ImageStore> _log = new();
    private DbContextOptions<StroopwafelCastDbContext> _options = null!;
    private Guid _library, _episode, _file;

    private sealed class Factory(DbContextOptions<StroopwafelCastDbContext> options) : IDbContextFactory<StroopwafelCastDbContext>
    {
        public StroopwafelCastDbContext CreateDbContext() => new(options);
    }

    private static readonly ProbeStream Video = JsonSerializer.Deserialize<ProbeStream>("""{"Index":0,"Type":"video","Codec":"h264","Width":320,"Height":180}""")!;

    public async ValueTask InitializeAsync()
    {
        Directory.CreateDirectory(_dir);
        _options = new DbContextOptionsBuilder<StroopwafelCastDbContext>().UseSqlite($"Data Source={Path.Combine(_dir, "test.db")}").Options;
        await using var db = new StroopwafelCastDbContext(_options);
        await db.Database.MigrateAsync();
        var library = new Library { Name = "Testseries", Type = LibraryType.Shows };
        var folder = new LibraryFolder { LibraryId = library.Id, Path = _dir };
        var episode = new MediaItem { Kind = ItemKind.Episode, LibraryId = library.Id, Title = "Aflevering Een", SortTitle = "a", SearchTitle = "a" };
        var file = new MediaFile
        {
            ItemId = episode.Id, LibraryFolderId = folder.Id, RelativePath = "Een Bedachte Serie S01E01.mkv", Container = "mkv", Size = 1000,
            ModifiedAt = new DateTime(2026, 4, 11, 12, 0, 0, DateTimeKind.Utc), DurationTicks = TimeSpan.FromSeconds(Seconds).Ticks,
            StreamsJson = JsonSerializer.Serialize(new[] { Video }),
        };
        db.AddRange(library, folder, episode, file);
        await db.SaveChangesAsync();
        (_library, _episode, _file) = (library.Id, episode.Id, file.Id);
    }

    public ValueTask DisposeAsync()
    {
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
        return ValueTask.CompletedTask;
    }

    private async Task<(MediaItem Episode, List<Artwork> Art)> SyncAsync()
    {
        await using (var db = new StroopwafelCastDbContext(_options)) await EpisodeFrames.SyncAsync(db, _library, default);
        await using var after = new StroopwafelCastDbContext(_options);
        return (await after.Items.SingleAsync(i => i.Id == _episode), await after.Artwork.ToListAsync());
    }

    private async Task ChangeAsync(Func<StroopwafelCastDbContext, Task> change)
    {
        await using var db = new StroopwafelCastDbContext(_options);
        await change(db);
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task An_episode_without_a_picture_gets_one_frame()
    {
        await SyncAsync();
        var (episode, art) = await SyncAsync();
        var row = Assert.Single(art);
        Assert.Equal(ArtworkSource.Frame, row.Source);
        Assert.Equal((row.Id, row.Hash), (episode.PrimaryImageId, episode.PrimaryImageHash));
    }

    [Fact]
    public async Task An_extra_gets_one_too_and_a_movie_does_not()
    {
        await ChangeAsync(async db => (await db.Items.SingleAsync()).Kind = ItemKind.Extra);
        var (extra, art) = await SyncAsync();
        Assert.Equal(Assert.Single(art).Id, extra.PrimaryImageId);

        await ChangeAsync(async db =>
        {
            db.Artwork.RemoveRange(db.Artwork);
            var item = await db.Items.SingleAsync();
            (item.Kind, item.PrimaryImageId, item.PrimaryImageHash) = (ItemKind.Movie, null, null);
        });
        Assert.Empty((await SyncAsync()).Art);
    }

    [Fact]
    public async Task Another_video_is_another_picture()
    {
        var (before, _) = await SyncAsync();
        await ChangeAsync(async db => (await db.MediaFiles.SingleAsync()).Size = 2000);
        var (after, _) = await SyncAsync();
        Assert.Equal(before.PrimaryImageId, after.PrimaryImageId);
        Assert.NotEqual(before.PrimaryImageHash, after.PrimaryImageHash);
    }

    [Fact]
    public async Task A_missing_video_keeps_its_frame()
    {
        await SyncAsync();
        await ChangeAsync(async db => (await db.MediaFiles.SingleAsync()).MissingSince = DateTime.UtcNow);
        var (episode, art) = await SyncAsync();
        Assert.Equal(Assert.Single(art).Id, episode.PrimaryImageId);
    }

    [Theory]
    [InlineData(ArtworkSource.Tmdb, true)]
    [InlineData(ArtworkSource.Tmdb, false)]
    [InlineData(ArtworkSource.Local, true)]
    [InlineData(ArtworkSource.Local, false)]
    public async Task Any_other_picture_wins(ArtworkSource source, bool preferLocal)
    {
        await SyncAsync();
        var other = new Artwork { ItemId = _episode, Kind = ArtKind.Primary, Source = source, Hash = "0a0b0c0d" };
        await ChangeAsync(async db =>
        {
            db.Artwork.Add(other);
            ArtworkSelector.Apply(await db.Items.SingleAsync(i => i.Id == _episode), [.. await db.Artwork.ToListAsync(), other], preferLocal);
        });
        var (episode, art) = await SyncAsync();
        Assert.Equal(other.Id, episode.PrimaryImageId);
        Assert.Equal(source, Assert.Single(art).Source); // and the frame goes
    }

    [Fact]
    public async Task A_video_that_could_not_be_read_gets_none()
    {
        await ChangeAsync(async db => (await db.MediaFiles.SingleAsync()).ProbeError = "broken");
        var (episode, art) = await SyncAsync();
        Assert.Empty(art);
        Assert.Null(episode.PrimaryImageId);
    }

    [Fact]
    [Trait("Category", "Media")]
    public async Task The_picture_is_the_first_frame_that_is_not_dark()
    {
        var tools = Ffmpeg();
        // Black until 6 s (so at the first moment, 4 s), then green.
        var path = Path.Combine(_dir, "Een Bedachte Serie S01E01.mkv");
        using (var ffmpeg = Process.Start(Path.Combine(tools, "ffmpeg"), ["-v", "error", "-f", "lavfi", "-i", "color=c=black:s=320x180:r=24:d=6", "-f", "lavfi", "-i",
                   "color=c=lime:s=320x180:r=24:d=14", "-filter_complex", "[0][1]concat=n=2:v=1:a=0", "-c:v", "libx264", "-pix_fmt", "yuv420p", "-g", "24", path]))
        {
            await ffmpeg.WaitForExitAsync(TestContext.Current.CancellationToken);
            Assert.Equal(0, ffmpeg.ExitCode);
        }
        var frames = new VideoFrames(new FfmpegLocator(tools), new CapturingLogger<VideoFrames>());
        var store = new ImageStore(new Factory(_options), new StroopwafelCastPaths(Path.Combine(_dir, "data")), null!, null!, TimeProvider.System, _log, frames: frames);
        var (episode, _) = await SyncAsync();

        var found = Assert.IsType<ImageLookup.Found>(await store.GetAsync(episode.PrimaryImageId!.Value, episode.PrimaryImageHash!, 160, default));
        using var picture = SKBitmap.Decode(found.Path);
        Assert.Equal((160, 90), (picture.Width, picture.Height));
        var middle = picture.GetPixel(80, 45);
        Assert.True(middle is { Green: > 200, Red: < 60, Blue: < 60 }, middle.ToString());

        // Kept: another size needs no video any more, and a sweep leaves it.
        File.Delete(path);
        await store.SweepAsync(default);
        Assert.IsType<ImageLookup.Found>(await store.GetAsync(episode.PrimaryImageId!.Value, episode.PrimaryImageHash!, 240, default));
    }

    [Fact]
    [Trait("Category", "Media")]
    public async Task A_short_video_with_one_keyframe_gives_its_first_frame()
    {
        var tools = Ffmpeg();
        var path = Path.Combine(_dir, "short.mkv");
        using (var ffmpeg = Process.Start(Path.Combine(tools, "ffmpeg"), ["-v", "error", "-f", "lavfi", "-i", "color=c=lime:s=320x180:r=24:d=2",
                   "-c:v", "libx264", "-pix_fmt", "yuv420p", "-g", "48", path]))
        {
            await ffmpeg.WaitForExitAsync(TestContext.Current.CancellationToken);
            Assert.Equal(0, ffmpeg.ExitCode);
        }
        var frames = new VideoFrames(new FfmpegLocator(tools), new CapturingLogger<VideoFrames>());
        Assert.True(await frames.SaveAsync(path, "mkv", Video, 2, Path.Combine(_dir, "short.jpg"), TestContext.Current.CancellationToken));
    }

    private static string Ffmpeg()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var tools = Path.Combine(dir.FullName, ".tools", "ffmpeg");
            if (File.Exists(Path.Combine(tools, OperatingSystem.IsWindows() ? "ffmpeg.exe" : "ffmpeg"))) return tools;
        }
        if (TestEnvironment.ToolsRequired) Assert.Fail("ffmpeg is missing (.tools/ffmpeg).");
        Assert.Skip("ffmpeg is missing (npm run get-ffmpeg).");
        return "";
    }
}
