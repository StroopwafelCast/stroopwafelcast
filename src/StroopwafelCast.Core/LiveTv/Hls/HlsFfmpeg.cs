using System.Diagnostics;
using System.Globalization;
using System.Threading.Channels;
using StroopwafelCast.Core.LiveTv.Tuners;
using StroopwafelCast.Core.Playback;
using StroopwafelCast.Core.IO;

namespace StroopwafelCast.Core.LiveTv.Hls;

/// <summary>
/// One ffmpeg writing a live HLS stream into a folder: input from a queue on stdin (TS packets, PCM, compressed audio)
/// or from its own <c>-i</c>; the last stderr lines and the speed for logs and errors; stdout by line, or drained.
/// </summary>
public sealed class HlsFfmpeg
{
    public const string PlaylistName = "index.m3u8";

    private readonly Queue<string> _stderr = new();
    private double? _speed;

    private HlsFfmpeg(Process process) => Process = process;

    public Process Process { get; }
    public bool HasExited => Process.HasExited;
    public double? Speed => _speed;

    /// <summary>The last stderr lines (ffmpeg's error, when it exits), URLs cut to their hosts (they can hold passwords).</summary>
    public string ErrorTail
    {
        get
        {
            lock (_stderr) return LiveTvHttp.Redact(string.Join(' ', _stderr).Trim());
        }
    }

    public bool IsGpuBusy => Remuxer.IsGpuBusy(ErrorTail);

    /// <summary>
    /// Starts ffmpeg. With <paramref name="input"/>, writes <paramref name="prefill"/> and then the queue to its stdin. What it says on
    /// stdout goes to <paramref name="onOutput"/>, line by line.
    /// </summary>
    public static HlsFfmpeg Start(string ffmpeg, IEnumerable<string> args, ChannelReader<byte[]>? input, byte[]? prefill = null, Action<string>? onOutput = null)
    {
        var psi = new ProcessStartInfo(ffmpeg)
        {
            RedirectStandardInput = input is not null, RedirectStandardError = true, RedirectStandardOutput = true, UseShellExecute = false,
        };
        foreach (var arg in args) psi.ArgumentList.Add(arg);
        var process = Process.Start(psi.Utf8()) ?? throw new ChannelUnavailableException("Could not start ffmpeg.");
        try { process.PriorityClass = ProcessPriorityClass.BelowNormal; } catch (Exception) { }
        var hls = new HlsFfmpeg(process);
        _ = Task.Run(hls.ReadStderrAsync, CancellationToken.None);
        if (onOutput is null) _ = process.StandardOutput.BaseStream.CopyToAsync(Stream.Null, CancellationToken.None);
        else _ = Task.Run(() => hls.ReadStdoutAsync(onOutput), CancellationToken.None);
        if (input is not null)
        {
            var stdin = process.StandardInput.BaseStream;
            _ = Task.Run(async () =>
            {
                try
                {
                    if (prefill is not null) await stdin.WriteAsync(prefill, CancellationToken.None);
                    await foreach (var chunk in input.ReadAllAsync(CancellationToken.None))
                        await stdin.WriteAsync(chunk, CancellationToken.None);
                    stdin.Close();
                }
                catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
                {
                    // ffmpeg went away; the owner's watcher handles it
                }
            }, CancellationToken.None);
        }
        return hls;
    }

    private async Task ReadStdoutAsync(Action<string> onOutput)
    {
        try
        {
            while (await Process.StandardOutput.ReadLineAsync() is { } line) onOutput(line);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
        }
    }

    private async Task ReadStderrAsync()
    {
        try
        {
            while (await Process.StandardError.ReadLineAsync() is { } line)
            {
                var eq = line.IndexOf('=');
                if (eq > 0 && line.StartsWith("speed=", StringComparison.Ordinal) && line.EndsWith('x')
                    && double.TryParse(line[6..^1], NumberStyles.Float, CultureInfo.InvariantCulture, out var x))
                    _speed = x;
                if (eq > 0 && !line.Contains(' ')) continue; // progress keys
                lock (_stderr)
                {
                    _stderr.Enqueue(line);
                    if (_stderr.Count > 20) _stderr.Dequeue();
                }
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
        }
    }

    /// <summary>The playlist lists a segment.</summary>
    public static bool HasSegment(string folder)
    {
        var playlist = Path.Combine(folder, PlaylistName);
        if (!File.Exists(playlist)) return false;
        try
        {
            return SharedFile.ReadAllText(playlist).Contains(".ts", StringComparison.Ordinal);
        }
        catch (IOException)
        {
            return false;
        }
    }

    /// <summary>Waits until the first segment is listed; throws <see cref="ChannelUnavailableException"/> when ffmpeg exits or it takes too long.</summary>
    public Task WaitForFirstSegmentAsync(string folder, TimeSpan timeout, string tooLong, CancellationToken ct) =>
        WaitForAsync(() => HasSegment(folder), timeout, tooLong, ct);

    /// <summary>Waits until <paramref name="there"/>; throws <see cref="ChannelUnavailableException"/> when ffmpeg exits or it takes too long.</summary>
    public async Task WaitForAsync(Func<bool> there, TimeSpan timeout, string tooLong, CancellationToken ct)
    {
        var clock = Stopwatch.StartNew();
        while (!there())
        {
            if (Process.HasExited)
                throw new ChannelUnavailableException(ErrorTail is { Length: > 0 } tail ? tail : $"ffmpeg exited with code {Process.ExitCode}.");
            if (clock.Elapsed > timeout) throw new ChannelUnavailableException(tooLong);
            await Task.Delay(40, ct);
        }
    }

    public void Kill() => Kill(Process);

    public static void Kill(Process? process)
    {
        if (process is null) return;
        try
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
        }
    }

    /// <summary>Kills ffmpeg and waits (up to 5 s) until it's gone.</summary>
    public async Task StopAsync()
    {
        Kill();
        try
        {
            using var reap = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await Process.WaitForExitAsync(reap.Token);
        }
        catch (Exception ex) when (ex is OperationCanceledException or InvalidOperationException)
        {
        }
        Process.Dispose();
    }
}
