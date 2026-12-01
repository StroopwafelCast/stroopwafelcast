using StroopwafelCast.Core.Entities;
using StroopwafelCast.Core.Naming;
using StroopwafelCast.Core.Nfo;

namespace StroopwafelCast.Core.Scanning;

public sealed record ResolvedIssue(ScanIssueKind Kind, string RelativePath, string Message);

public sealed record ResolvedExtra(FsFile File, ExtraType Type, string Title, int? SeasonNumber);

public sealed class ResolvedMovie
{
    /// <summary>Relative movie folder; null for a loose file in the library root.</summary>
    public required string? FolderPath { get; init; }
    public required string Title { get; init; }
    public int? Year { get; init; }
    public int? AltYear { get; init; }
    public required ProviderIds Ids { get; init; }
    public NfoData? Nfo { get; init; }
    public required string ResolvedBy { get; init; }
    public required List<FsFile> Files { get; init; }
    public List<ResolvedExtra> Extras { get; } = [];
    public List<FoundArt> Art { get; init; } = [];
}

public sealed class ResolvedEpisode
{
    public required FsFile File { get; init; }
    public required int Season { get; init; }
    public int? Episode { get; init; }
    public int? EpisodeEnd { get; init; }
    public required string Title { get; init; }
    public NfoData? Nfo { get; init; }
    public required string ResolvedBy { get; init; }
    public List<FoundArt> Art { get; init; } = [];
}

public sealed class ResolvedSeason(int number)
{
    public int Number { get; } = number;
    public NfoData? Nfo { get; set; }
    public List<FoundArt> Art { get; } = [];
    public List<string> FolderPaths { get; } = [];
}

public sealed class ResolvedSeries
{
    public required string FolderPath { get; init; }
    public required string Title { get; init; }
    public int? Year { get; init; }
    public required ProviderIds Ids { get; init; }
    public NfoData? Nfo { get; init; }
    public required string ResolvedBy { get; init; }
    public List<FoundArt> Art { get; init; } = [];
    public SortedDictionary<int, ResolvedSeason> Seasons { get; } = [];
    public List<ResolvedEpisode> Episodes { get; } = [];
    public List<ResolvedExtra> Extras { get; } = [];
}

/// <summary>Everything found below one entry of a library folder. Saved in one transaction.</summary>
public sealed class TopLevelResult(string topLevelPath)
{
    public string TopLevelPath { get; } = topLevelPath;
    public List<ResolvedMovie> Movies { get; } = [];
    public ResolvedSeries? Series { get; set; }
    public List<ResolvedIssue> Issues { get; } = [];
}

/// <summary>Reads the NFO a resolver asks for. The scanner reads from disk; tests use fixtures.</summary>
public delegate NfoData? NfoSource(FsFile file);
