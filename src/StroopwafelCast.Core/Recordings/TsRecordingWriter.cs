using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using StroopwafelCast.Core.Entities;
using StroopwafelCast.Core.LiveTv;
using StroopwafelCast.Core.IO;

namespace StroopwafelCast.Core.Recordings;

/// <summary>
/// Writes a recording: MPEG-TS goes into ffmpeg (<c>-c copy</c>), which evens out the time jumps of a conversion that
/// had to start again or a broadcast whose signal came back; its output is appended to the file. Converted: every
/// stream of our HLS (one picture, one sound); as broadcast: the pictures, every sound, subtitles and teletext, not
/// data streams (ffmpeg can't put those back). Appending means a recording interrupted by
/// a restart continues in the same file: the part already there is cut to whole packets and the new output is shifted
/// by its duration (<c>-output_ts_offset</c>) to start where it ended, so the file's timeline keeps rising.
/// </summary>
public sealed class TsRecordingWriter : IAsyncDisposable
{
    private const int PacketSize = 188;

    private readonly Process _process;
    private readonly FileStream _file;
    private readonly Task _pump;
    private readonly Queue<string> _stderr = new();
    private readonly Task _stderrReader;

    private readonly long _startLength;

    private TsRecordingWriter(Process process, FileStream file)
    {
        _process = process;
        _file = file;
        _startLength = file.Length;
        _pump = process.StandardOutput.BaseStream.CopyToAsync(file);
        _stderrReader = Task.Run(ReadStderrAsync);
    }

    public string Path => _file.Name;

    /// <summary>The file's size so far.</summary>
    public long Bytes => _file.Length;

    /// <summary>What this ffmpeg has written (0: it never got going).</summary>
    public long Produced => _file.Length - _startLength;

    /// <summary>ffmpeg stopped (it failed): the writer can't take more.</summary>
    public bool HasFailed => _process.HasExited;

    public string ErrorTail
    {
        get
        {
            lock (_stderr) return LiveTvHttp.Redact(string.Join(' ', _stderr).Trim());
        }
    }

    /// <summary>Starts writing to <paramref name="path"/>, after what's there already (a recording resumed after a restart).</summary>
    /// <param name="subtitles">As broadcast, copy subtitles and teletext too (off when ffmpeg couldn't).</param>
    public static async Task<TsRecordingWriter> OpenAsync(string ffmpeg, string? ffprobe, string path, RecordingFormat format, bool subtitles,
        CancellationToken ct)
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        double? offset = null;
        if (File.Exists(path) && new FileInfo(path).Length is var length and > 0)
        {
            // A packet cut short when the app stopped would garble the next one.
            var whole = length / PacketSize * PacketSize;
            if (whole != length)
            {
                await using var cut = new FileStream(path, FileMode.Open, FileAccess.Write);
                cut.SetLength(whole);
            }
            if (whole > 0 && ffprobe is not null) offset = await DurationOfAsync(ffprobe, path, ct);
        }
        var psi = new ProcessStartInfo(ffmpeg)
        {
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false,
        };
        foreach (var arg in Arguments(offset, format, subtitles)) psi.ArgumentList.Add(arg);
        var file = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read);
        Process process;
        try
        {
            process = Process.Start(psi.Utf8()) ?? throw new IOException("Could not start ffmpeg.");
        }
        catch
        {
            await file.DisposeAsync();
            throw;
        }
        return new TsRecordingWriter(process, file);
    }

    /// <summary>ffmpeg's arguments: MPEG-TS in, copied, MPEG-TS out, shifted to start at <paramref name="offset"/> seconds.</summary>
    public static IReadOnlyList<string> Arguments(double? offset, RecordingFormat format = RecordingFormat.Converted, bool subtitles = true)
    {
        var args = new List<string> { "-hide_banner", "-loglevel", "error", "-fflags", "+genpts+discardcorrupt" };
        // A broadcast's subtitles and second sound may only show up seconds in: look longer before writing.
        if (format == RecordingFormat.Original) args.AddRange(["-probesize", "20M", "-analyzeduration", "10M"]);
        args.AddRange(["-f", "mpegts", "-i", "pipe:0"]);
        args.AddRange(format == RecordingFormat.Original
            ? ["-map", "0:v", "-map", "0:a?", .. (subtitles ? (string[])["-map", "0:s?"] : []), "-ignore_unknown"]
            : ["-map", "0"]);
        args.AddRange(["-c", "copy"]);
        if (offset is { } o) args.AddRange(["-output_ts_offset", o.ToString("0.###", CultureInfo.InvariantCulture)]);
        args.AddRange(["-f", "mpegts", "pipe:1"]);
        return args;
    }

    /// <summary>
    /// How far the next run is shifted: the part's duration (a frame more), since every run's output starts where the
    /// first one's did (the muxer's own delay, ~1.4 s); null when ffprobe can't tell.
    /// </summary>
    private static async Task<double?> DurationOfAsync(string ffprobe, string path, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(ffprobe) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var arg in new[] { "-v", "error", "-show_entries", "format=start_time,duration", "-of", "json", path }) psi.ArgumentList.Add(arg);
        using var process = Process.Start(psi.Utf8());
        if (process is null) return null;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        try
        {
            var json = await process.StandardOutput.ReadToEndAsync(timeout.Token);
            await process.WaitForExitAsync(timeout.Token);
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("format", out var format)) return null;
            double Read(string name) =>
                format.TryGetProperty(name, out var v) && double.TryParse(v.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : 0;
            var duration = Read("duration");
            return duration > 0 ? duration + 0.04 : null;
        }
        catch (Exception ex) when (ex is OperationCanceledException or JsonException or InvalidOperationException)
        {
            try { process.Kill(true); } catch (InvalidOperationException) { }
            return null;
        }
    }

    public async Task WriteAsync(ReadOnlyMemory<byte> data, CancellationToken ct)
    {
        if (_process.HasExited) throw new IOException("The recording's ffmpeg stopped: " + ErrorTail);
        await _process.StandardInput.BaseStream.WriteAsync(data, ct);
    }

    /// <summary>A whole segment file into the recording.</summary>
    public async Task WriteFileAsync(string segment, CancellationToken ct)
    {
        var bytes = await SharedFile.ReadAllBytesAsync(segment, ct);
        await WriteAsync(bytes, ct);
    }

    /// <summary>Ends the input and waits for ffmpeg to write the rest (at most 30 s).</summary>
    public async Task CloseAsync()
    {
        try
        {
            _process.StandardInput.Close();
        }
        catch (IOException)
        {
        }
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        try
        {
            await _process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            try { _process.Kill(true); } catch (InvalidOperationException) { }
        }
        try
        {
            await _pump.WaitAsync(TimeSpan.FromSeconds(10));
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or ObjectDisposedException)
        {
        }
        await _file.FlushAsync();
    }

    private async Task ReadStderrAsync()
    {
        try
        {
            while (await _process.StandardError.ReadLineAsync() is { } line)
            {
                lock (_stderr)
                {
                    _stderr.Enqueue(line);
                    while (_stderr.Count > 5) _stderr.Dequeue();
                }
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (!_process.HasExited)
        {
            try { _process.Kill(true); } catch (InvalidOperationException) { }
        }
        try
        {
            await _pump.WaitAsync(TimeSpan.FromSeconds(5));
            await _stderrReader.WaitAsync(TimeSpan.FromSeconds(5));
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or ObjectDisposedException)
        {
        }
        await _file.DisposeAsync();
        _process.Dispose();
    }
}

/// <summary>Free space on the disk of a folder (faked in tests).</summary>
public interface IFreeSpace
{
    /// <summary>Bytes free for this process in the filesystem holding <paramref name="folder"/>, or null when it can't be told.</summary>
    long? AvailableBytes(string folder);
}

public sealed class DriveFreeSpace : IFreeSpace
{
    public long? AvailableBytes(string folder)
    {
        try
        {
            return Directory.Exists(folder) ? new DriveInfo(folder).AvailableFreeSpace : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }
}
