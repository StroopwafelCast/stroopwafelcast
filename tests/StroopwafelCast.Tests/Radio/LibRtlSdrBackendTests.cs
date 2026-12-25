using StroopwafelCast.Core.Radio.Sdr;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace StroopwafelCast.Tests.Radio;

/// <summary>A stick keeps its key, also when the server may not open it: librtlsdr then gives no serial and no name.</summary>
public sealed class LibRtlSdrBackendTests : IDisposable
{
    private readonly string _usb = Directory.CreateTempSubdirectory("stroopwafelcast-usb-").FullName;

    public void Dispose() => Directory.Delete(_usb, recursive: true);

    private void Stick(string port, int address, string? serial, string vendor = "0bda", string product = "2838")
    {
        var dir = Directory.CreateDirectory(Path.Combine(_usb, port)).FullName;
        void Write(string name, string text) => File.WriteAllText(Path.Combine(dir, name), text + "\n");
        Write("idVendor", vendor);
        Write("idProduct", product);
        Write("manufacturer", "Made up");
        Write("product", "Stick " + port);
        Write("busnum", "1");
        Write("devnum", address.ToString());
        if (serial is not null) Write("serial", serial);
    }

    private RadioDevice Describe(int index, string serial, string name) =>
        LibRtlSdrBackend.Describe(new LibRtlSdrBackend(NullLoggerFactory.Instance, _usb).UsbSticks(), index, serial, name);

    [Fact]
    public void A_stick_we_may_not_open_has_the_key_it_has_when_we_may()
    {
        Stick("1-1.1", 2, "77", vendor: "1d6b", product: "0002"); // a hub
        Stick("1-1.4", 3, "00000001");

        var open = Describe(0, "00000001", "Made up Stick 1-1.4");
        Assert.Equal(new RadioDevice("rtlsdr:0bda:2838:00000001", "RTL-SDR (Made up Stick 1-1.4)"), open);
        Assert.Equal(open, Describe(0, "", ""));
    }

    [Fact]
    public void Sticks_with_the_same_serial_have_their_port_in_the_key()
    {
        Stick("1-1.4", 3, "00000001");
        Stick("1-1.2", 5, "00000001");
        Stick("1-1.3", 7, "other");

        Assert.Equal("rtlsdr:0bda:2838:00000001:1-1.4", Describe(0, "00000001", "x").Key);
        Assert.Equal("rtlsdr:0bda:2838:00000001:1-1.2", Describe(1, "", "").Key);
        Assert.Equal("rtlsdr:0bda:2838:other", Describe(2, "", "").Key);
    }

    [Fact]
    public void A_stick_without_a_serial_or_one_we_do_not_see_has_a_key_too()
    {
        Assert.Equal(new RadioDevice("rtlsdr:index:0", "RTL-SDR"), Describe(0, "", ""));
        Stick("1-1.4", 3, null);
        Assert.Equal("rtlsdr:0bda:2838:", Describe(0, "", "").Key);
    }
}
