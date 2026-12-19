using System.Text.Json;
using StroopwafelCast.Core.Entities;

namespace StroopwafelCast.Core.Probing;

/// <summary>Copies a probe onto a <see cref="MediaFile"/>; shared by the scanner and the re-probe before playback.</summary>
public static class ProbeResults
{
    public static void Apply(MediaFile file, string fileName, ProbeResult result)
    {
        var video = result.Video;
        var audio = result.DefaultAudio;
        file.Container = result.FormatName is "dvd" or "bluray" ? result.FormatName : PlayabilityRules.ContainerOf(fileName);
        file.DurationTicks = result.DurationTicks;
        file.Bitrate = result.Bitrate;
        file.VideoCodec = video?.Codec;
        file.VideoProfile = video?.Profile;
        file.Width = video?.Width;
        file.Height = video?.Height;
        file.BitDepth = video?.BitDepth;
        file.Hdr = PlayabilityRules.HdrOf(video);
        file.AudioCodecs = result.Streams.Where(s => s.Type == "audio").Select(s => s.Codec ?? "?").Distinct().ToList();
        file.DefaultAudioCodec = audio?.Codec;
        file.AudioChannels = audio?.Channels;
        file.StreamsJson = JsonSerializer.Serialize(result.Streams);
        file.StartTimeTicks = result.StartTime is { } start ? (long)Math.Round(start * TimeSpan.TicksPerSecond) : null;
        var chapters = Chapters(result);
        file.ChaptersJson = chapters.Count > 0 ? JsonSerializer.Serialize(chapters) : null;
        file.Playability = PlayabilityRules.Evaluate(file.Container, result);
        file.ProbeVersion = FfprobeService.CurrentVersion;
    }

    /// <summary>
    /// The chapters in file-relative seconds (minus the file's start time, like every playback time), inside the
    /// duration, in order, without duplicates; none when fewer than 2 are left (one chapter says nothing).
    /// </summary>
    public static IReadOnlyList<Chapter> Chapters(ProbeResult result)
    {
        var offset = result.StartTime ?? 0;
        var duration = result.DurationTicks is { } d ? d / (double)TimeSpan.TicksPerSecond : double.MaxValue;
        var list = new List<Chapter>();
        foreach (var c in (result.Chapters ?? []).OrderBy(c => c.Start))
        {
            var start = Math.Round(Math.Max(0, c.Start - offset), 3);
            if (start >= duration - 1) continue; // past the end (a chapter list longer than the file)
            if (list.Count > 0 && start - list[^1].Start < 1) continue; // the same point twice
            list.Add(new Chapter(start, c.Title));
        }
        return list.Count >= 2 ? list : [];
    }

    /// <summary>The stored chapters (none for files probed before version 5, or without chapters).</summary>
    public static IReadOnlyList<Chapter> Chapters(MediaFile file) =>
        file.ChaptersJson is { Length: > 0 } json ? JsonSerializer.Deserialize<List<Chapter>>(json) ?? [] : [];

    /// <summary>The stored stream list (an empty list for files that were never probed).</summary>
    public static IReadOnlyList<ProbeStream> Streams(MediaFile file) =>
        file.StreamsJson is { Length: > 0 } json ? JsonSerializer.Deserialize<List<ProbeStream>>(json) ?? [] : [];
}

/// <summary>A chapter: where it starts (file-relative seconds) and its title, if the file has one.</summary>
public sealed record Chapter(double Start, string? Title);
