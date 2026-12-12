using StroopwafelCast.Core.LiveTv.Tuners;

namespace StroopwafelCast.Tests.LiveTv.Tuners;

public sealed class RtlSdrTests
{
    [Theory]
    [InlineData("0bda", "2838", true)] // the generic RTL2832U + R820T stick (RTL2838UHIDIR), RTL-SDR Blog V3/V4
    [InlineData("0BDA", "2832", true)] // case and whitespace as sysfs might write them
    [InlineData("15f4", "0131", true)] // Astrometa: can do DVB-T2, still a radio
    [InlineData("0ccd", "00b4", true)] // a Terratec DAB stick
    [InlineData("2040", "8265", false)] // a DVB-T2 stick
    [InlineData("2040", "0264", false)] // another DVB-T2 stick
    [InlineData("0bda", "2831", false)] // RTL2831U: the older chip librtlsdr can't open
    public void Rtl_sdr_sticks_are_known_by_usb_id(string vendor, string product, bool expected) =>
        Assert.Equal(expected, RtlSdr.IsRtlSdr(vendor, product));
}
