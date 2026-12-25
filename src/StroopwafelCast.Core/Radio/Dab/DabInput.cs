using System.Diagnostics;
using System.Threading.Channels;
using StroopwafelCast.Core.LiveTv;

namespace StroopwafelCast.Core.Radio.Dab;

/// <summary>
/// A DAB+ station from the ensemble the stick decodes: its sound to ffmpeg; its DLS text and slideshow (looked at every 2 s) into
/// now playing.
/// </summary>
public sealed class DabInput : IRadioInput
{
    private readonly DabSoundStream _sound;
    private readonly CancellationTokenSource _ended = new();
    private readonly CancellationTokenRegistration _exited;
    private readonly Action _release;
    private readonly Func<string> _report;
    private int _disposed;

    private DabInput(RadioPool.DabWindow window, int sid, DabSoundStream sound, Action release)
    {
        _report = () => window.Decoder.Describe(sid);
        _sound = sound;
        _release = release;
        Summary = $"DAB+ {window.Channel}";
        // The stick is gone, or the station changed to another kind of sound.
        _exited = window.Decoder.Exited.Register(End);
        _ = sound.Data.Completion.ContinueWith(_ => End(), TaskScheduler.Default);
    }

    /// <summary>The reason first: whoever waits for <see cref="Ended"/> reads it at once.</summary>
    private void End()
    {
        EndReason ??= "the radio tuner stopped";
        _ended.Cancel();
    }

    public IReadOnlyList<string> InputArgs => _sound.InputArgs;
    public ChannelReader<byte[]> Data => _sound.Data;
    public string Summary { get; }
    public CancellationToken Ended => _ended.Token;
    public string? EndReason { get; private set; }
    public string? Report => _report();

    /// <summary>Opens the station's sound; throws <see cref="StationUnavailableException"/> when none comes in time (weak signal).</summary>
    /// <param name="learnCorrection">Gets the frequency correction the decoder needs (the stick's clock error, for its next tunes).</param>
    public static async Task<DabInput> OpenAsync(RadioPool.DabWindow window, int sid, NowPlaying now, TimeProvider time, TimeSpan timeout,
        Action release, Action<double>? learnCorrection, CancellationToken ct)
    {
        DabSoundStream? sound = null;
        try
        {
            var clock = Stopwatch.StartNew();
            while ((sound = window.Decoder.Listen(sid)) is null)
            {
                if (window.Decoder.Exited.IsCancellationRequested) throw new StationUnavailableException("The radio tuner stopped.");
                if (clock.Elapsed > timeout) throw NoSound();
                await Task.Delay(50, ct);
            }
            // The first of it must come before it counts as playing.
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(timeout - clock.Elapsed > TimeSpan.FromSeconds(3) ? timeout - clock.Elapsed : TimeSpan.FromSeconds(3));
            try
            {
                if (!await sound.Data.WaitToReadAsync(limit.Token)) throw new StationUnavailableException("The radio tuner stopped.");
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw NoSound();
            }
        }
        catch
        {
            sound?.Dispose();
            release();
            throw;
        }
        var input = new DabInput(window, sid, sound, release);
        _ = input.WatchAsync(window, sid, now, time, learnCorrection);
        return input;

        StationUnavailableException NoSound() => new($"No sound from DAB+ {window.Channel} (a weak signal?).", window.Decoder.Describe(sid));
    }

    private async Task WatchAsync(RadioPool.DabWindow window, int sid, NowPlaying now, TimeProvider time, Action<double>? learnCorrection)
    {
        var ct = _ended.Token;
        var slides = 0;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                if (window.Decoder.Ensemble is { } ensemble)
                {
                    var at = time.GetUtcNow().UtcDateTime;
                    if (ensemble.CorrectionHz is { } hz) learnCorrection?.Invoke(hz);
                    now.SetSignal(SignalBars.Dab(ensemble.Snr), at);
                    if (ensemble.Services.FirstOrDefault(s => s.Sid == sid) is { } service)
                    {
                        now.Add(service.Dls, at + _sound.Behind); // the stream dates its sound from when it was asked for
                        if (service.Slides != slides && window.Decoder.Slide(sid) is { } picture)
                        {
                            slides = service.Slides;
                            now.SetSlide(picture.Bytes, picture.ContentType, at);
                        }
                    }
                }
                await Task.Delay(2000, ct);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1) return;
        EndReason ??= "stopped";
        _exited.Dispose();
        _sound.Dispose();
        await _ended.CancelAsync();
        _release();
    }
}
