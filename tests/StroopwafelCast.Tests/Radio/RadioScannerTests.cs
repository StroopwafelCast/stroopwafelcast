using StroopwafelCast.Core.Radio;
using StroopwafelCast.Core.Radio.Dab;
using StroopwafelCast.Core.Radio.Sdr;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace StroopwafelCast.Tests.Radio;

public sealed class RadioScannerTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Counts_fm_stations_while_it_listens_and_never_goes_back()
    {
        var loggers = NullLoggerFactory.Instance;
        var simulated = new SimulatedRadioBackend(new SimulatedRadioSetup
        {
            Devices = [new() { Key = "sim:a", Name = "Made-up stick" }],
            Fm =
            [
                new() { FrequencyMhz = 88.9, Pi = "1234", Name = "MADE UP" },
                new() { FrequencyMhz = 101.3, Pi = "2345", Name = "INVENTED" },
            ],
        }, loggers);
        using var pool = new RadioPool(simulated, new StickDabDecoders(), TimeProvider.System, loggers);
        var steps = new List<RadioScanProgress>();
        await using var tuner = await pool.TakeForScanAsync("sim:a", Ct);

        var result = await new RadioScanner(NullLogger<RadioScanner>.Instance).ScanAsync(tuner, fm: true, dab: false, new HashSet<int>(), steps.Add, Ct);

        Assert.Equal(2, result.Fm.Count);
        Assert.Equal(steps.Select(s => s.Done).Order(), steps.Select(s => s.Done));
        Assert.Equal(steps.Select(s => s.Found).Order(), steps.Select(s => s.Found));
        Assert.Contains(steps, s => s.Found == 1 && s.Done < s.Total);
        Assert.All(steps, s => Assert.InRange(s.Done, 0, s.Total));
    }
}
