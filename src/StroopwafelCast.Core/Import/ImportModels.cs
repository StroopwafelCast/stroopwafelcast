using StroopwafelCast.Core.Network;
using StroopwafelCast.Core.Naming;

namespace StroopwafelCast.Core.Import;

/// <summary>Something about the other server the admin should see ("Jellyfin didn't accept the API key.").</summary>
public class ImportException(string message, Exception? inner = null) : Exception(message, inner);

public enum ImportItemKind
{
    Movie,
    Series,
    Episode,
}

/// <summary>One person's state for one item on the other server. Times are UTC.</summary>
public sealed record WatchData(bool Played, int PlayCount, DateTime? LastPlayedAt, long PositionTicks, bool IsFavorite);

/// <summary>A file the other server plays the item from, as it sees it (its own mount) and its size.</summary>
public sealed record ImportFile(string Path, long? Size);

/// <summary>
/// A movie, show or episode on the other server with someone's watch data, whatever the server: Jellyfin, Emby or
/// Plex. Episodes name their show (<see cref="SeriesSourceId"/>, looked up in the source's shows).
/// </summary>
public sealed record ImportItem(
    ImportItemKind Kind,
    string SourceId,
    string Title,
    int? Year,
    ProviderIds Ids,
    IReadOnlyList<ImportFile> Files,
    WatchData Data,
    string? SeriesSourceId = null,
    string? SeriesTitle = null,
    int? Season = null,
    int? Episode = null,
    string? Path = null);

/// <summary>A show on the other server: its ids and folder, so its episodes can be matched by number.</summary>
public sealed record ImportSeries(string SourceId, string Title, int? Year, ProviderIds Ids, string? Path);

/// <summary>Who someone is on a Plex server: its owner, a member of the owner's Plex Home, or a friend it's shared with.</summary>
public enum ImportUserKind
{
    Owner,
    Home,
    Friend,
}

/// <param name="Kind">Plex only.</param>
/// <param name="NeedsPin">A Plex Home member with a PIN: their history is only read with it.</param>
/// <param name="Unavailable">Why this person can't be imported (Plex doesn't hand out their access).</param>
public sealed record ImportSourceUser(
    string Id,
    string Name,
    bool IsAdmin,
    DateTime? LastActivity,
    ImportUserKind? Kind = null,
    bool NeedsPin = false,
    string? Unavailable = null);

public sealed record ImportLibrary(string Name, string? Type, IReadOnlyList<string> Paths);

/// <summary>What connecting found: the product ("Jellyfin", "Emby"), the server's name and version, users and libraries.</summary>
public sealed record ImportServer(
    string Product,
    string Name,
    string Version,
    string Host,
    IReadOnlyList<ImportSourceUser> Users,
    IReadOnlyList<ImportLibrary> Libraries);

/// <summary>Everything one person on the other server has watched, resumed or favourited, and the shows it's in.</summary>
public sealed record SourceUserData(IReadOnlyList<ImportItem> Items, IReadOnlyDictionary<string, ImportSeries> Series);

/// <summary>
/// The other server, connected: Jellyfin, Emby or Plex, by a sign-in or a key or token. Only ever reads.
/// </summary>
public interface IImportSource
{
    Task<ImportServer> ServerAsync(CancellationToken ct);

    /// <param name="pin">The person's Plex Home PIN, when they need one.</param>
    Task<SourceUserData> UserDataAsync(ImportSourceUser user, string? pin, CancellationToken ct);

    /// <summary>Their picture there (any image format), or null without one. Never fails the import: null then too.</summary>
    Task<byte[]?> PictureAsync(ImportSourceUser user, CancellationToken ct);
}

/// <summary>Pictures from the other server or plex.tv: small, an image, and a missing one is simply none.</summary>
public static class ImportPictures
{
    public const int MaxBytes = 10 * 1024 * 1024;

    /// <summary>
    /// A picture from <paramref name="url"/> with <paramref name="headers"/> (the server's key: then never along a
    /// redirect), or without any (plex.tv's avatars: redirects followed). Null when there's none or it isn't a picture.
    /// </summary>
    public static async Task<byte[]?> DownloadAsync(HttpClient http, Uri url, IReadOnlyDictionary<string, string>? headers, CancellationToken ct)
    {
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(20));
            for (var hop = 0; hop < 4; hop++)
            {
                if (url.Scheme is not ("http" or "https")) return null;
                using var request = new HttpRequestMessage(HttpMethod.Get, url);
                request.Headers.TryAddWithoutValidation("Accept", "image/*");
                foreach (var (name, value) in headers ?? new Dictionary<string, string>())
                    request.Headers.TryAddWithoutValidation(name, value);
                request.MayGoHome(headers is { Count: > 0 }); // the server itself; an avatar's address comes from plex.tv
                using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cts.Token);
                if ((int)response.StatusCode is >= 300 and < 400 && response.Headers.Location is { } location)
                {
                    if (headers is { Count: > 0 }) return null;
                    url = new Uri(url, location);
                    continue;
                }
                if (!response.IsSuccessStatusCode || response.Content.Headers.ContentType?.MediaType?.StartsWith("image/", StringComparison.OrdinalIgnoreCase) != true)
                    return null;
                if (response.Content.Headers.ContentLength > MaxBytes) return null;
                await using var stream = await response.Content.ReadAsStreamAsync(cts.Token);
                using var buffer = new MemoryStream();
                var chunk = new byte[81920];
                int read;
                while ((read = await stream.ReadAsync(chunk, cts.Token)) > 0)
                {
                    buffer.Write(chunk, 0, read);
                    if (buffer.Length > MaxBytes) return null;
                }
                return buffer.Length > 0 ? buffer.ToArray() : null;
            }
            return null;
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException && !ct.IsCancellationRequested)
        {
            return null;
        }
    }
}
