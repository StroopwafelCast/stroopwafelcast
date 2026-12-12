using System.Text;
using StroopwafelCast.Core.Logs;

namespace StroopwafelCast.Tests.Logs;

public sealed class LogFilesTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "stroopwafelcast-tests-logs", Guid.NewGuid().ToString("N"));

    public LogFilesTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    private static List<LogEntry> Parse(string text) => LogParser.Parse(Encoding.UTF8.GetBytes(text));

    [Fact]
    public void A_line_gives_its_time_in_utc_level_source_and_message()
    {
        var entry = Assert.Single(Parse("2026-11-16 00:06:08.314 +01:00 [INF] StroopwafelCast.Core.Playback.TranscodeHardware: Transcodes use NVENC on a test GPU\n"));
        Assert.Equal(new DateTime(2026, 11, 15, 23, 6, 8, 314, DateTimeKind.Utc), entry.Time);
        Assert.Equal(DateTimeKind.Utc, entry.Time.Kind);
        Assert.Equal(LogEntryLevel.Information, entry.Level);
        Assert.Equal("StroopwafelCast.Core.Playback.TranscodeHardware", entry.Source);
        Assert.Equal("Transcodes use NVENC on a test GPU", entry.Message);
        Assert.Null(entry.Detail);
        Assert.Equal(0, entry.Offset);
    }

    [Fact]
    public void Older_lines_without_a_source_keep_their_whole_message()
    {
        var entries = Parse("""
            2026-11-16 00:01:48.747 +01:00 [INF] Looking up 476 artists online
            2026-11-16 00:01:49.000 +01:00 [WRN] Scanning: Films
            2026-11-16 00:01:50.000 +01:00 [INF] Not watching /run/user/1000/gvfs/smb-share:server=x,share=home/music: it's on a network share

            """);
        Assert.Equal(3, entries.Count);
        Assert.All(entries, e => Assert.Null(e.Source));
        Assert.Equal("Scanning: Films", entries[1].Message);
        Assert.Equal(LogEntryLevel.Warning, entries[1].Level);
        Assert.StartsWith("Not watching /run/user", entries[2].Message);
    }

    [Fact]
    public void An_event_without_a_category_has_no_source()
    {
        var entry = Assert.Single(Parse("2026-11-16 10:00:00.000 +00:00 [ERR] : Something broke\n"));
        Assert.Null(entry.Source);
        Assert.Equal("Something broke", entry.Message);
        Assert.Equal(LogEntryLevel.Error, entry.Level);
    }

    [Fact]
    public void Lines_after_the_first_are_its_detail()
    {
        var entries = Parse("""
            2026-11-07 17:33:33.648 +01:00 [ERR] Microsoft.Extensions.Hosting.Internal.Host: Hosting failed to start
            System.IO.IOException: Failed to bind to address http://127.0.0.1:5180: address already in use.
             ---> System.Net.Sockets.SocketException (98): Address already in use
            2026-11-07 17:33:34.000 +01:00 [FTL] StroopwafelCast.Api.Program: Stopped

            """);
        Assert.Equal(2, entries.Count);
        Assert.Equal("Hosting failed to start", entries[0].Message);
        Assert.Equal("System.IO.IOException: Failed to bind to address http://127.0.0.1:5180: address already in use.\n ---> System.Net.Sockets.SocketException (98): Address already in use",
            entries[0].Detail);
        Assert.Equal(LogEntryLevel.Fatal, entries[1].Level);
        Assert.Null(entries[1].Detail);
    }

    [Fact]
    public void Offsets_are_bytes_into_the_file()
    {
        const string first = "2026-11-16 10:00:00.000 +00:00 [INF] A.B: Größe\n";
        var entries = Parse(first + "2026-11-16 10:00:01.000 +00:00 [INF] A.B: next\n");
        Assert.Equal(Encoding.UTF8.GetByteCount(first), entries[1].Offset);
    }

    private string Write(string name, string text)
    {
        var path = Path.Combine(_dir, name);
        File.WriteAllText(path, text);
        return path;
    }

    private static string Line(int n, string level = "INF") => $"2026-11-16 10:00:{n:00}.000 +00:00 [{level}] StroopwafelCast.Test: line {n}\n";

    [Fact]
    public void A_window_skips_a_partial_entry_at_its_start_and_a_half_written_line_at_its_end()
    {
        var text = Line(1) + "detail of 1\n" + Line(2) + Line(3) + "2026-11-16 10:00:04.000 +00:00 [INF] StroopwafelCast.Test: half";
        var path = Write("stroopwafelcast-20261116.log", text);
        var fromDetail = Encoding.UTF8.GetByteCount(Line(1)) + 3; // inside "detail of 1"

        var window = LogFiles.Read(path, from: fromDetail);

        Assert.Equal(["line 2", "line 3"], window.Entries.Select(e => e.Message));
        Assert.Equal(window.Entries[0].Offset, window.Start);
        Assert.Equal(Encoding.UTF8.GetByteCount(Line(1) + "detail of 1\n" + Line(2) + Line(3)), window.End);
        Assert.Equal(Encoding.UTF8.GetByteCount(text), window.Size);

        // Once the line is finished, reading on from the end gives just it.
        File.AppendAllText(path, " done\n");
        var next = LogFiles.Read(path, from: window.End);
        Assert.Equal("half done", Assert.Single(next.Entries).Message);
    }

    [Fact]
    public void Without_a_start_it_reads_the_last_bytes_and_earlier_ones_up_to_that()
    {
        var text = string.Concat(Enumerable.Range(1, 9).Select(n => Line(n)));
        var path = Write("stroopwafelcast-20261116.log", text);
        var lineBytes = Encoding.UTF8.GetByteCount(Line(1));

        var tail = LogFiles.Read(path, maxBytes: lineBytes * 3 + 5);
        Assert.Equal(["line 7", "line 8", "line 9"], tail.Entries.Select(e => e.Message));

        var earlier = LogFiles.Read(path, to: tail.Start, maxBytes: lineBytes * 3 + 5);
        Assert.Equal(["line 4", "line 5", "line 6"], earlier.Entries.Select(e => e.Message));
        Assert.Equal(tail.Start, earlier.End);
    }

    [Fact]
    public void A_start_past_the_end_reads_a_replaced_file_from_the_beginning()
    {
        var path = Write("stroopwafelcast-20261116.log", Line(1));
        var window = LogFiles.Read(path, from: 10_000);
        Assert.Equal("line 1", Assert.Single(window.Entries).Message);
    }

    [Fact]
    public void Only_the_daily_files_are_listed_newest_first_and_opened()
    {
        Write("stroopwafelcast-20261115.log", Line(1));
        Write("stroopwafelcast-20261116.log", Line(1));
        Write("stroopwafelcast-20261116_001.log", Line(1));
        Write("notes.txt", "x");
        Write("stroopwafelcast-latest.log", "x");

        Assert.Equal(["stroopwafelcast-20261116_001", "stroopwafelcast-20261116", "stroopwafelcast-20261115"], LogFiles.List(_dir).Select(f => f.Name));
        Assert.Equal(new DateOnly(2026, 11, 16), LogFiles.List(_dir)[0].Day);
        Assert.NotNull(LogFiles.PathOf(_dir, "stroopwafelcast-20261116"));
        Assert.Null(LogFiles.PathOf(_dir, "stroopwafelcast-latest"));
        Assert.Null(LogFiles.PathOf(_dir, "../stroopwafelcast-20261116"));
        Assert.Null(LogFiles.PathOf(_dir, "stroopwafelcast-20261117"));
    }

    [Fact]
    public void Levels_are_counted()
    {
        var path = Write("stroopwafelcast-20261116.log", Line(1) + Line(2, "WRN") + Line(3, "WRN") + Line(4, "ERR") + "detail\n");
        var counts = LogFiles.CountLevels(path);
        Assert.Equal(2, counts[LogEntryLevel.Warning]);
        Assert.Equal(1, counts[LogEntryLevel.Error]);
        Assert.Equal(1, counts[LogEntryLevel.Information]);
    }
}
