using StroopwafelCast.Core.Playback;

namespace StroopwafelCast.Tests.Playback;

public sealed class TranscodingSettingsTests
{
    private static readonly TranscodingSettings Saved = new("cpu", "graphics", 3);

    [Fact]
    public void A_choice_leaves_the_others_as_they_were()
    {
        Assert.Equal(new TranscodingSettings("nvenc", "graphics", 3), Saved.With("nvenc", null, null));
        Assert.Equal(new TranscodingSettings("cpu", "auto", 3), Saved.With(null, "auto", null));
        Assert.Equal(new TranscodingSettings("cpu", "graphics", 5), Saved.With(null, null, 5));
    }

    [Fact]
    public void Zero_at_once_is_automatic_again() => Assert.Null(Saved.With(null, null, 0).Max);
}
