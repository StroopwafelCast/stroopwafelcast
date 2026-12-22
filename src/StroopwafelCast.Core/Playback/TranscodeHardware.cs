using System.Diagnostics;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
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

    /// <summary>Intel or AMD graphics through VAAPI (Linux): decode where the chip can, filters and encode on the GPU.</summary>
    Vaapi,
}

/// <summary>
/// An Intel or AMD render node that encodes H.264: its path now (<c>/dev/dri/renderD129</c>; numbers change when another
/// GPU's driver loads), its PCI address (stable, the id a choice is saved by), what its decoder takes (<see cref="VaapiDecodes"/>
/// keys from vainfo) and how its encoder took the test: low-power entrypoint, QVBR or plain VBR.
/// <paramref name="CanHdr"/>: it can turn HDR10 into SDR itself. <paramref name="SlowCopy"/>: copying pictures to the
/// processor for that is too slow here. <paramref name="HdrOnChip"/>: the chip does it, for that reason or because the
/// admin chose it (<see cref="TranscodePlan.VaapiHdrChain"/>).
/// </summary>
public sealed record VaapiDevice(
    string Path, string Pci, string Vendor, string Name, IReadOnlySet<string> Decodes, bool LowPower, bool Qvbr,
    bool CanHdr = false, bool SlowCopy = false, bool HdrOnChip = false)
{
    /// <summary>Where HDR is converted when the admin leaves it to the measurement.</summary>
    public bool AutoHdrOnChip => CanHdr && SlowCopy;
}

/// <summary>What transcodes run on: the encoder, the GPU's name, how many at once, and for VAAPI the device.</summary>
public sealed record TranscodeCapability(TranscodeEncoder Encoder, string? Device, int MaxTranscodes, VaapiDevice? Vaapi = null)
{
    /// <summary>The same transcode on the CPU, for a GPU that failed one stream (the slot count stays the GPU's).</summary>
    public TranscodeCapability OnCpu() => this with { Encoder = TranscodeEncoder.Cpu, Device = null, Vaapi = null };

    /// <summary>"NVENC", "VAAPI" or "CPU", for the log.</summary>
    public static string LogName(TranscodeEncoder encoder) => encoder switch
    {
        TranscodeEncoder.Nvenc => "NVENC",
        TranscodeEncoder.Vaapi => "VAAPI",
        _ => "CPU",
    };
}

/// <summary>One thing that can convert video, for the choice in Administration: <c>nvenc</c>, <c>vaapi:&lt;pci&gt;</c> or <c>cpu</c>.</summary>
public sealed record TranscodeOption(string Id, TranscodeEncoder Encoder, string? Device);

/// <summary>
/// Finds what can convert video (an NVIDIA GPU by a one-frame NVENC encode; Intel and AMD render nodes by vainfo and a
/// one-frame VAAPI encode; always the CPU) once, lazily or in the background at startup, and picks one: the admin's choice
/// (<see cref="TranscodingSettingsStore"/>), else <c>StroopwafelCast:Transcoding:Hardware</c>; Auto is NVIDIA, else Intel,
/// else AMD, else the CPU. A choice of the CPU needs no detection (tests force it). See docs/transcoding.md.
/// </summary>
public sealed partial class TranscodeHardware(
    FfmpegLocator locator, IOptions<StroopwafelCastOptions> options, TranscodingSettingsStore settings, ILogger<TranscodeHardware> logger)
{
    public const string Auto = "auto", Nvenc = "nvenc", Cpu = "cpu", VaapiPrefix = "vaapi:";

    /// <summary>With <see cref="Auto"/> and <see cref="Cpu"/>, the choices for HDR on Intel and AMD graphics: on the chip itself.</summary>
    public const string HdrGraphics = "graphics";

    private static readonly TimeSpan TestTimeout = TimeSpan.FromSeconds(20);
    private readonly SemaphoreSlim _gate = new(1, 1);
    private Detection? _detection;
    private TranscodeCapability? _capability;
    private string? _logged;

    private sealed record Detection(TranscodeOption? Nvenc, string? NvencDevice, IReadOnlyList<VaapiDevice> Vaapi);

    /// <summary>The answer if it's known, else null (the admin header shows "checking").</summary>
    public TranscodeCapability? Known => _capability;

    /// <summary>What was found, for the choice in Administration (null until detection ran); the CPU is always last.</summary>
    public IReadOnlyList<TranscodeOption>? KnownOptions => _detection is { } d ? OptionsOf(d) : null;

    /// <summary>The saved choice (or null: the configuration's), as last read.</summary>
    public string? KnownChoice { get; private set; }

    public async Task<TranscodeCapability> GetAsync(CancellationToken ct)
    {
        if (_capability is { } known) return known;
        await _gate.WaitAsync(ct);
        try
        {
            return _capability ??= await ResolveAsync(ct);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Starts detection in the background if it hasn't run (Status asks, so the choice has something to offer).</summary>
    public void EnsureDetecting(CancellationToken ct)
    {
        if (_detection is not null) return;
        _ = Task.Run(async () =>
        {
            await _gate.WaitAsync(ct);
            try
            {
                _detection ??= await DetectAsync(ct);
            }
            finally
            {
                _gate.Release();
            }
        }, ct);
    }

    /// <summary>The saved choice for HDR on Intel and AMD graphics, as last read.</summary>
    public string KnownHdrChoice { get; private set; } = Auto;

    /// <summary>The saved number of conversions at once (null: automatic), as last read.</summary>
    public int? KnownMaxChoice { get; private set; }

    /// <summary>The most an admin can choose: more only makes each one too slow.</summary>
    public const int MostTranscodes = 12;

    /// <summary>Conversions at once when no one chose: the configuration's, else what this kind of hardware did in tests.</summary>
    public int AutoMax(TranscodeEncoder encoder) => Math.Max(1, options.Value.Transcoding.MaxTranscodes ?? encoder switch
    {
        TranscodeEncoder.Nvenc => 6,
        TranscodeEncoder.Vaapi => 4,
        _ => 2,
    });

    private int Max(TranscodeEncoder encoder) => KnownMaxChoice ?? AutoMax(encoder);

    /// <summary>
    /// Saves the admin's choices, null for one that stays: what converts video (<c>auto</c>, <c>nvenc</c>,
    /// <c>vaapi:&lt;pci&gt;</c>, <c>cpu</c>), HDR (<c>auto</c>, <c>cpu</c>, <c>graphics</c>) and how many at once (0:
    /// automatic). The next transcode uses them.
    /// </summary>
    public async Task<TranscodeCapability> ChooseAsync(string? choice, string? hdr, int? max, CancellationToken ct)
    {
        await settings.SaveAsync((await settings.GetAsync(ct)).With(choice, hdr, max), ct);
        await _gate.WaitAsync(ct);
        try
        {
            return _capability = await ResolveAsync(ct);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Whether a choice names something this server can have: the fixed ids or a VAAPI device's PCI address.</summary>
    public static bool IsValidChoice(string choice) =>
        choice is Auto or Nvenc or Cpu || (choice.StartsWith(VaapiPrefix, StringComparison.Ordinal) && choice.Length > VaapiPrefix.Length);

    public static bool IsValidHdrChoice(string choice) => choice is Auto or Cpu or HdrGraphics;

    /// <summary>The device with the admin's choice for HDR; a chip that can't convert HDR never gets it.</summary>
    public static VaapiDevice WithHdrChoice(VaapiDevice device, string choice) => choice switch
    {
        Cpu => device with { HdrOnChip = false },
        HdrGraphics => device with { HdrOnChip = device.CanHdr },
        _ => device with { HdrOnChip = device.AutoHdrOnChip },
    };

    private async Task<TranscodeCapability> ResolveAsync(CancellationToken ct)
    {
        var transcoding = options.Value.Transcoding;
        var saved = await settings.GetAsync(ct);
        KnownChoice = saved.Hardware;
        KnownHdrChoice = saved.Hdr is { } hdr && IsValidHdrChoice(hdr) ? hdr : Auto;
        KnownMaxChoice = saved.Max is { } most ? Math.Clamp(most, 1, MostTranscodes) : null;
        var wanted = (KnownChoice ?? transcoding.Hardware).Trim().ToLowerInvariant();
        var capability = wanted == Cpu || locator.FfmpegPath is null
            ? CpuCapability()
            : Pick(wanted, _detection ??= await DetectAsync(ct));
        var line = capability.Encoder switch
        {
            TranscodeEncoder.Nvenc => $"NVENC on {capability.Device ?? "the NVIDIA GPU"}",
            TranscodeEncoder.Vaapi => $"VAAPI on {capability.Device} ({capability.Vaapi?.Path})",
            _ => "the CPU",
        };
        if (line != _logged) logger.LogInformation("Transcodes use {Hardware}", line);
        _logged = line;
        return capability;
    }

    private TranscodeCapability Pick(string wanted, Detection found)
    {
        TranscodeCapability? NvencCapability() =>
            found.Nvenc is null ? null : new(TranscodeEncoder.Nvenc, found.NvencDevice, Max(TranscodeEncoder.Nvenc));
        TranscodeCapability? VaapiCapability(VaapiDevice? device) =>
            device is null ? null : new(TranscodeEncoder.Vaapi, device.Name, Max(TranscodeEncoder.Vaapi), WithHdrChoice(device, KnownHdrChoice));

        TranscodeCapability? chosen = wanted switch
        {
            Nvenc => NvencCapability(),
            "vaapi" => VaapiCapability(found.Vaapi.FirstOrDefault()),
            _ when wanted.StartsWith(VaapiPrefix, StringComparison.Ordinal) =>
                VaapiCapability(found.Vaapi.FirstOrDefault(d => d.Pci == wanted[VaapiPrefix.Length..])),
            _ => null,
        };
        if (chosen is not null) return chosen;
        if (wanted != Auto) logger.LogWarning("Transcoding on {Wanted} was asked for but isn't available here, so it's chosen automatically", wanted);
        return NvencCapability() ?? VaapiCapability(found.Vaapi.FirstOrDefault()) ?? CpuCapability();
    }

    private TranscodeCapability CpuCapability() => new(TranscodeEncoder.Cpu, null, Max(TranscodeEncoder.Cpu));

    private static IReadOnlyList<TranscodeOption> OptionsOf(Detection d)
    {
        var list = new List<TranscodeOption>();
        if (d.Nvenc is { } nvenc) list.Add(nvenc);
        list.AddRange(d.Vaapi.Select(v => new TranscodeOption(VaapiPrefix + v.Pci, TranscodeEncoder.Vaapi, v.Name)));
        list.Add(new TranscodeOption(Cpu, TranscodeEncoder.Cpu, null));
        return list;
    }

    private async Task<Detection> DetectAsync(CancellationToken ct)
    {
        if (locator.FfmpegPath is not { } ffmpeg) return new Detection(null, null, []);
        TranscodeOption? nvenc = null;
        string? nvencDevice = null;
        var (ok, error) = await RunAsync(ffmpeg, [
            "-nostdin", "-hide_banner", "-v", "error",
            "-init_hw_device", "cuda=cu:0", "-filter_hw_device", "cu",
            "-f", "lavfi", "-i", "color=black:s=256x144:d=0.1",
            "-vf", "format=nv12,hwupload,scale_cuda=format=nv12", "-c:v", "h264_nvenc", "-frames:v", "1", "-f", "null", "-",
        ], ct);
        if (ok)
        {
            nvencDevice = await GpuNameAsync(ct);
            nvenc = new TranscodeOption(Nvenc, TranscodeEncoder.Nvenc, nvencDevice);
            logger.LogInformation("Found NVENC on {Device}", nvencDevice ?? "the NVIDIA GPU");
        }
        else logger.LogInformation("No NVIDIA encoder ({Error})", error);

        var vaapi = new List<VaapiDevice>();
        if (OperatingSystem.IsLinux())
        {
            foreach (var node in RenderNodes())
            {
                if (await TestVaapiAsync(ffmpeg, node, ct) is { } device)
                {
                    vaapi.Add(device);
                    logger.LogInformation("Found VAAPI on {Device} ({Path}, {Pci}): decodes {Decodes}{LowPower}", device.Name, device.Path, device.Pci,
                        device.Decodes.Count == 0 ? "nothing" : string.Join(' ', device.Decodes.Order()), device.LowPower ? ", low-power encoder" : "");
                }
            }
        }
        return new Detection(nvenc, nvencDevice, vaapi.OrderBy(d => d.Vendor == "Intel" ? 0 : 1).ToList());
    }

    /// <summary>An Intel or AMD render node passed into this system (its <c>/dev/dri</c> file exists), from sysfs.</summary>
    private sealed record RenderNode(string Path, string Pci, string Vendor);

    private static IEnumerable<RenderNode> RenderNodes()
    {
        const string drm = "/sys/class/drm";
        if (!Directory.Exists(drm)) yield break;
        foreach (var entry in Directory.EnumerateFileSystemEntries(drm, "renderD*").Order(StringComparer.Ordinal))
        {
            var name = System.IO.Path.GetFileName(entry);
            var path = "/dev/dri/" + name;
            if (!File.Exists(path)) continue;
            string vendorId;
            string? pci;
            try
            {
                vendorId = File.ReadAllText(System.IO.Path.Combine(entry, "device", "vendor")).Trim();
                // "device" links to the PCI device ("../../../0000:00:02.0"): its last part is the address.
                pci = new DirectoryInfo(System.IO.Path.Combine(entry, "device")).LinkTarget is { } target
                    ? System.IO.Path.GetFileName(target.TrimEnd('/'))
                    : null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }
            var vendor = vendorId switch
            {
                "0x8086" => "Intel",
                "0x1002" => "AMD",
                _ => null, // NVIDIA (0x10de) goes through CUDA
            };
            if (vendor is not null) yield return new RenderNode(path, pci ?? name, vendor);
        }
    }

    private async Task<VaapiDevice?> TestVaapiAsync(string ffmpeg, RenderNode node, CancellationToken ct)
    {
        var decodes = new HashSet<string>(StringComparer.Ordinal);
        var name = node.Vendor == "Intel" ? "Intel graphics" : "AMD graphics";
        if (locator.VainfoPath is { } vainfo)
        {
            var (ok, output) = await RunAsync(vainfo, ["--display", "drm", "--device", node.Path], ct, stdout: true);
            if (ok)
            {
                decodes = VainfoDecodes(output);
                if (node.Vendor == "AMD" && AmdName().Match(output) is { Success: true } m) name = m.Groups[1].Value.Trim();
            }
        }

        string? lastError = null;
        foreach (var (lowPower, qvbr) in new[] { (false, true), (true, true), (false, false), (true, false) })
        {
            List<string> args = [
                "-nostdin", "-hide_banner", "-v", "error",
                "-init_hw_device", $"vaapi=va:{node.Path}", "-filter_hw_device", "va",
                "-f", "lavfi", "-i", "color=black:s=256x144:d=0.1",
                "-vf", "format=nv12,hwupload,scale_vaapi=format=nv12", "-c:v", "h264_vaapi",
            ];
            if (lowPower) args.AddRange(["-low_power", "1"]);
            args.AddRange(qvbr
                ? ["-rc_mode", "QVBR", "-global_quality", "23", "-b:v", "1M", "-maxrate", "1M"]
                : ["-rc_mode", "VBR", "-b:v", "1M", "-maxrate", "1M"]);
            args.AddRange(["-frames:v", "1", "-f", "null", "-"]);
            var (ok, error) = await RunAsync(ffmpeg, args, ct);
            if (!ok)
            {
                lastError = error;
                continue;
            }
            var (canHdr, slowCopy) = await TestHdrAsync(ffmpeg, node, name, ct);
            return new VaapiDevice(node.Path, node.Pci, node.Vendor, name, decodes, lowPower, qvbr, canHdr, slowCopy);
        }
        logger.LogInformation("{Vendor} graphics at {Path} doesn't encode H.264 through VAAPI ({Error})", node.Vendor, node.Path, lastError);
        return null;
    }

    /// <summary>Pictures in the test of <see cref="TestHdrAsync"/>.</summary>
    private const int CopyFrames = 12;

    /// <summary>
    /// The longest a copy of one 1080p 10-bit picture from the graphics to the processor may take. A film has 42 ms for
    /// each picture, and the copy is one step of several.
    /// </summary>
    public static readonly TimeSpan SlowCopy = TimeSpan.FromMilliseconds(20);

    /// <summary>
    /// Whether the chip can convert HDR10, and whether copying pictures to the processor, whose colours are better, is too
    /// slow (Gemini Lake with DSM's kernel: 1080p at 0.18× real time). The copy's time is that of the same work with and
    /// without it. A slow answer is measured twice, but a busy computer can still give a wrong one: hence the admin's choice.
    /// </summary>
    private async Task<(bool Can, bool SlowCopy)> TestHdrAsync(string ffmpeg, RenderNode node, string name, CancellationToken ct)
    {
        // A picture without the film's own brightness data: a chip that insists on it would fail films that have none.
        var (can, error) = await RunAsync(ffmpeg, Arguments(1,
            $"setparams=color_primaries=bt2020:color_trc=smpte2084:colorspace=bt2020nc,format=p010le,hwupload,{TranscodePlan.VaapiHdrOnChip(1280, 720)}"), ct);
        if (!can) logger.LogInformation("{Device} can't convert HDR colours itself ({Error})", name, error);

        TimeSpan? copy = null;
        for (var attempt = 0; attempt < 2 && (copy is null || copy > SlowCopy); attempt++)
        {
            if (await TimeAsync("") is not { } without || await TimeAsync(",hwdownload,format=p010le") is not { } with) break;
            var one = (with - without) / CopyFrames;
            if (copy is null || one < copy) copy = one;
        }
        if (copy is { } time)
            logger.LogInformation("{Device} copies a picture to the processor in {Copy:0} ms, {Verdict}", name, Math.Max(0, time.TotalMilliseconds),
                time > SlowCopy ? "too slow for HDR" : "fast enough for HDR");
        return (can, copy > SlowCopy);

        async Task<TimeSpan?> TimeAsync(string more)
        {
            var clock = Stopwatch.StartNew();
            var (done, _) = await RunAsync(ffmpeg, Arguments(CopyFrames, "format=p010le,hwupload,scale_vaapi=format=p010" + more), ct);
            return done ? clock.Elapsed : null;
        }

        List<string> Arguments(int frames, string filters) =>
        [
            "-nostdin", "-hide_banner", "-v", "error",
            "-init_hw_device", $"vaapi=va:{node.Path}", "-filter_hw_device", "va",
            "-f", "lavfi", "-i", "color=gray:s=1920x1080:r=24", "-vf", filters,
            "-frames:v", frames.ToString(System.Globalization.CultureInfo.InvariantCulture), "-f", "null", "-",
        ];
    }

    /// <summary>
    /// vainfo's decode entrypoints (<c>VAProfileHEVCMain10 : VAEntrypointVLD</c>) as <see cref="TranscodePlan.VaapiDecodes"/>
    /// keys: <c>h264</c>, <c>hevc</c>, <c>hevc10</c>, <c>vp9</c>, <c>vp910</c>, <c>av1</c>, <c>mpeg2video</c>, <c>vc1</c>, <c>vp8</c>.
    /// </summary>
    public static HashSet<string> VainfoDecodes(string vainfo)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        foreach (Match m in VldProfile().Matches(vainfo))
        {
            var key = m.Groups[1].Value switch
            {
                "H264Main" or "H264High" => "h264",
                "HEVCMain" => "hevc",
                "HEVCMain10" => "hevc10",
                "VP9Profile0" => "vp9",
                "VP9Profile2" => "vp910",
                "AV1Profile0" => "av1",
                "MPEG2Simple" or "MPEG2Main" => "mpeg2video",
                "VC1Simple" or "VC1Main" or "VC1Advanced" => "vc1",
                "VP8Version0_3" => "vp8",
                _ => null,
            };
            if (key is not null) set.Add(key);
        }
        return set;
    }

    [GeneratedRegex(@"VAProfile(\w+)\s*:\s*VAEntrypointVLD")]
    private static partial Regex VldProfile();

    /// <summary>Mesa's "Driver version: Mesa Gallium driver 25.0.7 for AMD Radeon RX 6600 (radeonsi, navi23, …)".</summary>
    [GeneratedRegex(@"Driver version:.*? for (AMD [^(\r\n]+?)\s*\(")]
    private static partial Regex AmdName();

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
