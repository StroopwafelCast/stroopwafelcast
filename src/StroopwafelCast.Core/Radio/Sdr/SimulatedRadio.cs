using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using StroopwafelCast.Core.Radio.Dab;
using StroopwafelCast.Core.Radio.Fm;
using Microsoft.Extensions.Logging;

namespace StroopwafelCast.Core.Radio.Sdr;

/// <summary>
/// A simulated radio setup (<c>StroopwafelCast:Radio:Tuners:Simulate</c>, JSON) for tests, the e2e and development: sticks; FM
/// stations (frequency, PI, name, RadioText, a tone) sent as real I/Q through <see cref="FmModulator"/>, so the real
/// demodulator and RDS run; DAB+ ensembles (channel, label, SNR, services with a tone, DLS and a slide) sent through
/// <see cref="DabTransmitter"/>, so the real decoder runs too.
/// </summary>
public sealed class SimulatedRadioSetup
{
    public List<Device> Devices { get; set; } = [];
    public List<FmStation> Fm { get; set; } = [];
    public List<Ensemble> Dab { get; set; } = [];

    /// <summary>File paths in the setup are relative to its folder.</summary>
    public string Folder { get; set; } = "";

    public sealed class Device
    {
        public string Key { get; set; } = "";
        public string Name { get; set; } = "";
        public bool Usb3 { get; set; }

        /// <summary>How far its clock is off (the user's stick: 3.1 ppm): DAB+ ensembles are that much off frequency.</summary>
        public double Ppm { get; set; }
    }

    public sealed class FmStation
    {
        public double FrequencyMhz { get; set; }
        public string Pi { get; set; } = "";
        public string Name { get; set; } = "";
        public string? Text { get; set; }
        public double ToneHz { get; set; } = 440;
        public int Pty { get; set; } = 10;
    }

    public sealed class Ensemble
    {
        public string Channel { get; set; } = "";
        public string Label { get; set; } = "";
        public double Snr { get; set; } = 12;
        public List<Service> Services { get; set; } = [];
    }

    public sealed class Service
    {
        public string Sid { get; set; } = "";
        public string Label { get; set; } = "";
        public string? Dls { get; set; }
        public string? Pty { get; set; }
        public double ToneHz { get; set; } = 440;
        public string? Slide { get; set; }
        public int Bitrate { get; set; } = 64;
    }

    public static SimulatedRadioSetup Load(string path)
    {
        var setup = JsonSerializer.Deserialize<SimulatedRadioSetup>(File.ReadAllText(path), new JsonSerializerOptions(JsonSerializerDefaults.Web))
                    ?? throw new InvalidOperationException("Empty radio simulator setup.");
        setup.Folder = Path.GetDirectoryName(Path.GetFullPath(path))!;
        return setup;
    }

    public string PathOf(string file) => Path.IsPathRooted(file) ? file : Path.Combine(Folder, file);

    public static int Hex(string value) => int.Parse(value.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? value[2..] : value,
        NumberStyles.HexNumber, CultureInfo.InvariantCulture);
}

public sealed class SimulatedRadioBackend(SimulatedRadioSetup setup, ILoggerFactory loggers) : IRadioBackend
{
    private readonly HashSet<string> _unplugged = [];
    private readonly ConcurrentDictionary<long, (float[] I, float[] Q)> _basebands = new();

    public bool Simulated => true;
    public string? Problem => null;
    public SimulatedRadioSetup Setup => setup;

    /// <summary>Test hook: the corrections set on the sticks, in order.</summary>
    public List<int> Corrections { get; } = [];

    public IReadOnlyList<RadioDevice> Discover()
    {
        lock (_unplugged) return setup.Devices.Where(d => !_unplugged.Contains(d.Key)).Select(d => new RadioDevice(d.Key, d.Name, d.Usb3)).ToList();
    }

    public IIqSource Open(RadioDevice device)
    {
        lock (_unplugged)
            if (!setup.Devices.Any(d => d.Key == device.Key) || _unplugged.Contains(device.Key))
                throw new RadioTunerException("The radio tuner isn't connected.");
        return new SimulatedIqSource(this, device, loggers.CreateLogger<SimulatedIqSource>());
    }

    /// <summary>Test hook: the stick is pulled out (open sources stop delivering).</summary>
    public event Action<string>? Unplugged;

    public void Unplug(string key)
    {
        lock (_unplugged) _unplugged.Add(key);
        Unplugged?.Invoke(key);
    }

    public void Replug(string key)
    {
        lock (_unplugged) _unplugged.Remove(key);
    }

    /// <summary>A station's 240 kHz baseband (4 s, looped): its tone in both channels, its RDS.</summary>
    internal (float[] I, float[] Q) Baseband(SimulatedRadioSetup.FmStation station) =>
        _basebands.GetOrAdd((long)(station.FrequencyMhz * 1e6), _ =>
        {
            var rds = new RdsEncoder(SimulatedRadioSetup.Hex(station.Pi), station.Name, station.Pty);
            if (station.Text is { } text) rds.SetText(text);
            var rendered = FmWindow.Render(0, rds, 4, k =>
            {
                var v = (float)(0.4 * Math.Sin(2 * Math.PI * station.ToneHz * k / FmReceiver.MpxRate));
                return (v, v);
            });
            return (rendered.I, rendered.Q);
        });
}

/// <summary>A simulated open stick: generates its window's I/Q in real time on a thread.</summary>
public sealed class SimulatedIqSource : IIqSource
{
    private readonly SimulatedRadioBackend _backend;
    private readonly IqFanout _fanout;
    private readonly CancellationTokenSource _lost = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly Lock _gate = new();
    private FmWindow? _fm;
    private DabAir? _dab;
    private readonly Random _noise = new(7);

    private readonly double _error; // of its clock, in ppm
    private int _ppm;

    public SimulatedIqSource(SimulatedRadioBackend backend, RadioDevice device, ILogger logger)
    {
        _backend = backend;
        _error = backend.Setup.Devices.FirstOrDefault(d => d.Key == device.Key)?.Ppm ?? 0;
        _fanout = new IqFanout(logger);
        Name = device.Name;
        backend.Unplugged += key =>
        {
            if (key == device.Key) _lost.Cancel();
        };
        new Thread(Run) { IsBackground = true, Name = "simulated radio" }.Start();
    }

    public string Name { get; }
    public long CenterHz { get; private set; }
    public int SampleRate { get; private set; } = RadioPool.FmRate;
    public int TunerType => 5;
    public IReadOnlyList<int> Gains { get; } = [0, 9, 14, 27, 37, 77, 87, 125, 144, 157, 166, 197, 207, 229, 254, 280, 297, 328, 338, 364, 372, 386, 402, 421, 434, 439, 445, 480, 496];
    public CancellationToken Lost => _lost.Token;

    public void Tune(long centerHz, int sampleRate)
    {
        lock (_gate)
        {
            CenterHz = centerHz;
            SampleRate = sampleRate;
            _fm = null;
            _dab = null;
            if (centerHz < DabChannels.All[0].Hz - 1_000_000 && sampleRate % FmReceiver.MpxRate == 0)
            {
                var window = new FmWindow(sampleRate);
                foreach (var station in _backend.Setup.Fm)
                {
                    var offset = station.FrequencyMhz * 1e6 - centerHz;
                    if (Math.Abs(offset) > sampleRate * 0.45) continue;
                    var (i, q) = _backend.Baseband(station);
                    window.Stations.Add(new FmWindow.Station(i, q, offset));
                }
                _fm = window;
            }
            else
            {
                var ensemble = _backend.Setup.Dab.FirstOrDefault(e => Math.Abs(DabChannels.Frequency(e.Channel) - centerHz) < 100_000);
                if (ensemble is null) return;
                // Its SNR is over the noise in all of the stick's 2.048 MHz, the transmitter's in the signal's own 1.536 MHz.
                _dab = new DabAir(new DabTransmitter(0x8001, ensemble.Label, ensemble.Services.Select(Station)))
                {
                    SnrDb = ensemble.Snr + 10 * Math.Log10((double)DabMode.Useful / DabMode.Carriers),
                };
                SetOffset();
            }
        }
    }

    private DabTestStation Station(SimulatedRadioSetup.Service service) => new()
    {
        Sid = (uint)SimulatedRadioSetup.Hex(service.Sid), Label = service.Label, Bitrate = service.Bitrate, Tones = (service.ToneHz, service.ToneHz),
        ProgrammeType = DabMultiplex.ProgrammeTypeOf(service.Pty), Text = service.Dls,
        Slide = service.Slide is { } file ? (File.ReadAllBytes(_backend.Setup.PathOf(file)), file.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ? "image/png" : "image/jpeg") : null,
    };

    /// <summary>What's left of the clock's error after the correction, in the frequency and the sample rate (the antenna meter's is another).</summary>
    private void SetOffset()
    {
        if (_dab is not { } dab) return;
        var ratio = (double)DabMode.SampleRate / SampleRate;
        dab.OffsetHz = (_error + _ppm) * CenterHz / 1e6 * ratio;
        dab.ClockPpm = _error + _ppm + (ratio - 1) * 1e6;
    }

    public void SetGain(int? tenthsDb)
    {
    }

    public void SetFrequencyCorrection(int ppm)
    {
        lock (_gate)
        {
            _ppm = ppm;
            SetOffset();
            lock (_backend.Corrections) _backend.Corrections.Add(ppm);
        }
    }

    public IDisposable Subscribe(Action<byte[]> onSamples, string name) => _fanout.Subscribe(onSamples, name);

    private void Run()
    {
        var clock = Stopwatch.StartNew();
        long sent = 0;
        while (!_stop.IsCancellationRequested && !_lost.IsCancellationRequested)
        {
            int rate;
            lock (_gate) rate = SampleRate;
            var due = (long)(clock.Elapsed.TotalSeconds * rate);
            if (sent > due)
            {
                Thread.Sleep(10);
                continue;
            }
            if (_fanout.Count == 0)
            {
                sent += 65536; // nobody listens: nothing to make
                continue;
            }
            var buffer = new byte[2 * 65536];
            lock (_gate)
            {
                if (_fm is { } fm) fm.Fill(buffer);
                else if (_dab is { } dab) buffer = dab.Take(buffer.Length / 2);
                else Noise(buffer);
            }
            sent += buffer.Length / 2;
            _fanout.Publish(buffer);
        }
    }

    private void Noise(byte[] buffer)
    {
        for (var k = 0; k < buffer.Length; k++) buffer[k] = (byte)(127.5 + (_noise.NextDouble() - 0.5) * 6);
    }

    public void Dispose()
    {
        _stop.Cancel();
        _fanout.CompleteAll();
    }
}
