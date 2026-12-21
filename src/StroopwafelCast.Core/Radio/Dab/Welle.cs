using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using StroopwafelCast.Core.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using StroopwafelCast.Core.IO;

namespace StroopwafelCast.Core.Radio.Dab;

/// <summary>A DAB+ service in an ensemble (a station).</summary>
public sealed record DabService(int Sid, string Label, bool Audio, string? Dls, long SlideChanged, int Bitrate, string? Pty = null);

/// <summary>
/// An ensemble as the decoder sees it now. <paramref name="CorrectionHz"/>: how far off the stick's frequency is (what the
/// decoder corrects; wild while it syncs).
/// </summary>
public sealed record DabEnsemble(int Id, string Label, double Snr, IReadOnlyList<DabService> Services, double? CorrectionHz = null);

/// <summary>A DAB+ decoder on one ensemble: what's in it, a station's sound (MP3), its slideshow.</summary>
public interface IDabDecoder : IAsyncDisposable
{
    string AudioFormat { get; }
    Task<DabEnsemble?> EnsembleAsync(CancellationToken ct);
    Task<Stream?> AudioAsync(int sid, CancellationToken ct);
    Task<(byte[] Bytes, string ContentType)?> SlideAsync(int sid, CancellationToken ct);

    /// <summary>Cancelled when the decoder stopped.</summary>
    CancellationToken Exited { get; }
}

/// <summary>Starts DAB+ decoders: welle-cli reading a stick through our rtl_tcp server (or simulated ones).</summary>
public interface IDabDecoders
{
    /// <summary>Why DAB+ can't be decoded (no welle-cli), or null.</summary>
    string? Problem { get; }

    /// <summary>
    /// A decoder on the ensemble. <paramref name="everyService"/>: decode every station at once (the scan, for their
    /// slideshow logos; ~75% of a core for 14 stations), not only the ones asked for.
    /// </summary>
    Task<IDabDecoder> StartAsync(string channel, int rtlTcpPort, bool everyService, CancellationToken ct);
}

/// <summary>
/// welle-cli (welle.io's command line) in web mode on one ensemble: <c>-c 11C -F rtl_tcp,127.0.0.1:port -g -1 -T -w
/// port</c>. Its web server gives <c>/mux.json</c>, <c>/mp3/{sid}</c> and <c>/slide/{sid}</c>; it decodes only the services
/// someone asks for (or, with <c>-C 64</c> for the scan, all of them). Its pids are written to a file so a hard-killed StroopwafelCast's leftovers go at the next start.
/// </summary>
public sealed class WelleDecoders(IOptions<StroopwafelCastOptions> options, StroopwafelCastPaths paths, IHostPaths hostPaths, ILoggerFactory loggers) : IDabDecoders
{
    private readonly ILogger _logger = loggers.CreateLogger<WelleDecoders>();
    private string PidFile => Path.Combine(paths.CacheDir, "welle.pids");

    /// <summary>The welle-cli to run and its library folder (the unpacked one in .tools/welle has its own).</summary>
    public (string? Exe, string? Libraries) Locate()
    {
        if (options.Value.Radio.WelleCli is { Length: > 0 } configured)
            return (File.Exists(configured) ? configured : null, Path.Combine(Path.GetDirectoryName(configured) ?? "", "lib"));
        for (var dir = new DirectoryInfo(hostPaths.ContentRoot); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, ".tools", "welle", "welle-cli");
            if (File.Exists(candidate)) return (candidate, Path.Combine(dir.FullName, ".tools", "welle", "lib"));
        }
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(':', StringSplitOptions.RemoveEmptyEntries))
        {
            var candidate = Path.Combine(dir, "welle-cli");
            if (File.Exists(candidate)) return (candidate, null);
        }
        return (null, null);
    }

    public string? Problem => Locate().Exe is null
        ? OperatingSystem.IsWindows() ? "DAB+ doesn't work with StroopwafelCast on Windows yet." : "DAB+ needs welle-cli on the server (npm run get-welle, or the welle.io package)."
        : null;

    /// <summary>Stops welle-cli processes an earlier run left (a hard kill doesn't stop them).</summary>
    public void KillLeftovers()
    {
        try
        {
            if (!File.Exists(PidFile)) return;
            foreach (var line in File.ReadAllLines(PidFile))
            {
                if (!int.TryParse(line, out var pid)) continue;
                try
                {
                    using var process = Process.GetProcessById(pid);
                    if (process.ProcessName.StartsWith("welle", StringComparison.Ordinal)) process.Kill(entireProcessTree: true);
                }
                catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
                {
                }
            }
            File.Delete(PidFile);
        }
        catch (IOException)
        {
        }
    }

    public async Task<IDabDecoder> StartAsync(string channel, int rtlTcpPort, bool everyService, CancellationToken ct)
    {
        var (exe, libraries) = Locate();
        if (exe is null) throw new StationUnavailableException(Problem!);
        var port = FreePort();
        var psi = new ProcessStartInfo(exe) { RedirectStandardError = true, RedirectStandardOutput = true, RedirectStandardInput = true, UseShellExecute = false };
        foreach (var arg in new[] { "-c", channel, "-F", $"rtl_tcp,127.0.0.1:{rtlTcpPort}", "-g", "-1", "-T", "-w", port.ToString(CultureInfo.InvariantCulture) })
            psi.ArgumentList.Add(arg);
        if (everyService)
        {
            // A "carousel" as big as any ensemble: every station decoded all the time.
            psi.ArgumentList.Add("-C");
            psi.ArgumentList.Add("64");
        }
        if (libraries is not null && Directory.Exists(libraries))
            psi.Environment["LD_LIBRARY_PATH"] = libraries + (Environment.GetEnvironmentVariable("LD_LIBRARY_PATH") is { Length: > 0 } existing ? ":" + existing : "");
        var process = Process.Start(psi.Utf8()) ?? throw new StationUnavailableException("welle-cli couldn't be started.");
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(PidFile)!);
            await File.AppendAllTextAsync(PidFile, process.Id + "\n", ct);
        }
        catch (IOException)
        {
        }
        var decoder = new WelleDecoder(process, port, loggers.CreateLogger<WelleDecoder>(), () => Forget(process.Id));
        // Its web server is up within a second or two.
        var clock = Stopwatch.StartNew();
        while (clock.Elapsed < TimeSpan.FromSeconds(10))
        {
            if (process.HasExited)
            {
                await decoder.DisposeAsync();
                throw new StationUnavailableException($"welle-cli stopped at once: {decoder.ErrorTail}");
            }
            if (await decoder.PingAsync(ct)) return decoder;
            await Task.Delay(200, ct);
        }
        await decoder.DisposeAsync();
        throw new StationUnavailableException("welle-cli didn't start.");
    }

    private void Forget(int pid)
    {
        try
        {
            if (!File.Exists(PidFile)) return;
            var rest = File.ReadAllLines(PidFile).Where(l => l != pid.ToString(CultureInfo.InvariantCulture)).ToArray();
            if (rest.Length == 0) File.Delete(PidFile);
            else File.WriteAllLines(PidFile, rest);
        }
        catch (IOException)
        {
        }
    }

    private static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }
}

/// <summary>Where the app runs from (to find .tools/welle in development).</summary>
public interface IHostPaths
{
    string ContentRoot { get; }
}

public sealed class WelleDecoder : IDabDecoder
{
    private readonly Process _process;
    private readonly HttpClient _http;
    private readonly ILogger _logger;
    private readonly Action _forget;
    private readonly CancellationTokenSource _exited = new();
    private readonly Queue<string> _stderr = new();

    public WelleDecoder(Process process, int port, ILogger logger, Action forget)
    {
        _process = process;
        _logger = logger;
        _forget = forget;
        // No proxy (a desktop's HTTP_PROXY must not catch 127.0.0.1), no pooling surprises.
        _http = new HttpClient(new SocketsHttpHandler { UseProxy = false, PooledConnectionLifetime = TimeSpan.FromMinutes(1) })
        {
            BaseAddress = new Uri($"http://127.0.0.1:{port}/"),
            Timeout = Timeout.InfiniteTimeSpan,
        };
        _ = Task.Run(() => Drain(process.StandardOutput));
        _ = Task.Run(() => Drain(process.StandardError));
        _ = Task.Run(async () =>
        {
            await process.WaitForExitAsync();
            await _exited.CancelAsync();
        });
    }

    public string AudioFormat => "mp3";
    public CancellationToken Exited => _exited.Token;

    public string ErrorTail
    {
        get
        {
            lock (_stderr) return string.Join(' ', _stderr);
        }
    }

    private async Task Drain(StreamReader reader)
    {
        try
        {
            while (await reader.ReadLineAsync() is { } line)
            {
                if (line.StartsWith("RTL_SDR:  gain", StringComparison.Ordinal)) continue;
                lock (_stderr)
                {
                    _stderr.Enqueue(line);
                    if (_stderr.Count > 12) _stderr.Dequeue();
                }
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
        }
    }

    public async Task<bool> PingAsync(CancellationToken ct)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(2));
            using var response = await _http.GetAsync("mux.json", timeout.Token);
            return response.IsSuccessStatusCode;
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException && !ct.IsCancellationRequested)
        {
            return false;
        }
    }

    public async Task<DabEnsemble?> EnsembleAsync(CancellationToken ct)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(3));
            await using var stream = await _http.GetStreamAsync("mux.json", timeout.Token);
            return WelleMux.Parse(await JsonDocument.ParseAsync(stream, cancellationToken: timeout.Token));
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or OperationCanceledException && !ct.IsCancellationRequested)
        {
            return null;
        }
    }

    public async Task<Stream?> AudioAsync(int sid, CancellationToken ct)
    {
        // Right after the ensemble appears, welle may not know a service fully yet ("map::at"): it answers 404.
        var response = await _http.GetAsync($"mp3/0x{sid:x4}", HttpCompletionOption.ResponseHeadersRead, ct);
        if (response.IsSuccessStatusCode) return await response.Content.ReadAsStreamAsync(ct);
        response.Dispose();
        return null;
    }

    public async Task<(byte[] Bytes, string ContentType)?> SlideAsync(int sid, CancellationToken ct)
    {
        try
        {
            using var response = await _http.GetAsync($"slide/0x{sid:x4}", ct);
            if (!response.IsSuccessStatusCode) return null;
            var type = response.Content.Headers.ContentType?.MediaType ?? "image/jpeg";
            if (!type.StartsWith("image/", StringComparison.Ordinal)) return null;
            return (await response.Content.ReadAsByteArrayAsync(ct), type);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException && !ct.IsCancellationRequested)
        {
            return null;
        }
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            if (!_process.HasExited) _process.Kill(entireProcessTree: true);
            using var reap = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            await _process.WaitForExitAsync(reap.Token);
        }
        catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException or System.ComponentModel.Win32Exception)
        {
        }
        _forget();
        _http.Dispose();
        _process.Dispose();
    }
}

/// <summary>
/// The decoder's frequency correction once it has settled. While welle-cli syncs it jumps around (−21 kHz, 10 kHz, then
/// 690 Hz), so a reading counts once the stations are known and it's within 30 Hz of the one before.
/// </summary>
public sealed class SettledCorrection
{
    private double? _last;

    public double? Next(DabEnsemble? ensemble)
    {
        var previous = _last;
        _last = ensemble?.CorrectionHz;
        if (ensemble is not { CorrectionHz: { } now } || previous is not { } before || ensemble.Services.Count == 0 || ensemble.Snr < 5) return null;
        return Math.Abs(now - before) <= 30 ? now : null;
    }
}

/// <summary>welle-cli's <c>/mux.json</c> (labels are padded to 16 characters; ids are hex strings).</summary>
public static class WelleMux
{
    public static DabEnsemble? Parse(JsonDocument doc)
    {
        var root = doc.RootElement;
        if (!root.TryGetProperty("services", out var services) || services.ValueKind != JsonValueKind.Array) return null;
        var ensemble = root.TryGetProperty("ensemble", out var e) ? e : default;
        var label = ensemble.ValueKind == JsonValueKind.Object && ensemble.TryGetProperty("label", out var l) ? Label(l) : "";
        var id = ensemble.ValueKind == JsonValueKind.Object && ensemble.TryGetProperty("id", out var i) ? Hex(i.GetString()) : 0;
        var snr = root.TryGetProperty("demodulator", out var d) && d.TryGetProperty("snr", out var s) && s.TryGetDouble(out var v) ? v : 0;
        double? correction = d.ValueKind == JsonValueKind.Object && d.TryGetProperty("frequencycorrection", out var fc) && fc.TryGetDouble(out var hz)
            ? hz : null;
        var list = new List<DabService>();
        foreach (var service in services.EnumerateArray())
        {
            var sid = Hex(service.GetProperty("sid").GetString());
            var component = service.TryGetProperty("components", out var c) && c.ValueKind == JsonValueKind.Array && c.GetArrayLength() > 0 ? c[0] : default;
            var audio = component.ValueKind == JsonValueKind.Object && component.TryGetProperty("transportmode", out var t) && t.GetString() == "audio";
            var bitrate = component.ValueKind == JsonValueKind.Object && component.TryGetProperty("subchannel", out var sc) && sc.ValueKind == JsonValueKind.Object
                          && sc.TryGetProperty("bitrate", out var br) && br.TryGetInt32(out var b) ? b : 0;
            var dls = service.TryGetProperty("dls", out var dl) && dl.TryGetProperty("label", out var dlt) ? dlt.GetString() : null;
            var mot = service.TryGetProperty("mot", out var m) && m.TryGetProperty("lastchange", out var mc) && mc.TryGetInt64(out var changed) ? changed : 0;
            var pty = service.TryGetProperty("ptystring", out var p) ? p.GetString() : null;
            list.Add(new DabService(sid, service.TryGetProperty("label", out var sl) ? Label(sl) : $"0x{sid:X4}", audio,
                string.IsNullOrWhiteSpace(dls) ? null : dls.Trim(), mot, bitrate, string.IsNullOrWhiteSpace(pty) || pty == "None" ? null : pty));
        }
        return new DabEnsemble(id, label, snr, list, correction);
    }

    private static string Label(JsonElement label) =>
        label.ValueKind == JsonValueKind.Object && label.TryGetProperty("label", out var text) ? (text.GetString() ?? "").Trim() : "";

    private static int Hex(string? value) =>
        value is not null && int.TryParse(value.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? value[2..] : value, NumberStyles.HexNumber,
            CultureInfo.InvariantCulture, out var n) ? n : 0;
}
