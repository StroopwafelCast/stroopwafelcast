using StroopwafelCast.Api.Endpoints;
using StroopwafelCast.Api.Infrastructure;

namespace StroopwafelCast.Tests.Discs;

public sealed class DiscProblemsTests
{
    [Fact]
    public void A_report_is_one_line_for_the_log()
    {
        Assert.Equal("cell vtsm2-10-19: 422 The menu couldn't be prepared",
            DiscProblems.Clean("cell vtsm2-10-19:\r\n  422\tThe menu couldn't be prepared\n", DiscProblems.MaxLength));
        Assert.Equal("", DiscProblems.Clean(null, 10));
    }

    [Fact]
    public void A_long_report_is_cut()
    {
        var cut = DiscProblems.Clean(new string('x', 2000), DiscProblems.MaxLength);
        Assert.Equal(DiscProblems.MaxLength, cut.Length);
        Assert.EndsWith("…", cut);
    }

    [Fact]
    public void Disc_problems_are_listed()
    {
        Assert.Contains("disc-problems", ServerFeatures.All);
    }
}
