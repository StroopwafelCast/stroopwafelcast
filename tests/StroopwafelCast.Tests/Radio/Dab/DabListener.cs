using StroopwafelCast.Tests.Support;
using StroopwafelCast.Core.Radio.Dab;

namespace StroopwafelCast.Tests.Radio.Dab;

/// <summary>A receiver with a <see cref="DabStation"/> for every station it finds, and what they gave.</summary>
internal sealed class DabListener : IDisposable
{
    /// <summary>For tests that hear the sound: without libfaad2 they skip, and in CI they fail.</summary>
    public static void NeedsSound()
    {
        if (DabSound.Problem is null) return;
        Assert.SkipUnless(TestEnvironment.ToolsRequired, "libfaad2 isn't here");
        Assert.Fail("libfaad2 isn't here");
    }

    public DabReceiver Receiver { get; } = new();
    public Dictionary<uint, DabStation> Stations { get; } = [];
    public Dictionary<uint, List<byte>> Sound { get; } = [];

    public void Process(ReadOnlySpan<byte> iq)
    {
        while (!iq.IsEmpty)
        {
            var part = iq[..Math.Min(iq.Length, 65536)];
            iq = iq[part.Length..];
            Receiver.Process(part);
            foreach (var service in Receiver.Multiplex.Services.Values)
            {
                if (Stations.ContainsKey(service.Id)) continue;
                var sound = Sound[service.Id] = [];
                var station = Stations[service.Id] = new DabStation(sound.AddRange);
                Receiver.Listen(service.Id, (_, plus, data) => station.Add(plus, data));
            }
        }
    }

    /// <summary>The share of all stations' access units that were damaged.</summary>
    public double Damaged
    {
        get
        {
            var (good, bad) = (Stations.Values.Sum(s => s.Units.Good), Stations.Values.Sum(s => s.Units.Bad));
            return good + bad == 0 ? 1 : (double)bad / (good + bad);
        }
    }

    /// <summary>The strongest tone (Hz) of a channel in the last half second of a station's sound, and its level (0–1).</summary>
    public (double Hz, double Level) Tone(uint sid, int channel)
    {
        const int size = 16384;
        var samples = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, short>(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(Sound[sid]));
        samples = samples[^(2 * size)..];
        var (re, im) = (new float[size], new float[size]);
        for (var n = 0; n < size; n++) re[n] = samples[2 * n + channel] / 32768f * (float)(0.5 - 0.5 * Math.Cos(2 * Math.PI * n / size));
        new Core.Radio.Dsp.FftPlan(size).Forward(re, im);
        var best = Enumerable.Range(1, size / 2 - 1).MaxBy(k => re[k] * re[k] + im[k] * im[k]);
        return (best * 48000.0 / size, Math.Sqrt(re[best] * re[best] + im[best] * im[best]) / size * 4);
    }

    public void Dispose()
    {
        foreach (var station in Stations.Values) station.Dispose();
    }
}
