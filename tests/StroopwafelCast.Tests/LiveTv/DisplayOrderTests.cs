using StroopwafelCast.Core.LiveTv;

namespace StroopwafelCast.Tests.LiveTv;

public sealed class DisplayOrderTests
{
    private static readonly Guid A = Guid.NewGuid(), B = Guid.NewGuid(), C = Guid.NewGuid(), D = Guid.NewGuid();

    [Fact]
    public void Moves_after_another_or_to_the_front()
    {
        Assert.Equal([C, A, B, D], DisplayOrder.Move([A, B, C, D], C, null));
        Assert.Equal([B, C, A, D], DisplayOrder.Move([A, B, C, D], A, C));
        Assert.Equal([A, B, C, D], DisplayOrder.Move([A, B, C, D], D, C));
        Assert.Equal([A, B, C, D], DisplayOrder.Move([A, B, C, D], B, B));
    }

    [Fact]
    public void Refuses_unknown_ids()
    {
        Assert.Null(DisplayOrder.Move([A, B], C, null));
        Assert.Null(DisplayOrder.Move([A, B], A, C));
        Assert.Null(DisplayOrder.Move([A, B], C, C));
    }
}
