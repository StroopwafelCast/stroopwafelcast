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
/// demodulator and RDS run; DAB+ ensembles (channel, label, SNR, services with an MP3, DLS and a slide) that answer the
/// null-symbol check and are "decoded" by <see cref="SimulatedDabDecoders"/>.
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

        /// <summary>How far its clock is off (the user's stick: 3.1 ppm); the DAB+ decoder reports it as its frequency correction.</summary>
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
        public string? Mp3 { get; set; }
        public string? Slide { get; set; }
        public int Bitrate { get; set; } = 128;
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

    /// <summary>The stick on DAB+ now: its clock error and the correction set on it.</summary>
    private (double Error, int Applied)? _dab;

    internal void OnDab(RadioDevice device, int applied) =>
        _dab = (setup.Devices.FirstOrDefault(d => d.Key == device.Key)?.Ppm ?? 0, applied);

    /// <summary>What welle-cli would correct on an ensemble: what's left of the stick's error after its correction.</summary>
    public double? DabCorrectionHz(long frequencyHz) => _dab is { } d ? (d.Error + d.Applied) * frequencyHz / 1e6 : null;

    /// <summary>Test hook: the corrections set on the sticks, in order.</summary>
    public List<int> Corrections { get; } = [];

    public IReadOnlyList<RadioDevice> Discover()
    {
        lock (_unplugged) return setup.Devices.Where(d => !_unplugged.Contains(d.Key)).Select(d => new RadioDevice(d.Key, d.Name)).ToList();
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
    private bool _dab;
    private double _dabNull; // the noise level in the null symbol, from the ensemble's SNR
    private readonly Random _noise = new(7);

    private readonly RadioDevice _device;
    private int _ppm;

    public SimulatedIqSource(SimulatedRadioBackend backend, RadioDevice device, ILogger logger)
    {
        _backend = backend;
        _device = device;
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
            _dab = false;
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
                _dab = ensemble is not null;
                if (ensemble is not null)
                {
                    _dabNull = DabLevel / Math.Sqrt(Math.Pow(10, ensemble.Snr / 10) + 1);
                    _backend.OnDab(_device, _ppm);
                }
            }
        }
    }

    public void SetGain(int? tenthsDb)
    {
    }

    public void SetFrequencyCorrection(int ppm)
    {
        lock (_gate)
        {
            _ppm = ppm;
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
                else Noise(buffer, _dab);
            }
            sent += buffer.Length / 2;
            _fanout.Publish(buffer);
        }
    }

    private const double DabLevel = 40;
    private long _dabPosition;

    /// <summary>Noise; on a DAB ensemble's frequency, stronger noise that drops for 1.3 ms every 96 ms (the null symbol), by its SNR.</summary>
    private void Noise(byte[] buffer, bool dab)
    {
        var frame = (long)(0.096 * SampleRate);
        var gap = (long)(0.0013 * SampleRate);
        for (var k = 0; k < buffer.Length / 2; k++, _dabPosition++)
        {
            var level = !dab ? 3 : _dabPosition % frame >= gap ? DabLevel : _dabNull;
            buffer[2 * k] = (byte)Math.Clamp(127.5 + (_noise.NextDouble() - 0.5) * 2 * level, 0, 255);
            buffer[2 * k + 1] = (byte)Math.Clamp(127.5 + (_noise.NextDouble() - 0.5) * 2 * level, 0, 255);
        }
    }

    public void Dispose()
    {
        _stop.Cancel();
        _fanout.CompleteAll();
    }
}

/// <summary>Simulated DAB+ decoding for the simulator's ensembles: the service list, an MP3 per service, DLS, slides.</summary>
public sealed class SimulatedDabDecoders(SimulatedRadioBackend backend) : IDabDecoders
{
    public string? Problem => null;

    public Task<IDabDecoder> StartAsync(string channel, int rtlTcpPort, bool everyService, CancellationToken ct) =>
        Task.FromResult<IDabDecoder>(new SimulatedDabDecoder(backend, backend.Setup.Dab.FirstOrDefault(e => e.Channel == channel)));
}

public sealed class SimulatedDabDecoder(SimulatedRadioBackend backend, SimulatedRadioSetup.Ensemble? ensemble) : IDabDecoder
{
    private readonly SimulatedRadioSetup setup = backend.Setup;
    private readonly CancellationTokenSource _exited = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();

    public string AudioFormat => "mp3";
    public CancellationToken Exited => _exited.Token;

    public Task<DabEnsemble?> EnsembleAsync(CancellationToken ct)
    {
        // Like welle-cli: nothing for a second (sync), then the ensemble.
        if (ensemble is null || _clock.Elapsed < TimeSpan.FromSeconds(1)) return Task.FromResult<DabEnsemble?>(null);
        return Task.FromResult<DabEnsemble?>(new DabEnsemble(0x8001, ensemble.Label, ensemble.Snr,
            ensemble.Services.Select(s => new DabService(SimulatedRadioSetup.Hex(s.Sid), s.Label, true, s.Dls, s.Slide is null ? 0 : 1, s.Bitrate, s.Pty)).ToList(),
            backend.DabCorrectionHz(DabChannels.Frequency(ensemble.Channel))));
    }

    public Task<Stream?> AudioAsync(int sid, CancellationToken ct)
    {
        var service = ensemble?.Services.FirstOrDefault(s => SimulatedRadioSetup.Hex(s.Sid) == sid);
        if (service?.Mp3 is not { } file) return Task.FromResult<Stream?>(null);
        return Task.FromResult<Stream?>(new PacedLoop(File.ReadAllBytes(setup.PathOf(file)), service.Bitrate * 1000 / 8));
    }

    public Task<(byte[] Bytes, string ContentType)?> SlideAsync(int sid, CancellationToken ct)
    {
        var service = ensemble?.Services.FirstOrDefault(s => SimulatedRadioSetup.Hex(s.Sid) == sid);
        if (service?.Slide is not { } file) return Task.FromResult<(byte[], string)?>(null);
        return Task.FromResult<(byte[], string)?>((File.ReadAllBytes(setup.PathOf(file)), "image/png"));
    }

    public ValueTask DisposeAsync()
    {
        _exited.Cancel();
        return ValueTask.CompletedTask;
    }

    /// <summary>A file read in a loop at a given byte rate (after a 2 s burst), like a live stream.</summary>
    private sealed class PacedLoop(byte[] data, int bytesPerSecond) : Stream
    {
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private long _sent;
        private int _position;

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            while (true)
            {
                var due = bytesPerSecond * 2 + (long)(_clock.Elapsed.TotalSeconds * bytesPerSecond) - _sent;
                if (due > 0)
                {
                    var n = (int)Math.Min(Math.Min(due, buffer.Length), data.Length - _position);
                    data.AsSpan(_position, n).CopyTo(buffer.Span);
                    _position = (_position + n) % data.Length;
                    _sent += n;
                    return n;
                }
                await Task.Delay(50, ct);
            }
        }

        public override int Read(byte[] buffer, int offset, int count) => ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
