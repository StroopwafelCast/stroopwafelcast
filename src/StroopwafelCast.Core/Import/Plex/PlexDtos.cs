using System.Text.Json;
using System.Text.Json.Serialization;

namespace StroopwafelCast.Core.Import.Plex;

// What a Plex server and plex.tv send. Plex's JSON names attributes in camelCase and child elements in PascalCase
// ("guid" is a string, "Guid" the list of ids), so it's read case-sensitively; numbers may come as strings.

internal static class PlexJson
{
    /// <summary>"1.43.5.11079-b3b13e506" as people know it: 1.43.5.</summary>
    public static string ShortVersion(string? version) => string.Join('.', (version ?? "").Split('-')[0].Split('.').Take(3));

    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        NumberHandling = JsonNumberHandling.AllowReadingFromString,
    };
}

public sealed record PlexResponse([property: JsonPropertyName("MediaContainer")] PlexMediaContainer? MediaContainer);

public sealed record PlexMediaContainer(
    int? Size,
    int? TotalSize,
    string? MachineIdentifier,
    string? Version,
    string? FriendlyName,
    string? MyPlexUsername,
    [property: JsonPropertyName("Directory")] List<PlexDirectory>? Directory,
    [property: JsonPropertyName("Metadata")] List<PlexMetadata>? Metadata);

/// <summary>A library section: <c>movie</c> or <c>show</c> (others aren't read).</summary>
public sealed record PlexDirectory(
    string? Key,
    string? Type,
    string? Title,
    [property: JsonPropertyName("Location")] List<PlexLocation>? Location);

public sealed record PlexLocation(string? Path);

/// <summary>A movie, show or episode, with the token owner's watch state.</summary>
public sealed record PlexMetadata(
    string? RatingKey,
    string? Type,
    string? Title,
    int? Year,
    string? Guid,
    [property: JsonPropertyName("Guid")] List<PlexGuid>? Guids,
    int? ViewCount,
    long? ViewOffset,
    long? LastViewedAt,
    double? UserRating,
    string? GrandparentRatingKey,
    string? GrandparentTitle,
    int? ParentIndex,
    int? Index,
    [property: JsonPropertyName("Media")] List<PlexMedia>? Media,
    [property: JsonPropertyName("Location")] List<PlexLocation>? Location);

public sealed record PlexGuid(string? Id);

public sealed record PlexMedia([property: JsonPropertyName("Part")] List<PlexPart>? Part);

public sealed record PlexPart(string? File, long? Size);

// ---- plex.tv (api/v2, JSON) ------------------------------------------------------------------------------------------

public sealed record PlexPin(long Id, string? Code, string? AuthToken, int? ExpiresIn, DateTime? ExpiresAt);

public sealed record PlexAccount(long Id, string? Uuid, string? Username, string? Title, string? Thumb)
{
    public string Name => !string.IsNullOrWhiteSpace(Title) ? Title! : Username ?? $"Plex user {Id}";
}

/// <summary>A device the account reaches; servers provide "server".</summary>
public sealed record PlexResource(
    string? Name,
    string? Product,
    string? ProductVersion,
    string? ClientIdentifier,
    string? Provides,
    string? AccessToken,
    bool Owned,
    string? SourceTitle,
    bool Presence,
    List<PlexConnection>? Connections)
{
    public bool IsServer => Provides?.Split(',').Contains("server") == true;
}

public sealed record PlexConnection(string? Protocol, string? Address, int? Port, string? Uri, bool Local, bool Relay,
    [property: JsonPropertyName("IPv6")] bool IPv6);

public sealed record PlexHomeUser(long Id, string? Uuid, string? Title, string? Username, bool Admin, bool Guest, bool Protected, string? Thumb);

/// <summary>Someone the owner shares a server with (plex.tv's shared_servers): their own token for it, when Plex gives it.</summary>
public sealed record PlexSharedUser(long UserId, string? Username, string? AccessToken);
