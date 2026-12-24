using StroopwafelCast.Core.LiveTv.Hls;
using StroopwafelCast.Core.Radio;

namespace StroopwafelCast.Tests.Radio;

/// <summary>A station's pieces, as the two playlists list them.</summary>
public sealed class RadioPiecesTests : IDisposable
{
    private const string Prefix = "0123abcd";
    private static readonly DateTime Start = new(2030, 1, 1, 12, 0, 0, DateTimeKind.Utc);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private readonly string _dir = Directory.CreateTempSubdirectory("stroopwafelcast-pieces-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private RadioPieces Pieces(int minutes = 30) => new(_dir, Prefix, TimeSpan.FromMinutes(minutes));

    /// <summary>ffmpeg completes files: each holds its own number.</summary>
    private void Write(Action<string> onPiece, int first, int count, double seconds = 0.5)
    {
        for (var n = 0; n < count; n++)
        {
            File.WriteAllBytes(Path.Combine(_dir, $"{Prefix}-{first + n}.ts"), [(byte)(first + n)]);
            onPiece(FormattableString.Invariant($"{Prefix}-{first + n}.ts,{n * seconds:0.000000},{(n + 1) * seconds:0.000000}"));
        }
    }

    private static string[] Names(string playlist) => [.. playlist.Split('\n').Where(l => l.Contains(".ts"))];

    [Fact]
    public async Task Small_lists_each_piece_and_Normal_four_together()
    {
        var pieces = Pieces();
        Write(pieces.Begin(Start), 0, 9);
        var normal = pieces.Playlist(RadioBuffer.Normal);
        Assert.Equal([$"{Prefix}-0.ts", $"{Prefix}-1.ts"], Names(normal));
        Assert.Contains("#EXT-X-TARGETDURATION:2\n", normal);
        Assert.Contains("#EXTINF:2.000000,\n#EXT-X-PROGRAM-DATE-TIME:2030-01-01T12:00:02.000Z\n" + $"{Prefix}-1.ts\n", normal);
        Assert.DoesNotContain("SERVER-CONTROL", normal);
        Assert.Equal(new byte[] { 4, 5, 6, 7 }, await pieces.ReadAsync($"{Prefix}-1.ts", Ct));

        var small = pieces.Playlist(RadioBuffer.Small, "?viewer=someone");
        Assert.Equal(9, Names(small).Length);
        Assert.Contains("#EXT-X-TARGETDURATION:1\n", small);
        Assert.EndsWith($"#EXT-X-PROGRAM-DATE-TIME:2030-01-01T12:00:04.000Z\n{Prefix}-s8.ts?viewer=someone\n", small);
        Assert.Equal(new byte[] { 8 }, await pieces.ReadAsync($"{Prefix}-s8.ts", Ct));
    }

    [Fact]
    public void Each_buffer_starts_with_its_own_reserve()
    {
        var pieces = Pieces();
        var onPiece = pieces.Begin(Start);
        Write(onPiece, 0, 2);
        Assert.False(pieces.Ready(RadioBuffer.Small).IsCompleted);
        Write(onPiece, 2, 1);
        Assert.True(pieces.Ready(RadioBuffer.Small).IsCompletedSuccessfully);
        Write(onPiece, 3, 4);
        Assert.False(pieces.Ready(RadioBuffer.Normal).IsCompleted);
        Write(onPiece, 7, 1);
        Assert.True(pieces.Ready(RadioBuffer.Normal).IsCompletedSuccessfully);
    }

    [Fact]
    public async Task A_stream_that_stops_says_so_to_who_waits()
    {
        var pieces = Pieces();
        Write(pieces.Begin(Start), 0, 3);
        var waiting = pieces.WaitForAsync(3, Ct);
        pieces.Fail(new StationUnavailableException("It stopped."));
        await waiting.WaitAsync(TimeSpan.FromSeconds(1), Ct);
        await pieces.Ready(RadioBuffer.Small);
        Assert.Equal("It stopped.", (await Assert.ThrowsAsync<StationUnavailableException>(() => pieces.Ready(RadioBuffer.Normal))).Message);
    }

    [Fact]
    public async Task After_a_restart_the_numbers_go_on_and_no_segment_crosses_it()
    {
        var pieces = Pieces();
        var old = pieces.Begin(Start);
        Write(old, 0, 6);
        old($"{Prefix}-6.ts,3.000000,3.002667"); // the crumb at the end
        Assert.Equal(7, pieces.NextFile);
        var onPiece = pieces.Begin(Start.AddSeconds(10));
        old($"{Prefix}-7.ts,3.5,4.0"); // too late: ffmpeg was stopped
        Write(onPiece, 7, 4);

        var normal = pieces.Playlist(RadioBuffer.Normal);
        Assert.Equal(3, Names(normal).Length);
        Assert.Equal(new byte[] { 4, 5 }, await pieces.ReadAsync($"{Prefix}-1.ts", Ct));
        Assert.Equal(new byte[] { 7, 8, 9, 10 }, await pieces.ReadAsync($"{Prefix}-2.ts", Ct));
        Assert.EndsWith($"#EXT-X-DISCONTINUITY\n#EXTINF:2.000000,\n#EXT-X-PROGRAM-DATE-TIME:2030-01-01T12:00:10.000Z\n{Prefix}-2.ts\n", normal);
        Assert.Equal(10, Names(pieces.Playlist(RadioBuffer.Small)).Length);
    }

    [Fact]
    public async Task What_is_older_than_the_window_goes()
    {
        var pieces = Pieces(minutes: 1);
        Write(pieces.Begin(Start), 0, 10);
        Write(pieces.Begin(Start.AddSeconds(5)), 10, 190);
        var normal = pieces.Playlist(RadioBuffer.Normal);
        Assert.Equal(30, Names(normal).Length);
        Assert.Contains("#EXT-X-MEDIA-SEQUENCE:20\n#EXT-X-DISCONTINUITY-SEQUENCE:1\n", normal); // 3 + 47 so far
        Assert.DoesNotContain("#EXT-X-DISCONTINUITY\n", normal);
        Assert.Equal(120, Names(pieces.Playlist(RadioBuffer.Small)).Length);
        Assert.NotNull(await pieces.ReadAsync($"{Prefix}-19.ts", Ct)); // a player may just be at it
        Assert.Null(await pieces.ReadAsync($"{Prefix}-3.ts", Ct));
        Assert.InRange(Directory.GetFiles(_dir).Length, 120, 160);
    }

    [Fact]
    public async Task Small_gives_the_next_piece_at_once_and_only_what_is_new()
    {
        var pieces = Pieces();
        var onPiece = pieces.Begin(Start);
        Write(onPiece, 0, 100);
        var waiting = pieces.WaitForAsync(100, Ct);
        await Task.Delay(50, Ct);
        Assert.False(waiting.IsCompleted);
        Write(onPiece, 100, 1);
        await waiting.WaitAsync(TimeSpan.FromSeconds(1), Ct);

        var update = pieces.Playlist(RadioBuffer.Small, skip: true);
        Assert.Contains("#EXT-X-MEDIA-SEQUENCE:0\n", update);
        Assert.Contains("#EXT-X-SKIP:SKIPPED-SEGMENTS=76\n", update);
        Assert.Equal($"{Prefix}-s76.ts", Names(update)[0]);
        Assert.Equal(25, Names(update).Length);
        Assert.DoesNotContain("SKIP", pieces.Playlist(RadioBuffer.Normal, skip: true));
        await pieces.WaitForAsync(500, Ct).WaitAsync(TimeSpan.FromSeconds(1), Ct); // a player that lost its way isn't kept
    }

    [Theory]
    [InlineData("0123abcd-0.mp4")]
    [InlineData("ffffffff-0.ts")]
    [InlineData("../0123abcd-0.ts")]
    [InlineData("0123abcd-999999999.ts")]
    [InlineData("index.m3u8")]
    public async Task Only_its_own_segments_can_be_fetched(string name)
    {
        var pieces = Pieces();
        Write(pieces.Begin(Start), 0, 8);
        Assert.Null(await pieces.ReadAsync(name, Ct));
    }
}
