using StroopwafelCast.Core.Radio.Dsp;
using Microsoft.Extensions.Logging;

namespace StroopwafelCast.Core.Radio.Sdr;

/// <summary>
/// A radio device behind a server that has its own sample rates, formats and gains. Its samples become ours here, and
/// the gain follows the signal. A server's own class only says how to send the settings and when they took effect.
/// </summary>
public abstract class ConvertedIqSource : IIqSource
{
    /// <summary>The bandwidth that a DAB+ ensemble needs.</summary>
    public const int DabBandwidth = 1_536_000;

    /// <summary>The least that FM needs: a station next to the centre, on one side of the DC spike.</summary>
    public const int FmBandwidth = 500_000;

    // Between two looks at the level: the last step is in the samples by then.
    private const double LookSeconds = 0.05, WaitSeconds = 0.1;

    private readonly Lock _gate = new();
    private readonly IqFanout _fanout;
    private readonly CancellationTokenSource _lost = new();
    private readonly GainControl _gain;
    private readonly bool _fixedFm;
    private IqConverter? _converter;
    private IqFormat _format;
    private int _deviceRate;
    private int _ppm;
    private bool? _fm; // which of the two gains; not set yet
    private bool _here; // the samples that come in are of the current frequency
    private long _skip; // samples
    private double _power;
    private long _measured, _wait;
    private long _warnedAt = -60_000;

    /// <param name="fixedFm">On FM the gain stays where it starts, unless the signal clips.</param>
    protected ConvertedIqSource(string name, GainControl gain, bool fixedFm, ILogger logger)
    {
        (Name, _gain, _fixedFm, Logger) = (name, gain, fixedFm, logger);
        _fanout = new IqFanout(logger);
    }

    protected ILogger Logger { get; }
    protected CancellationTokenSource Stop { get; } = new();

    public string Name { get; }
    public long CenterHz { get; private set; }
    public int SampleRate { get; private set; }
    public int TunerType => 0;
    public IReadOnlyList<int> Gains => [];
    public CancellationToken Lost => _lost.Token;
    public double FmReach => Math.Min(RadioPool.FmReach, BandwidthFor(RadioPool.FmRate) / 2.0 - 100_000);
    public bool CanDab => BandwidthFor(RadioPool.DabRate) >= DabBandwidth;
    public double LevelDb { get { lock (_gate) return (_converter?.GainDb ?? 0) + GainDb(_gain.Step); } }

    /// <summary>The bandwidth without the slopes of its filters, at the device's rate for one of ours.</summary>
    protected abstract int BandwidthFor(int sampleRate);

    /// <summary>
    /// Sends a frequency and the settings for one of our sample rates. Returns the rate that the samples come in. Call
    /// <see cref="Arrived"/> when they do.
    /// </summary>
    protected abstract int Send(long hz, int sampleRate, int? gain);

    /// <summary>Sends a step of the gain, or null for the device's own automatic gain (<see cref="HasAutomaticGain"/>).</summary>
    protected abstract void SendGain(int? gain);

    protected virtual bool HasAutomaticGain => false;

    /// <summary>What a step of the gain is in dB, when the device says so.</summary>
    protected virtual double GainDb(int step) => 0;

    public void Tune(long centerHz, int sampleRate)
    {
        lock (_gate)
        {
            if (centerHz == CenterHz && sampleRate == SampleRate) return;
            (CenterHz, SampleRate) = (centerHz, sampleRate);
            Retune();
        }
    }

    /// <summary>Automatic: the device's own gain or ours. A number is for FM, where it says no more than that.</summary>
    public void SetGain(int? tenthsDb)
    {
        lock (_gate)
        {
            var fm = tenthsDb is not null;
            if (_fm == fm) return;
            _fm = fm;
            _gain.Up = !fm || !_fixedFm;
            var other = fm && _fixedFm && _gain.Restart();
            if (CenterHz != 0 && (other || HasAutomaticGain)) ChangeGain();
        }
    }

    private bool Automatic => HasAutomaticGain && _fm != true;

    /// <summary>These servers don't correct a frequency themselves, so we ask for one that is as much off.</summary>
    public void SetFrequencyCorrection(int ppm)
    {
        lock (_gate)
        {
            if (ppm == _ppm) return;
            _ppm = ppm;
            if (CenterHz != 0) Retune();
        }
    }

    public IDisposable Subscribe(Action<byte[]> onSamples, string name) => _fanout.Subscribe(onSamples, name);

    private void Retune()
    {
        (_here, _converter) = (false, null);
        _deviceRate = Send(CenterHz - (long)Math.Round(CenterHz * (_ppm / 1e6)), SampleRate, Automatic ? null : _gain.Step);
        (_power, _measured, _wait) = (0, 0, 0);
    }

    private void ChangeGain()
    {
        SendGain(Automatic ? null : _gain.Step);
        (_power, _measured, _wait) = (0, 0, (long)(WaitSeconds * _deviceRate));
    }

    /// <summary>The samples from here on are of the last <see cref="Send"/>, after <paramref name="skip"/> more of them.</summary>
    protected void Arrived(long skip)
    {
        lock (_gate) (_here, _skip) = (true, skip);
    }

    /// <summary>Samples from the device; <paramref name="scale"/> is what makes their full range 1.</summary>
    protected void Receive(ReadOnlySpan<byte> raw, IqFormat format, double scale = 1)
    {
        lock (_gate)
        {
            if (!_here || _deviceRate == 0) return;
            var count = raw.Length / IqConverter.BytesOf(format);
            if (_skip > 0)
            {
                _skip -= count;
                return;
            }
            if (_converter is null || format != _format) (_converter, _format) = (new IqConverter(format, _deviceRate, SampleRate), format);
            // Handed out under the lock: after Tune returns, nothing of the old frequency comes out any more.
            var iq = _converter.Process(raw);
            if (iq.Length > 0) _fanout.Publish(iq);
            if (!Automatic) Follow(count, _converter.InputPower * scale * scale);
        }
    }

    private void Follow(int count, double power)
    {
        if (_wait > 0)
        {
            _wait -= count;
            return;
        }
        _power += power * count;
        _measured += count;
        if (_measured < LookSeconds * _deviceRate) return;
        var rms = Math.Sqrt(_power / _measured);
        (_power, _measured) = (0, 0);
        if (!_gain.Update(rms)) return;
        Logger.LogDebug("Radio: {Device} to gain {Gain}, the signal was at {Level:0.000}", Name, _gain.Step, rms);
        ChangeGain();
    }

    /// <summary>Samples got lost on the way: says so in the log, once a minute at most.</summary>
    protected void Missing()
    {
        if (Environment.TickCount64 - _warnedAt < 60_000) return;
        _warnedAt = Environment.TickCount64;
        Logger.LogWarning("Radio: samples of {Device} are missing: the network or the device is too slow", Name);
    }

    /// <summary>The device or its server is gone.</summary>
    protected void Gone()
    {
        if (Stop.IsCancellationRequested) return;
        Logger.LogWarning("Radio: {Device} stopped sending", Name);
        _lost.Cancel();
    }

    protected abstract void Close();

    public void Dispose()
    {
        lock (_gate)
        {
            if (Stop.IsCancellationRequested) return;
            Stop.Cancel();
        }
        Close();
        _fanout.CompleteAll();
        GC.SuppressFinalize(this);
    }
}
