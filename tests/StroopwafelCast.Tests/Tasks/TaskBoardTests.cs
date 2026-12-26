using StroopwafelCast.Core.Configuration;
using StroopwafelCast.Core.Tasks;
using StroopwafelCast.Tests.Support;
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

    private TaskBoard Board(TimeProvider? time = null) => new(new StroopwafelCastPaths(_dir), time ?? TimeProvider.System, NullLogger<TaskBoard>.Instance);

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
    public void A_run_that_went_as_the_one_before_is_saved_only_now_and_then()
    {
        var clock = new TestClock(new DateTime(2026, 1, 1, 0, 0, 0));
        var board = Board(clock);
        var first = clock.GetUtcNow().UtcDateTime;
        Plan(TaskResult.Ok);

        clock.Advance(TimeSpan.FromMinutes(15));
        Plan(TaskResult.Ok);
        Assert.Equal(first.AddMinutes(15), board.Last("plan-recordings")!.FinishedAt); // shown at once
        Assert.Equal(first, Saved());

        clock.Advance(TimeSpan.FromMinutes(15));
        Plan(TaskResult.Failed);
        Assert.Equal(first.AddMinutes(30), Saved());

        clock.Advance(TaskBoard.SaveSameEvery);
        Plan(TaskResult.Failed);
        Assert.Equal(first.AddMinutes(30) + TaskBoard.SaveSameEvery, Saved());

        void Plan(TaskResult result)
        {
            using var run = board.Begin("plan-recordings");
            run.Finish(result, null);
        }

        DateTime Saved() => Board().Last("plan-recordings")!.FinishedAt;
    }

    [Fact]
    public void A_run_reports_the_item_it_works_on_until_the_next_one()
    {
        var board = Board();
        using var run = board.Begin("trickplay");
        run.Report(3, 10);
        run.Item("Testserie S01E02", 40, 130);
        Assert.Equal((3, 10, new TaskItem("Testserie S01E02", 40, 130)),
            (board.Running("trickplay")!.Done, board.Running("trickplay")!.Total, board.Running("trickplay")!.Item));

        run.Report(4, 10);
        Assert.Null(board.Running("trickplay")!.Item);
    }

    [Theory]
    [InlineData("Testfilm", null, null, null, "Testfilm")]
    [InlineData("Begin", "Testserie", 1, 2, "Testserie S01E02")]
    [InlineData("Achter de schermen", "Testserie", null, null, "Testserie: Achter de schermen")]
    public void An_item_is_named_after_what_it_belongs_to(string title, string? series, int? season, int? episode, string expected) =>
        Assert.Equal(expected, TaskItem.NameOf(title, series, season, episode));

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
