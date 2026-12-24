using System.Diagnostics;
using System.Runtime.InteropServices;
using StroopwafelCast.Core.Entities;
using StroopwafelCast.Core.LiveTv;
using StroopwafelCast.Core.Radio;
using StroopwafelCast.Core.Radio.Dab;
using StroopwafelCast.Core.Radio.Sdr;
using Microsoft.Extensions.Logging.Abstractions;

namespace StroopwafelCast.Tests.Radio.Dab;

/// <summary>The decoder on a (simulated) stick: scanning, listening, and what happens when things end.</summary>
public sealed class DabDecoderTests : IDisposable
{
    private const string Stick = "sim:one";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly string _folder = Directory.CreateTempSubdirectory().FullName;
    private readonly byte[] _slide = [.. Enumerable.Range(0, 900).Select(n => (byte)(n * 11))];
    private readonly SimulatedRadioBackend _backend;
    private readonly RadioPool _pool;

    public DabDecoderTests()
    {
        DabListener.NeedsSound();
        File.WriteAllBytes(Path.Combine(_folder, "one.png"), _slide);
        var setup = new SimulatedRadioSetup
        {
            Folder = _folder,
            Devices = [new() { Key = Stick, Name = "Made-up stick", Ppm = 3.1 }],
            Dab =
            [
                new()
                {
                    Channel = "6B", Label = "Made up", Snr = 14,
                    Services =
                    [
                        new() { Sid = "4001", Label = "First", Dls = "A text", Pty = "News", ToneHz = 500, Slide = "one.png" },
                        new() { Sid = "4002", Label = "Second", ToneHz = 700 },
                    ],
                },
            ],
        };
        _backend = new SimulatedRadioBackend(setup, NullLoggerFactory.Instance);
        _pool = new RadioPool(_backend, TimeProvider.System, NullLoggerFactory.Instance);
    }

    public void Dispose()
    {
        _pool?.Dispose();
        Directory.Delete(_folder, recursive: true);
    }

    private static RadioStationInfo Station(int sid, string name) => new(Guid.NewGuid(), name, null, null, null, Stick, sid, false,
        [new RadioReceptionInfo(RadioBand.Dab, DabChannels.Frequency("6B"), "6B", 0x8001, ReceptionQuality.Good, 14)]);

    private static async Task<short[]> ReadAsync(IRadioInput input, double seconds)
    {
        var bytes = new List<byte>();
        while (bytes.Count < seconds * 192_000) bytes.AddRange(await input.Data!.ReadAsync(Ct));
        return MemoryMarshal.Cast<byte, short>(bytes.ToArray()).ToArray();
    }

    /// <summary>How often the left channel goes through zero, as a frequency.</summary>
    private static double Tone(short[] samples)
    {
        var left = samples.Where((_, n) => n % 2 == 0).Skip(samples.Length / 4).ToArray();
        return left.Skip(1).Zip(left).Count(p => p.First >= 0 != p.Second >= 0) / 2.0 / (left.Length / 48000.0);
    }

    [Fact]
    public async Task Two_stations_of_an_ensemble_play_at_the_same_time()
    {
        var (now, other) = (new NowPlaying(), new NowPlaying());
        var clock = Stopwatch.StartNew();
        await using var first = await _pool.OpenAsync(Station(0x4001, "First"), now, Ct);
        Assert.InRange(clock.Elapsed.TotalSeconds, 0, 5);
        await using var second = await _pool.OpenAsync(Station(0x4002, "Second"), other, Ct);
        Assert.Contains("s16le", first.InputArgs);
        Assert.Equal(500, Tone(await ReadAsync(first, 1)), 10.0);
        Assert.Equal(700, Tone(await ReadAsync(second, 1)), 10.0);
        while (now.Latest is null || now.Slide is null) await Task.Delay(100, Ct);
        Assert.Equal("A text", now.Latest);
        Assert.Equal(_slide, now.Slide.Bytes);
        Assert.Null(other.Latest);
    }

    [Fact]
    public async Task Another_station_of_the_ensemble_starts_with_the_last_seconds()
    {
        await using var first = await _pool.OpenAsync(Station(0x4001, "First"), new NowPlaying(), Ct);
        await ReadAsync(first, 3);
        var clock = Stopwatch.StartNew();
        await using var second = await _pool.OpenAsync(Station(0x4002, "Second"), new NowPlaying(), Ct);
        var sound = await ReadAsync(second, 2.5);
        Assert.InRange(clock.Elapsed.TotalSeconds, 0, 1.5);
        Assert.Equal(700, Tone(sound), 10.0);
    }

    [Fact]
    public async Task The_sound_ends_when_the_stick_is_pulled_out()
    {
        await using var input = await _pool.OpenAsync(Station(0x4001, "First"), new NowPlaying(), Ct);
        _backend.Unplug(Stick);
        var rest = Task.Run(async () =>
        {
            await foreach (var _ in input.Data!.ReadAllAsync(Ct))
            {
            }
        }, Ct);
        await rest.WaitAsync(TimeSpan.FromSeconds(5), Ct);
        Assert.True(input.Ended.IsCancellationRequested);
        Assert.NotNull(input.EndReason);
    }

    [Fact]
    public async Task A_station_that_is_not_there_gives_a_reason()
    {
        var before = RadioPool.DabAudioTimeout;
        RadioPool.DabAudioTimeout = TimeSpan.FromSeconds(2);
        try
        {
            var ex = await Assert.ThrowsAsync<StationUnavailableException>(() => _pool.OpenAsync(Station(0x4999, "Gone"), new NowPlaying(), Ct));
            Assert.Contains("DAB+ 6B", ex.Message);
            Assert.Matches("^in sync .* SNR 1[0-9]\\.[0-9] dB, station not found, 0 pieces", ex.Detail);
        }
        finally
        {
            RadioPool.DabAudioTimeout = before;
        }
    }

    [Fact]
    public async Task A_scan_finds_the_stations_and_the_sticks_error()
    {
        await using var tuner = await _pool.TakeForScanAsync(Stick, Ct);
        var result = await new RadioScanner(NullLogger<RadioScanner>.Instance).ScanAsync(tuner, fm: false, dab: true, _ => { }, Ct);
        Assert.Null(result.Problem);
        var ensemble = Assert.Single(result.Dab);
        Assert.Equal(("6B", "Made up", 0x8001), (ensemble.Channel, ensemble.Label, ensemble.Id));
        Assert.Equal(14, ensemble.Snr, 2.0);
        Assert.Equal([(0x4001, "First", "News"), (0x4002, "Second", null)], ensemble.Services.OrderBy(s => s.Sid).Select(s => (s.Sid, s.Label, s.Pty)));
        Assert.Equal(-3, _pool.CorrectionOf(Stick));
    }

    [Fact]
    public async Task A_stop_when_the_list_is_complete_loses_nothing()
    {
        await using var tuner = await _pool.TakeForScanAsync(Stick, Ct);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var told = new List<(int Stations, bool Complete)>();
        var result = await new RadioScanner(NullLogger<RadioScanner>.Instance).ScanAsync(tuner, fm: false, dab: true, _ => { }, stop.Token,
            (soFar, complete) =>
            {
                told.Add((soFar.Dab.Sum(e => e.Services.Count), complete));
                if (complete) stop.Cancel();
            });
        Assert.False(result.Cancelled);
        Assert.Equal((2, true), told[^1]);
        Assert.Contains(told, t => t is { Stations: > 0, Complete: false });
        Assert.Equal([("First", false), ("Second", false)], Assert.Single(result.Dab).Services.OrderBy(s => s.Label).Select(s => (s.Label, s.NoSound)));
    }

    [Fact]
    public void Sound_that_never_comes_through_counts_as_none()
    {
        using var station = new DabStation(null);
        var random = new Random(1);
        var piece = new byte[192]; // 24 ms at 64 kbit/s
        for (var n = 0; n < 40; n++)
        {
            Assert.Equal(n < 25 ? null : 0, station.SoundRight);
            random.NextBytes(piece);
            station.Add(plus: true, piece);
        }
    }
}
