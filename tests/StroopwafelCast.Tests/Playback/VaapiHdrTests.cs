using StroopwafelCast.Core.Playback;
using StroopwafelCast.Core.Probing;

namespace StroopwafelCast.Tests.Playback;

/// <summary>Where HDR becomes SDR on Intel and AMD graphics: on the processor, or on the chip where the copy is too slow.</summary>
public sealed class VaapiHdrTests
{
    private static VaapiDevice Device(bool hdrOnChip) =>
        new("/dev/dri/renderD128", "0000:00:02.0", "Intel", "Intel graphics", new HashSet<string> { "hevc10" }, false, true, CanHdr: true, HdrOnChip: hdrOnChip);

    private static ProbeStream Video(string? transfer, int? dvProfile = null) =>
        new(0, "video", "hevc", "Main 10", null, null, true, false, null, null, 3840, 2160, 10, "yuv420p10le", transfer, DvProfile: dvProfile);

    [Theory]
    [InlineData("smpte2084", null)]
    [InlineData("smpte2084", 8)] // Dolby Vision over HDR10
    public void Hdr10_stays_on_a_chip_with_a_slow_copy(string transfer, int? dvProfile)
    {
        var chain = TranscodePlan.VaapiHdrChain(Device(hdrOnChip: true), Video(transfer, dvProfile), 1920, 1080);

        Assert.DoesNotContain("hwdownload", chain);
        // The brightness goes first: after the tone mapping it makes black grey.
        Assert.StartsWith("scale_vaapi=w=1920:h=1080:format=p010,procamp_vaapi=b=16,tonemap_vaapi=", chain);
    }

    [Theory]
    [InlineData(false, "smpte2084", null)] // the copy is fast: the better colours
    [InlineData(true, "arib-std-b67", null)] // HLG
    [InlineData(true, null, 5)] // Dolby Vision alone
    [InlineData(true, "smpte2084", 5)]
    public void Other_hdr_goes_through_the_processor(bool hdrOnChip, string? transfer, int? dvProfile)
    {
        var chain = TranscodePlan.VaapiHdrChain(Device(hdrOnChip), Video(transfer, dvProfile), 1920, 1080);

        Assert.Contains("hwdownload,format=p010le,tonemapx=", chain);
        Assert.DoesNotContain("tonemap_vaapi", chain);
    }

    [Theory]
    [InlineData("auto", true, true, true)]
    [InlineData("auto", true, false, false)]
    [InlineData("auto", false, true, false)] // a chip that can't
    [InlineData("cpu", true, true, false)]
    [InlineData("graphics", true, false, true)]
    [InlineData("graphics", false, false, false)]
    public void The_admins_choice_wins_from_the_measurement(string choice, bool can, bool slowCopy, bool onChip) =>
        Assert.Equal(onChip, TranscodeHardware.WithHdrChoice(Device(false) with { CanHdr = can, SlowCopy = slowCopy }, choice).HdrOnChip);
}
