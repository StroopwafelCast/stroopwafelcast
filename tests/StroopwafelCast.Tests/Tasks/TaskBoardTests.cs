using StroopwafelCast.Core.Configuration;
using StroopwafelCast.Core.Tasks;
using Microsoft.Extensions.Logging.Abstractions;

namespace StroopwafelCast.Tests.Tasks;

public sealed class TaskBoardTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "stroopwafelcast-tests-tasks", Guid.NewGuid().ToString("N"));

    public TaskBoardTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    private TaskBoard Board() => new(new StroopwafelCastPaths(_dir), TimeProvider.System, NullLogger<TaskBoard>.Instance);

    [Fact]
    public void A_run_reports_progress_and_its_last_run_survives_a_restart()
    {
        var board = Board();
        using (var run = board.Begin("artwork"))
        {
            run.Report(3, 10);
            Assert.Equal((3, 10), (board.Running("artwork")!.Done, board.Running("artwork")!.Total));
            run.Finish(TaskResult.Partial, "8 of 10 downloaded");
        }
        Assert.Null(board.Running("artwork"));

        var again = Board().Last("artwork");
        Assert.Equal(TaskResult.Partial, again!.Result);
        Assert.Equal("8 of 10 downloaded", again.Summary);
    }

    [Fact]
    public void An_unfinished_run_records_nothing_and_a_broken_file_is_ignored()
    {
        var board = Board();
        using (board.Begin("music-info")) { }
        Assert.Null(board.Last("music-info"));

        File.WriteAllText(Path.Combine(_dir, "tasks.json"), "{ not json");
        Assert.Null(Board().Last("music-info"));
        board.Fail("music-info", "MusicBrainz answered 503.");
        Assert.Equal(TaskResult.Failed, Board().Last("music-info")!.Result);
    }
}
