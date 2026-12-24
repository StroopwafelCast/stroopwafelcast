using System.Runtime.InteropServices;
using StroopwafelCast.Core.Radio.Dsp;

namespace StroopwafelCast.Core.Radio.Dab;

/// <summary>
/// The sound of a DAB+ station: its access units decoded to 16-bit stereo at 48 kHz, whatever the station sends (some send 32 kHz or
/// mono, and a station can change). For a damaged unit the last good one sounds again, softer each time, then silence: there is
/// always as much sound as there should be. After one, <see cref="HighToneGuard"/> keeps the high tones in check.
/// </summary>
public sealed class DabSound : IDisposable
{
    public const int Rate = 48000;

    /// <summary>Why DAB+ can't be decoded here, or null.</summary>
    public static string? Problem => LibFaad.Available ? null
        : OperatingSystem.IsWindows() ? "DAB+ doesn't work with StroopwafelCast on Windows yet."
        : "DAB+ needs libfaad2 on the server.";

    private const int Fade = 480; // samples of 10 ms
    private const int Repeats = 3; // lost units in a row that the last good one stands in for

    private nint _decoder;
    private DabSoundFormat? _format;
    private short[] _unit = []; // the unit's samples, stereo, at its own rate
    private byte[] _last = []; // the last good unit
    private int _lastLength;
    private int _lost; // damaged units since then
    private HighToneGuard? _guard; // with SBR
    private readonly UpThreeHalves _left = new(), _right = new();
    private float[] _in = [], _out = [];

    /// <summary>Adds an access unit's sound to <paramref name="pcm"/> (little endian); an empty one was damaged.</summary>
    public void Decode(DabSoundFormat format, ReadOnlySpan<byte> unit, List<byte> pcm)
    {
        if (format != _format) Start(format);
        var length = 2 * format.Samples;
        if (_unit.Length != length) _unit = new short[length];
        if (!unit.IsEmpty && DecodeUnit(unit))
        {
            if (_last.Length < unit.Length) _last = new byte[unit.Length];
            unit.CopyTo(_last);
            var level = Level(_lost);
            _lastLength = unit.Length;
            Ramp(level, 1, Fade);
            _lost = 0;
        }
        else
        {
            // The unit before it once more: the decoder joins it to what came before and after, so one lost unit is hard to hear.
            _lost++;
            if (_lastLength > 0 && _lost <= Repeats && DecodeUnit(_last.AsSpan(0, _lastLength))) Ramp(Level(_lost - 1), Level(_lost), format.Samples);
            else _unit.AsSpan().Clear();
        }
        _guard?.Process(_unit, _lost > 0 && _lastLength > 0);
        Write(format, pcm);
    }

    /// <summary>How loud it still is after so many lost units: 1, then softer, then nothing.</summary>
    private float Level(int lost) => _lastLength == 0 && lost > 0 ? 0 : 1 - (float)Math.Min(lost, Repeats) / Repeats;

    /// <summary>From one loudness to another over the unit's first <paramref name="samples"/>.</summary>
    private void Ramp(float from, float to, int samples)
    {
        if (from == to) return;
        for (var n = 0; n < samples; n++)
        {
            var level = from + (to - from) * n / samples;
            _unit[2 * n] = (short)(_unit[2 * n] * level);
            _unit[2 * n + 1] = (short)(_unit[2 * n + 1] * level);
        }
    }

    private void Start(DabSoundFormat format)
    {
        Close();
        _format = format;
        (_lastLength, _lost) = (0, 0);
        _guard = format.Sbr ? new HighToneGuard(format) : null;
        if (!LibFaad.Available) return;
        // AAC-LC with 960 samples a frame at the core's rate; then that there's SBR (at the full rate) and parametric stereo.
        ReadOnlySpan<int> rates = [96000, 88200, 64000, 48000, 44100, 32000, 24000, 22050, 16000];
        var core = rates.IndexOf(format.Sbr ? format.Rate / 2 : format.Rate);
        Span<byte> config = stackalloc byte[7];
        config[0] = (byte)(2 << 3 | core >> 1);
        config[1] = (byte)((core & 1) << 7 | (format.Stereo ? 2 : 1) << 3 | 0b100);
        var length = 2;
        if (format.Sbr)
        {
            config[2] = 0x56;
            config[3] = 0xE5;
            config[4] = (byte)(0x80 | rates.IndexOf(format.Rate) << 3);
            length = 5;
            if (format.ParametricStereo)
            {
                config[4] |= 0x05;
                config[5] = 0x48;
                config[6] = 0x80;
                length = 7;
            }
        }
        _decoder = LibFaad.Open();
        if (_decoder == 0) return;
        unsafe
        {
            fixed (byte* start = config)
                if (LibFaad.Init2(_decoder, start, new CULong((uint)length), out _, out _) < 0) Close();
        }
    }

    private unsafe bool DecodeUnit(ReadOnlySpan<byte> unit)
    {
        if (_decoder == 0) return false;
        fixed (byte* start = unit)
        {
            var samples = LibFaad.Decode(_decoder, out var info, start, new CULong((uint)unit.Length));
            if (samples is null || info.Error != 0 || info.Channels is not (1 or 2)) return false;
            var count = (int)info.Samples.Value / info.Channels;
            if (count == 0) return false; // its first frame only fills it
            // What it gives fits what the format says, but that isn't ours to trust.
            count = Math.Min(count, _unit.Length / 2);
            if (info.Channels == 2) new ReadOnlySpan<short>(samples, 2 * count).CopyTo(_unit);
            else
                for (var n = 0; n < count; n++) _unit[2 * n] = _unit[2 * n + 1] = samples[n];
            _unit.AsSpan(2 * count).Clear();
            return true;
        }
    }

    private void Write(DabSoundFormat format, List<byte> pcm)
    {
        if (format.Rate == Rate)
        {
            pcm.AddRange(MemoryMarshal.AsBytes(_unit.AsSpan()));
            return;
        }
        var n = format.Samples;
        if (_in.Length < n) _in = new float[n];
        if (_out.Length < 3 * n) _out = new float[3 * n];
        var count = 3 * n / 2;
        for (var k = 0; k < n; k++) _in[k] = _unit[2 * k];
        _left.Process(_in.AsSpan(0, n), _out);
        for (var k = 0; k < n; k++) _in[k] = _unit[2 * k + 1];
        _right.Process(_in.AsSpan(0, n), _out.AsSpan(count));
        var at = pcm.Count;
        CollectionsMarshal.SetCount(pcm, at + 4 * count);
        var samples = MemoryMarshal.Cast<byte, short>(CollectionsMarshal.AsSpan(pcm)[at..]);
        for (var k = 0; k < count; k++)
        {
            samples[2 * k] = (short)Math.Clamp(MathF.Round(_out[k]), short.MinValue, short.MaxValue);
            samples[2 * k + 1] = (short)Math.Clamp(MathF.Round(_out[count + k]), short.MinValue, short.MaxValue);
        }
    }

    private void Close()
    {
        if (_decoder != 0) LibFaad.Close(_decoder);
        _decoder = 0;
    }

    public void Dispose() => Close();
}
