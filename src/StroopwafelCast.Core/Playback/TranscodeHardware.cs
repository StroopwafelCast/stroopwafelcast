using System.Diagnostics;
using System.Text.Json.Serialization;
using StroopwafelCast.Core.Configuration;
using StroopwafelCast.Core.Probing;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using StroopwafelCast.Core.IO;

namespace StroopwafelCast.Core.Playback;

[JsonConverter(typeof(JsonStringEnumConverter<TranscodeEncoder>))]
public enum TranscodeEncoder
{
    /// <summary>NVIDIA: decode (NVDEC), filters (CUDA) and encode (NVENC) on the GPU.</summary>
    Nvenc,

    /// <summary>libx264 and software filters: about 9 cores for one 1080p stream.</summary>
    Cpu,
}

/// <summary>What transcodes run on, found once: a one-frame NVENC encode through CUDA filters, else the CPU.</summary>
public sealed record TranscodeCapability(TranscodeEncoder Encoder, string? Device, int MaxTranscodes);

/// <summary>
/// Decides whether video transcodes run on an NVIDIA GPU or the CPU. The test runs once (lazily, or in the background
/// at startup) and is cached; <c>StroopwafelCast:Transcoding:Hardware</c> can force either.
/// </summary>
public sealed class TranscodeHardware(FfmpegLocator locator, IOptions<StroopwafelCastOptions> options, ILogger<TranscodeHardware> logger)
{
    private static readonly TimeSpan TestTimeout = TimeSpan.FromSeconds(20);
    private readonly SemaphoreSlim _gate = new(1, 1);
    private TranscodeCapability? _capability;

    /// <summary>The answer if the test has run, else null (the admin header shows "checking").</summary>
    public TranscodeCapability? Known => _capability;

    public async Task<TranscodeCapability> GetAsync(CancellationToken ct)
    {
        if (_capability is { } known) return known;
        await _gate.WaitAsync(ct);
        try
        {
            return _capability ??= await DetectAsync(ct);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<TranscodeCapability> DetectAsync(CancellationToken ct)
    {
        var settings = options.Value.Transcoding;
        var wanted = settings.Hardware.Trim().ToLowerInvariant();
        TranscodeCapability Cpu() => new(TranscodeEncoder.Cpu, null, Math.Max(1, settings.MaxTranscodes ?? 2));
        if (wanted == "cpu" || locator.FfmpegPath is not { } ffmpeg) return Cpu();

        var (ok, error) = await RunAsync(ffmpeg, [
            "-nostdin", "-hide_banner", "-v", "error",
            "-init_hw_device", "cuda=cu:0", "-filter_hw_device", "cu",
            "-f", "lavfi", "-i", "color=black:s=256x144:d=0.1",
            "-vf", "format=nv12,hwupload,scale_cuda=format=nv12", "-c:v", "h264_nvenc", "-frames:v", "1", "-f", "null", "-",
        ], ct);
        if (!ok)
        {
            if (wanted == "nvenc") logger.LogWarning("NVENC was asked for but doesn't work here, so transcodes use the CPU: {Error}", error);
            else logger.LogInformation("No NVIDIA encoder ({Error}); transcodes use the CPU", error);
            return Cpu();
        }
        var device = await GpuNameAsync(ct);
        logger.LogInformation("Transcodes use NVENC on {Device}", device ?? "the NVIDIA GPU");
        return new TranscodeCapability(TranscodeEncoder.Nvenc, device, Math.Max(1, settings.MaxTranscodes ?? 6));
    }

    /// <summary>"NVIDIA GeForce RTX 2080 SUPER" → "RTX 2080 SUPER", or null without nvidia-smi.</summary>
    private static async Task<string?> GpuNameAsync(CancellationToken ct)
    {
        var (ok, output) = await RunAsync("nvidia-smi", ["--query-gpu=name", "--format=csv,noheader"], ct, stdout: true);
        if (!ok) return null;
        var name = output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault();
        return name?.Replace("NVIDIA GeForce ", "", StringComparison.Ordinal).Replace("NVIDIA ", "", StringComparison.Ordinal);
    }

    private static async Task<(bool Ok, string Output)> RunAsync(string file, IEnumerable<string> args, CancellationToken ct, bool stdout = false)
    {
        var psi = new ProcessStartInfo(file) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        foreach (var arg in args) psi.ArgumentList.Add(arg);
        try
        {
            using var process = Process.Start(psi.Utf8());
            if (process is null) return (false, "could not start");
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TestTimeout);
            var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var errors = process.StandardError.ReadToEndAsync(timeout.Token);
            try
            {
                await process.WaitForExitAsync(timeout.Token);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                process.Kill(entireProcessTree: true);
                return (false, "the test took too long");
            }
            var text = stdout ? await output : await errors;
            var firstLine = text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault() ?? "";
            return (process.ExitCode == 0, stdout ? text : firstLine);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or InvalidOperationException)
        {
            return (false, ex.Message);
        }
    }
}
