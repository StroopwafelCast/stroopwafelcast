using StroopwafelCast.Core.Activity;

namespace StroopwafelCast.Tests.Tasks;

public sealed class MediaWorkGateTests
{
    private static readonly TimeSpan Soon = TimeSpan.FromSeconds(5);

    [Fact]
    public async Task One_turn_at_a_time_in_the_order_asked()
    {
        var gate = new MediaWorkGate();
        var first = await gate.EnterAsync(() => false, null, default);
        var waited = false;
        var second = gate.EnterAsync(() => false, () => waited = true, default);
        Assert.True(waited);
        Assert.False(second.IsCompleted);

        first!.Dispose();
        first.Dispose(); // passing it on twice changes nothing
        // Asking again at once goes behind the one already waiting.
        var again = gate.EnterAsync(() => false, null, default);
        using (var turn = await second.WaitAsync(Soon))
        {
            Assert.NotNull(turn);
            Assert.False(again.IsCompleted);
        }
        using var third = await again.WaitAsync(Soon);
        Assert.NotNull(third);
    }

    [Fact]
    public async Task Giving_up_or_cancelling_leaves_the_queue()
    {
        var gate = new MediaWorkGate();
        var held = await gate.EnterAsync(() => false, null, default);
        var giveUp = false;
        var gaveUp = gate.EnterAsync(() => giveUp, null, default);
        using var cancel = new CancellationTokenSource();
        var cancelled = gate.EnterAsync(() => false, null, cancel.Token);

        giveUp = true;
        Assert.Null(await gaveUp.WaitAsync(Soon));
        await cancel.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelled.WaitAsync(Soon));

        held!.Dispose();
        using var next = await gate.EnterAsync(() => false, null, default).WaitAsync(Soon);
        Assert.NotNull(next);
    }
}
