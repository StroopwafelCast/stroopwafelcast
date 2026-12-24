using System.Diagnostics;
using System.Threading.Channels;
using StroopwafelCast.Core.LiveTv;

namespace StroopwafelCast.Core.Radio.Dab;

/// <summary>
/// A DAB+ station from the ensemble the stick decodes: its sound from the decoder to ffmpeg; its DLS text and slideshow
/// (polled every 2 s) into now playing.
/// </summary>
public sealed class DabInput : IRadioInput
{
    private readonly Channel<byte[]> _data = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(256) { SingleReader = true, FullMode = BoundedChannelFullMode.DropWrite });
    private readonly CancellationTokenSource _ended;
    private readonly Action _release;
    private int _disposed;

    private DabInput(RadioPool.DabWindow window, Action release)
    {
        _release = release;
        _ended = CancellationTokenSource.CreateLinkedTokenSource(window.Decoder.Exited);
        _ended.Token.Register(() => _data.Writer.TryComplete());
        Summary = $"DAB+ {window.Channel}";
    }

    public IReadOnlyList<string> InputArgs { get; private set; } = [];
    public ChannelReader<byte[]> Data => _data.Reader;
    public string Summary { get; }
    public CancellationToken Ended => _ended.Token;
    public string? EndReason { get; private set; }

    /// <summary>Opens the station's sound; throws <see cref="StationUnavailableException"/> when none comes in time (weak signal).</summary>
    /// <param name="learnCorrection">Gets the decoder's settled frequency correction (the stick's clock error, for its next tunes).</param>
    public static async Task<DabInput> OpenAsync(RadioPool.DabWindow window, int sid, NowPlaying now, TimeProvider time, TimeSpan timeout,
        Action release, Action<double>? learnCorrection, CancellationToken ct)
    {
        var input = new DabInput(window, release);
        var clock = Stopwatch.StartNew();
        DabAudio? audio = null;
        try
        {
            while (audio is null)
            {
                if (window.Decoder.Exited.IsCancellationRequested) throw new StationUnavailableException("The DAB+ decoder stopped.");
                if (clock.Elapsed > timeout)
                    throw new StationUnavailableException($"No sound from DAB+ {window.Channel} (a weak signal?).");
                var ensemble = await window.Decoder.EnsembleAsync(ct);
                if (ensemble?.Services.Any(s => s.Sid == sid) == true)
                {
                    try
                    {
                        audio = await window.Decoder.AudioAsync(sid, ct);
                    }
                    catch (HttpRequestException)
                    {
                    }
                }
                if (audio is null) await Task.Delay(100, ct);
            }
            // The first bytes must come before it counts as playing.
            var first = new byte[16 * 1024];
            using var firstTimeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            firstTimeout.CancelAfter(timeout - clock.Elapsed > TimeSpan.FromSeconds(3) ? timeout - clock.Elapsed : TimeSpan.FromSeconds(3));
            int n;
            try
            {
                n = await audio.Stream.ReadAsync(first, firstTimeout.Token);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                n = 0;
            }
            if (n == 0) throw new StationUnavailableException($"No sound from DAB+ {window.Channel} (a weak signal?).");
            input.InputArgs = audio.InputArgs;
            await input._data.Writer.WriteAsync(first[..n], ct);
        }
        catch
        {
            audio?.Stream.Dispose();
            input.Release();
            throw;
        }
        _ = input.PumpAsync(audio.Stream);
        _ = input.WatchAsync(window, sid, now, time, learnCorrection);
        return input;
    }

    private async Task PumpAsync(Stream audio)
    {
        var ct = _ended.Token;
        try
        {
            await using (audio)
            {
                var buffer = new byte[16 * 1024];
                while (true)
                {
                    var n = await audio.ReadAsync(buffer, ct);
                    if (n == 0)
                    {
                        EndReason ??= "the DAB+ decoder stopped the stream";
                        break;
                    }
                    _data.Writer.TryWrite(buffer[..n]);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or HttpRequestException or ObjectDisposedException)
        {
            EndReason ??= "the DAB+ stream broke off";
        }
        _data.Writer.TryComplete();
        await _ended.CancelAsync();
    }

    private async Task WatchAsync(RadioPool.DabWindow window, int sid, NowPlaying now, TimeProvider time, Action<double>? learnCorrection)
    {
        var ct = _ended.Token;
        long slide = 0;
        var correction = new SettledCorrection();
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var ensemble = await window.Decoder.EnsembleAsync(ct);
                if (correction.Next(ensemble) is { } hz) learnCorrection?.Invoke(hz);
                if (ensemble is not null) now.SetSignal(SignalBars.Dab(ensemble.Snr), time.GetUtcNow().UtcDateTime);
                if (ensemble?.Services.FirstOrDefault(s => s.Sid == sid) is { } service)
                {
                    now.Add(service.Dls, time.GetUtcNow().UtcDateTime);
                    if (service.SlideChanged != 0 && service.SlideChanged != slide
                        && await window.Decoder.SlideAsync(sid, ct) is { } picture)
                    {
                        slide = service.SlideChanged;
                        now.SetSlide(picture.Bytes, picture.ContentType, time.GetUtcNow().UtcDateTime);
                    }
                }
                await Task.Delay(2000, ct);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private void Release()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0) _release();
    }

    public async ValueTask DisposeAsync()
    {
        EndReason ??= "stopped";
        _data.Writer.TryComplete();
        await _ended.CancelAsync();
        Release();
    }
}
