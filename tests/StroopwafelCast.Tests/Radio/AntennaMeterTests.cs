using StroopwafelCast.Core.Entities;
using StroopwafelCast.Core.Radio;
using StroopwafelCast.Core.Radio.Dab;
using StroopwafelCast.Core.Radio.Sdr;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace StroopwafelCast.Tests.Radio;

[Trait("Category", "Media")]
public sealed class AntennaMeterTests : IDisposable
{
    private const string Stick = "sim:one";
    private readonly SimulatedRadioBackend _backend;
    private readonly RadioPool _pool;
    private readonly AntennaMeter _meter;

    public AntennaMeterTests()
    {
        var setup = new SimulatedRadioSetup
        {
            Devices = [new() { Key = Stick, Name = "Made-up stick" }],
            Fm = [new() { FrequencyMhz = 95.3, Pi = "1234", Name = "MADE UP" }],
            Dab = [new() { Channel = "6B", Label = "Clear", Snr = 14 }, new() { Channel = "9D", Label = "Faint", Snr = 6 }],
        };
        _backend = new SimulatedRadioBackend(setup, NullLoggerFactory.Instance);
        _pool = new RadioPool(_backend, new StickDabDecoders(), TimeProvider.System, NullLoggerFactory.Instance);
        _meter = new AntennaMeter(_pool, NullLogger<AntennaMeter>.Instance);
    }

    public void Dispose()
    {
        _meter.Dispose();
        _pool.Dispose();
    }

    private async Task<AntennaReading> ReadUntilAsync(bool fm, bool dab, Func<AntennaReading, bool> done)
    {
        for (var i = 0; i < 300; i++)
        {
            var reading = _meter.Read(Stick, fm, dab);
            if (done(reading)) return reading;
            await Task.Delay(200, TestContext.Current.CancellationToken);
        }
        throw new TimeoutException("The meter didn't get there: " + _meter.Read(Stick, fm, dab));
    }

    [Fact]
    public async Task Finds_and_measures_both_bands()
    {
        var reading = await ReadUntilAsync(true, true, r => r.Bands.All(b => b.Signals.Count > 0));

        Assert.Null(reading.Problem);
        var dab = reading.Bands.Single(b => b.Band == RadioBand.Dab).Signals;
        Assert.Equal(["DAB+ 6B", "DAB+ 9D"], dab.Select(s => s.Label));
        Assert.Equal(4, dab[0].Signal.Bars);
        Assert.Equal(2, dab[1].Signal.Bars);
        var fm = Assert.Single(reading.Bands.Single(b => b.Band == RadioBand.Fm).Signals);
        Assert.Equal("FM 95.3", fm.Label);
        Assert.Equal(4, fm.Signal.Bars);
    }

    [Fact]
    public async Task A_scan_gets_the_stick_at_once()
    {
        await ReadUntilAsync(true, false, r => r.Bands[0].Progress > 0);
        using (await _meter.HoldAsync(Stick))
        {
            await using var tuner = await _pool.TakeForScanAsync(Stick, TestContext.Current.CancellationToken);
            Assert.Contains("scanning", _meter.Read(Stick, true, false).Problem);
        }
        await ReadUntilAsync(true, false, r => r.Problem is null && r.Bands[0].Progress > 0);
    }

    [Fact]
    public async Task Says_when_the_stick_is_gone_and_finds_it_again()
    {
        _backend.Unplug(Stick);
        await ReadUntilAsync(true, false, r => r.Problem is not null);
        _backend.Replug(Stick);
        await ReadUntilAsync(true, false, r => r.Problem is null && r.Bands[0].Progress > 0);
    }
}
