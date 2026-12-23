using System.Diagnostics;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SkiaSharp;
using StroopwafelCast.Core.Activity;
using StroopwafelCast.Core.Configuration;
using StroopwafelCast.Core.Data;
using StroopwafelCast.Core.Discs;
using StroopwafelCast.Core.Entities;
using StroopwafelCast.Core.Playback;
using StroopwafelCast.Core.Probing;
using StroopwafelCast.Core.Trickplay;
using StroopwafelCast.Tests.Support;

namespace StroopwafelCast.Tests.Trickplay;

/// <summary>Seek previews in two rounds: a few for every video first, then more of them; nothing while something is converted.</summary>
[Trait("Category", "Media")]
public sealed class TrickplayRoundsTests : IAsyncLifetime
{
    private const int Seconds = 130;
    private static readonly ProbeStream Video = JsonSerializer.Deserialize<ProbeStream>("""{"Index":0,"Type":"video","Codec":"h264","Width":320,"Height":180}""")!;

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "swc-rounds-" + Guid.NewGuid().ToString("N"));
    private readonly CapturingLogger<TrickplayService> _log = new();
    private readonly TranscodeSlots _slots = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly List<Guid> _files = [];
    private DbContextOptions<StroopwafelCastDbContext> _options = null!;
    private Guid _library, _folder;
    private TrickplayStore _store = null!;
    private TrickplayService _service = null!;
    private Task _running = Task.CompletedTask;

    private sealed class Factory(DbContextOptions<StroopwafelCastDbContext> options) : IDbContextFactory<StroopwafelCastDbContext>
    {
        public StroopwafelCastDbContext CreateDbContext() => new(options);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        var ffmpegDir = FfmpegDir();
        var locator = new FfmpegLocator(ffmpegDir);
        if (locator.FfmpegPath is null)
        {
            Assert.SkipUnless(Environment.GetEnvironmentVariable("STROOPWAFELCAST_REQUIRE_TOOLS") == "1", "ffmpeg isn't available");
            Assert.Fail("ffmpeg isn't available");
        }
        Directory.CreateDirectory(_dir);
        // Red to 30 s, green to 40 s, blue after: 30 s is in the first round, 5 s and 65 s only in the second.
        using var ffmpeg = Process.Start(new ProcessStartInfo(locator.FfmpegPath!,
        [
            "-v", "error", "-f", "lavfi", "-i", "color=red:s=320x180:r=5:d=30", "-f", "lavfi", "-i", "color=lime:s=320x180:r=5:d=10",
            "-f", "lavfi", "-i", $"color=blue:s=320x180:r=5:d={Seconds - 40}", "-filter_complex", "[0][1][2]concat=n=3,format=yuv420p",
            "-c:v", "libx264", "-preset", "ultrafast", "-g", "5", Path.Combine(_dir, "clip.mkv"),
        ]))!;
        await ffmpeg.WaitForExitAsync(Ct);
        Assert.Equal(0, ffmpeg.ExitCode);

        _options = new DbContextOptionsBuilder<StroopwafelCastDbContext>().UseSqlite($"Data Source={Path.Combine(_dir, "test.db")}").Options;
        await using (var db = new StroopwafelCastDbContext(_options))
        {
            await db.Database.MigrateAsync(Ct);
            var library = new Library { Name = "Testfilms", Type = LibraryType.Movies, SeekPreviews = true };
            var folder = new LibraryFolder { LibraryId = library.Id, Path = _dir };
            db.AddRange(library, folder);
            await db.SaveChangesAsync(Ct);
            (_library, _folder) = (library.Id, folder.Id);
        }
        await AddAsync("Oudste", 1);
        await AddAsync("Nieuwste", 2);

        _store = new TrickplayStore(new StroopwafelCastPaths(Path.Combine(_dir, "data")));
        TrickplayService.GiveWayDelay = TimeSpan.FromMilliseconds(20);
        _service = new TrickplayService(new Factory(_options), _store, locator, new MediaWorkGate(), new ActivityTracker(TimeProvider.System), _slots,
            new DvdCatalog(), new BlurayCatalog(), Options.Create(new StroopwafelCastOptions()), _log);
        _running = _service.RunAsync(_stop.Token);
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        await _running;
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    private static string? FfmpegDir()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (Directory.Exists(Path.Combine(dir.FullName, ".tools", "ffmpeg"))) return Path.Combine(dir.FullName, ".tools", "ffmpeg");
        return null;
    }

    private async Task AddAsync(string name, int day)
    {
        File.Copy(Path.Combine(_dir, "clip.mkv"), Path.Combine(_dir, name + ".mkv"));
        await using var db = new StroopwafelCastDbContext(_options);
        var item = new MediaItem
        {
            Kind = ItemKind.Movie, LibraryId = _library, Title = name, SortTitle = name, SearchTitle = name,
            DateAdded = new DateTime(2026, 5, day, 0, 0, 0, DateTimeKind.Utc),
        };
        var file = new MediaFile
        {
            ItemId = item.Id, LibraryFolderId = _folder, RelativePath = name + ".mkv", Container = "mkv", Size = 1000,
            ModifiedAt = new DateTime(2026, 4, 11, 12, 0, 0, DateTimeKind.Utc), DurationTicks = TimeSpan.FromSeconds(Seconds).Ticks,
            StreamsJson = JsonSerializer.Serialize(new[] { Video }),
        };
        db.AddRange(item, file);
        await db.SaveChangesAsync(Ct);
        _files.Add(file.Id);
    }

    private async Task IdleAsync()
    {
        await _service.WaitForIdleAsync(TimeSpan.FromSeconds(60));
        Assert.False(_service.Busy);
    }

    /// <summary>The thumbnails made, in order: "Nieuwste 3".</summary>
    private List<string> Made() => [.. _log.Messages.Where(l => l.Contains("seek previews of"))
        .Select(l => $"{Path.GetFileNameWithoutExtension(l.Split(" of ")[1].Split(" in ")[0])} {l.Split("Made ")[1].Split(' ')[0]}")];

    [Fact]
    public async Task Every_video_gets_the_first_round_before_any_gets_the_second()
    {
        _service.Request();
        await IdleAsync();
        Assert.Equal(["Nieuwste 3", "Oudste 3", "Nieuwste 13", "Oudste 13"], Made());

        var state = (await _service.StateAsync(_files[0], Ct))!;
        Assert.Equal((10, 13, 13, false), (state.Manifest.Interval, state.Manifest.Count, state.Manifest.Total, state.Finer));
        Assert.NotNull(state.Manifest.Picture);
        var stamp = state.Version[..state.Version.LastIndexOf('-')];
        var fine = await _service.SheetAsync(_files[0], 0, state.Version, Ct);
        var first = await _service.SheetAsync(_files[0], 0, stamp, Ct);
        Assert.NotNull(fine);
        Assert.NotNull(first); // a player that has the first round's keeps them
        Assert.NotEqual(first, fine);
        Assert.Null(await _service.SheetAsync(_files[0], 0, stamp + "-5", Ct));
        Assert.Null(await _service.SheetAsync(_files[0], 0, "other", Ct));

        using var sheet = SKBitmap.Decode(fine);
        SKColor At(int index) => sheet.GetPixel(index % 10 * 320 + 160, index / 10 * 180 + 90);
        Assert.True(At(0).Red > 200 && At(2).Red > 200);
        Assert.True(At(3).Green > 200, "from the first round"); // 30 s
        Assert.True(At(4).Blue > 200 && At(9).Blue > 200 && At(12).Blue > 200);
    }

    [Fact]
    public async Task A_thumbnail_shows_the_keyframe_before_its_moment_not_the_next_one()
    {
        // A keyframe every 10 s: red, green, blue.
        var clip = Path.Combine(_dir, "far.mkv");
        await RunAsync([
            "-v", "error", "-f", "lavfi", "-i", "color=red:s=320x180:r=5:d=10", "-f", "lavfi", "-i", "color=lime:s=320x180:r=5:d=10",
            "-f", "lavfi", "-i", "color=blue:s=320x180:r=5:d=10", "-filter_complex", "[0][1][2]concat=n=3,format=yuv420p",
            "-c:v", "libx264", "-g", "50", "-keyint_min", "50", "-sc_threshold", "0", "-bf", "3", clip,
        ]);
        var filters = TrickplayPlan.Filters(Video, 320, 180);
        var key = await RunAsync(TrickplayPlan.CopyArguments(clip, Video, 15));
        var alone = await RunAsync(TrickplayPlan.FrameArguments(filters), key);
        var usual = await RunAsync(TrickplayPlan.Arguments(clip, Video, 15, filters));
        foreach (var picture in new[] { alone, usual })
        {
            Assert.Equal(320 * 180 * 4, picture.Length);
            Assert.True(picture[0] < 50 && picture[1] > 200 && picture[2] < 50, $"rgb {picture[0]} {picture[1]} {picture[2]}");
        }
    }

    private static async Task<byte[]> RunAsync(IEnumerable<string> args, byte[]? input = null)
    {
        using var process = Process.Start(new ProcessStartInfo(new FfmpegLocator(FfmpegDir()).FfmpegPath!, args) { RedirectStandardInput = true, RedirectStandardOutput = true })!;
        if (input is not null) await process.StandardInput.BaseStream.WriteAsync(input, Ct);
        process.StandardInput.Close();
        using var output = new MemoryStream();
        await process.StandardOutput.BaseStream.CopyToAsync(output, Ct);
        await process.WaitForExitAsync(Ct);
        return output.ToArray();
    }

    [Fact]
    public async Task What_someone_plays_gets_both_rounds_first()
    {
        _service.Prefer(_files[0]);
        await IdleAsync();
        Assert.Equal(["Oudste 3", "Oudste 13"], Made().Take(2));
    }

    [Fact]
    public async Task Nothing_is_made_while_something_is_converted()
    {
        var slot = await _slots.TakeAsync(1, Ct);
        _service.Prefer(_files[0]);
        await Task.Delay(1000, Ct);
        var state = (await _service.StateAsync(_files[0], Ct))!;
        Assert.Equal(0, state.Manifest.Count);
        Assert.True(_service.Busy);

        slot.Dispose();
        await IdleAsync();
        Assert.Equal(4, Made().Count);
    }

    [Fact]
    public async Task The_player_hears_that_more_are_coming()
    {
        _service.Request();
        for (var i = 0; i < 1200 && Made().Count < 2; i++) await Task.Delay(5, Ct);
        using (await _slots.TakeAsync(1, Ct)) // stops the second round
        {
            var state = (await _service.StateAsync(_files[0], Ct))!;
            Assert.Equal((60, 3, true), (state.Manifest.Interval, state.Manifest.Count, state.Finer));
        }
        await IdleAsync();
        Assert.False((await _service.StateAsync(_files[0], Ct))!.Finer);
    }

    [Fact]
    public async Task Without_a_finer_interval_there_is_one_round()
    {
        await _stop.CancelAsync();
        await _running;
        var options = new StroopwafelCastOptions { Trickplay = { FineIntervalSeconds = 0 } };
        var service = new TrickplayService(new Factory(_options), _store, new FfmpegLocator(FfmpegDir()), new MediaWorkGate(),
            new ActivityTracker(TimeProvider.System), _slots, new DvdCatalog(), new BlurayCatalog(), Options.Create(options), _log);
        using var stop = new CancellationTokenSource();
        var running = service.RunAsync(stop.Token);
        service.Request();
        await service.WaitForIdleAsync(TimeSpan.FromSeconds(60));
        Assert.Equal(2, Made().Count);
        Assert.False((await service.StateAsync(_files[0], Ct))!.Finer);
        await stop.CancelAsync();
        await running;
    }
}
