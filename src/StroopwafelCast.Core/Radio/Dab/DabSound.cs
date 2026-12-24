using System.Runtime.InteropServices;
using StroopwafelCast.Core.Radio.Dsp;

namespace StroopwafelCast.Core.Radio.Dab;

/// <summary>
/// The sound of a DAB+ station: its access units decoded to 16-bit stereo at 48 kHz, whatever the station sends (some send 32 kHz or
/// mono, and a station can change). A damaged unit gives as much sound as it should have: a short fade, then silence.
/// </summary>
public sealed class DabSound : IDisposable
{
    public const int Rate = 48000;

    /// <summary>Why DAB+ can't be decoded here, or null.</summary>
    public static string? Problem => LibFaad.Available ? null
        : OperatingSystem.IsWindows() ? "DAB+ doesn't work with StroopwafelCast on Windows yet."
        : "DAB+ needs libfaad2 on the server.";

    private const int Fade = 480; // samples of 10 ms

    private nint _decoder;
    private DabSoundFormat? _format;
    private short[] _unit = []; // the unit's samples, stereo, at its own rate
    private short[] _before = [];
    private bool _gap = true; // the last unit was damaged (or there was none)
    private readonly UpThreeHalves _left = new(), _right = new();
    private float[] _in = [], _out = [];

    /// <summary>Adds an access unit's sound to <paramref name="pcm"/> (little endian); an empty one was damaged.</summary>
    public void Decode(DabSoundFormat format, ReadOnlySpan<byte> unit, List<byte> pcm)
    {
        if (format != _format) Start(format);
        var length = 2 * format.Samples;
        (_before, _unit) = (_unit, _before);
        if (_unit.Length != length) _unit = new short[length];
        if (_before.Length != length) _before = new short[length];
        if (!unit.IsEmpty && DecodeUnit(unit))
        {
            if (_gap)
                for (var n = 0; n < Fade; n++)
                {
                    _unit[2 * n] = (short)(_unit[2 * n] * n / Fade);
                    _unit[2 * n + 1] = (short)(_unit[2 * n + 1] * n / Fade);
                }
            _gap = false;
        }
        else
        {
            // Backwards from the last sample, so there's no click, and quickly softer.
            _unit.AsSpan().Clear();
            if (!_gap)
                for (var n = 0; n < Fade; n++)
                {
                    var from = format.Samples - 1 - n;
                    _unit[2 * n] = (short)(_before[2 * from] * (Fade - n) / Fade);
                    _unit[2 * n + 1] = (short)(_before[2 * from + 1] * (Fade - n) / Fade);
                }
            _gap = true;
        }
        Write(format, pcm);
    }

    private void Start(DabSoundFormat format)
    {
        Close();
        _format = format;
        _gap = true;
        _before = [];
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
