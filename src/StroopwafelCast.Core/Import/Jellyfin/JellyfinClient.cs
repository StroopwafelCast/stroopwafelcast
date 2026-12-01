using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using StroopwafelCast.Core.Naming;

namespace StroopwafelCast.Core.Import.Jellyfin;

/// <summary>Who signed in (from the sign-in's answer): someone who isn't an administrator there only reaches their own history.</summary>
public sealed record JellyfinAccount(string Id, string Name, bool IsAdmin, DateTime? LastActivity, bool HasPicture);

/// <summary>
/// A sign-in at a Jellyfin or Emby server: where, which product, and the access token it gave for this install's
/// <paramref name="DeviceId"/>. Kept in memory only (<see cref="JellyfinSignIns"/>), never stored or logged.
/// </summary>
public sealed record JellyfinLogin(Uri Server, string Product, Version Version, string ServerName, string Token, string DeviceId,
    JellyfinAccount Account);

/// <summary>
/// Reads watch data from a Jellyfin or Emby server (M11), signed in with an account there (<see cref="SignInAsync"/>)
/// or with an admin's API key: the server, its users and libraries, then per user what they played, are resuming or
/// favourited. Only ever reads (signing out aside). The password is sent once, in the sign-in's body; the token or key
/// goes in a header (Jellyfin: <c>Authorization: MediaBrowser …Token="…"</c>, Emby: <c>X-Emby-Token</c>), never in a
/// URL, and nothing here logs: the HttpClient has no loggers, and callers name the host only.
/// </summary>
public sealed class JellyfinClient : IImportSource
{
    public const string HttpClientName = "import";
    public const int PageSize = 500;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        NumberHandling = JsonNumberHandling.AllowReadingFromString,
    };

    private const string ItemFields = "ProviderIds,Path,MediaSources";

    private readonly HttpClient _http;
    private readonly Uri _base;
    private readonly string _token;
    private readonly JellyfinLogin? _login;

    /// <param name="token">An API key, or a sign-in's access token (then <paramref name="login"/>).</param>
    private JellyfinClient(HttpClient http, Uri baseUri, string token, string product, Version version, string serverName, JellyfinLogin? login)
    {
        _http = http;
        _base = baseUri;
        _token = token;
        _login = login;
        Product = product;
        Version = version;
        ServerName = serverName;
    }

    /// <summary>"Jellyfin" or "Emby".</summary>
    public string Product { get; }
    public Version Version { get; }
    public bool IsJellyfin => Product == "Jellyfin";

    /// <summary>
    /// The server's base URL from what an admin types or pastes: "192.168.1.10:8096" gets http://, and a pasted web
    /// page ("…/web/#/home", "…/jellyfin/web/index.html") is cut back to the server, keeping a base path.
    /// </summary>
    public static Uri? ParseServer(string? input) => ImportAddress.Parse(input);

    /// <summary>The server from what an admin typed, connected and its key checked.</summary>
    public static Task<JellyfinClient> OpenAsync(HttpClient http, string url, string apiKey, CancellationToken ct) =>
        ConnectAsync(http, ParseServer(url) ?? throw new ImportException(AddressHint), apiKey, ct);

    public const string AddressHint = "Enter the server's address, like http://your-server:8096.";

    /// <summary>Checks the server and the key; the product decides how the key is sent and which item routes exist.</summary>
    public static async Task<JellyfinClient> ConnectAsync(HttpClient http, Uri server, string apiKey, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(apiKey))
            throw new ImportException("Enter the server's API key.");

        var found = await FindAsync(http, server, ct);
        var client = new JellyfinClient(http, found.Server, apiKey.Trim(), found.Product, found.Version, found.Name, null);

        // Public info answers anyone; this checks the key.
        _ = await client.GetAsync<JsonElement>("System/Info", ct);
        return client;
    }

    /// <summary>
    /// Signs in at the server an admin typed with an account there (<c>POST Users/AuthenticateByName</c>, as
    /// StroopwafelCast on this install's <paramref name="deviceId"/>, so the server lists one device and a new sign-in
    /// replaces the last). The password is only in that request's body.
    /// </summary>
    public static async Task<JellyfinLogin> SignInAsync(HttpClient http, string? url, string? username, string? password, string deviceId,
        CancellationToken ct)
    {
        var server = ParseServer(url) ?? throw new ImportException(AddressHint);
        if (string.IsNullOrWhiteSpace(username))
            throw new ImportException("Enter your username there.");

        var found = await FindAsync(http, server, ct);
        var jellyfin = found.Product == "Jellyfin";
        var signInUrl = new Uri(found.Server, "Users/AuthenticateByName");
        using var request = new HttpRequestMessage(HttpMethod.Post, signInUrl)
        {
            Content = JsonContent.Create(new SignInBody(username.Trim(), password ?? ""), options: JsonSerializerOptions.Default),
        };
        request.Headers.TryAddWithoutValidation("Accept", "application/json");
        request.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
        // Jellyfin wants the client and device in its Authorization header; Emby in X-Emby-Authorization.
        request.Headers.TryAddWithoutValidation(jellyfin ? "Authorization" : "X-Emby-Authorization", ClientHeader(jellyfin ? "MediaBrowser" : "Emby", deviceId, null));

        using var response = await SendAsync(http, request, ct);
        if ((int)response.StatusCode is >= 300 and < 400 && response.Headers.Location is { } location)
            throw new ImportException($"{found.Product} sends its requests on to {new Uri(signInUrl, location).GetLeftPart(UriPartial.Authority)}: enter that address.");
        if (response.StatusCode == HttpStatusCode.Unauthorized)
            throw new ImportException($"{found.Product} didn't accept that username and password.");
        if (response.StatusCode == HttpStatusCode.Forbidden)
            throw new ImportException($"{found.Product} refused the sign-in: is that account disabled there?");
        if (!response.IsSuccessStatusCode)
            throw new ImportException($"{found.Product} answered {(int)response.StatusCode}.");

        AuthResult? result;
        try
        {
            result = await response.Content.ReadFromJsonAsync<AuthResult>(Json, ct);
        }
        catch (JsonException ex)
        {
            throw new ImportException($"{found.Product} answered something that isn't JSON.", ex);
        }
        if (result is not { AccessToken.Length: > 0, User.Id: { } id } || result.User is not { } user)
            throw new ImportException($"{found.Product} didn't sign in: try again.");

        var account = new JellyfinAccount(id, user.Name ?? username.Trim(), user.Policy?.IsAdministrator == true, Utc(user.LastActivityDate),
            !string.IsNullOrEmpty(user.PrimaryImageTag));
        return new JellyfinLogin(found.Server, found.Product, found.Version, found.Name, result.AccessToken, deviceId, account);
    }

    /// <summary>A client for a sign-in made earlier (no requests yet: a sign-in ended there shows at the first one).</summary>
    public static JellyfinClient Resume(HttpClient http, JellyfinLogin login) =>
        new(http, login.Server, login.Token, login.Product, login.Version, login.ServerName, login);

    /// <summary>Ends the sign-in there (<c>POST Sessions/Logout</c>): its token stops working. Nothing for an API key.</summary>
    public async Task SignOutAsync(CancellationToken ct)
    {
        if (_login is null) return;
        using var request = Request(HttpMethod.Post, new Uri(_base, "Sessions/Logout"));
        using var response = await SendAsync(_http, request, ct);
        // Already signed out there (someone removed the device) is just as good.
        if (!response.IsSuccessStatusCode && response.StatusCode != HttpStatusCode.Unauthorized)
            throw new ImportException($"{Product} answered {(int)response.StatusCode}.");
    }

    public string ServerName { get; }

    private sealed record Found(Uri Server, string Product, Version Version, string Name);

    /// <summary>The server's public information: Jellyfin or Emby, its version and name, and where it really is.</summary>
    private static async Task<Found> FindAsync(HttpClient http, Uri server, CancellationToken ct)
    {
        // Anonymous, so redirects are followed here (http → https, a moved base path); a key or token never follows one.
        var publicUrl = new Uri(server, "System/Info/Public");
        var (info, finalUrl) = await GetAsync<PublicInfo>(http, publicUrl, null, ct);
        if (info is null)
            throw new ImportException("That doesn't look like a Jellyfin or Emby server.");
        if (finalUrl != publicUrl && finalUrl.AbsolutePath.EndsWith("/System/Info/Public", StringComparison.OrdinalIgnoreCase))
            server = new Uri(finalUrl, "../../");
        var product = info.ProductName?.Contains("Jellyfin", StringComparison.OrdinalIgnoreCase) == true ? "Jellyfin" : "Emby";
        var version = System.Version.TryParse(info.Version?.Split('-')[0], out var v) ? v : new Version(0, 0);
        return new Found(server, product, version, info.ServerName ?? server.Host);
    }

    private const string UserAgent = "StroopwafelCast/0.1";

    /// <summary>The client and device as Jellyfin and Emby want them, with the token once signed in.</summary>
    private static string ClientHeader(string scheme, string deviceId, string? token) =>
        $"{scheme} Client=\"{ImportClient.Product}\", Device=\"{ImportClient.Product}\", DeviceId=\"{deviceId}\", Version=\"{ImportClient.Version}\"" +
        (token is null ? "" : $", Token=\"{token}\"");

    /// <summary>How the key or token is sent: Jellyfin in its Authorization header (with the device once signed in), Emby as X-Emby-Token.</summary>
    private Dictionary<string, string> AuthHeaders() =>
        !IsJellyfin ? new() { ["X-Emby-Token"] = _token }
        : _login is { } login ? new() { ["Authorization"] = ClientHeader("MediaBrowser", login.DeviceId, _token) }
        : new() { ["Authorization"] = $"MediaBrowser Token=\"{_token}\"" };

    private HttpRequestMessage Request(HttpMethod method, Uri url)
    {
        var request = new HttpRequestMessage(method, url);
        request.Headers.TryAddWithoutValidation("Accept", "application/json");
        request.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
        foreach (var (name, value) in AuthHeaders())
            request.Headers.TryAddWithoutValidation(name, value);
        return request;
    }

    /// <summary>The people who have a picture there (from <see cref="ServerAsync"/>).</summary>
    private readonly HashSet<string> _pictures = new(StringComparer.Ordinal);

    public async Task<ImportServer> ServerAsync(CancellationToken ct)
    {
        // Signed in as someone who isn't an administrator there: only they are there, with the libraries they see.
        if (_login?.Account is { IsAdmin: false } me)
        {
            if (me.HasPicture)
                _pictures.Add(me.Id);
            return new ImportServer(Product, ServerName, Version.ToString(), _base.Host, [new ImportSourceUser(me.Id, me.Name, false, me.LastActivity)],
                await ViewsAsync(me.Id, ct));
        }

        var users = await GetAsync<List<UserDto>>("Users", ct) ?? [];
        foreach (var user in users.Where(u => u.Id is not null && !string.IsNullOrEmpty(u.PrimaryImageTag)))
            _pictures.Add(user.Id!);
        var folders = await GetAsync<List<VirtualFolderDto>>("Library/VirtualFolders", ct) ?? [];
        return new ImportServer(
            Product,
            ServerName,
            Version.ToString(),
            _base.Host,
            [.. users.Where(u => u.Id is not null).Select(u => new ImportSourceUser(u.Id!, u.Name ?? u.Id!, u.Policy?.IsAdministrator == true, Utc(u.LastActivityDate)))],
            [.. folders.Where(f => f.CollectionType is "movies" or "tvshows" or null or "mixed" or "homevideos")
                .Select(f => new ImportLibrary(f.Name ?? "", f.CollectionType, f.Locations ?? []))]);
    }

    /// <summary>The libraries someone sees (only shown, so a server without the route just shows none).</summary>
    private async Task<IReadOnlyList<ImportLibrary>> ViewsAsync(string userId, CancellationToken ct)
    {
        // Jellyfin 10.9 moved them to /UserViews?userId= too.
        var route = IsJellyfin && Version >= new Version(10, 9)
            ? $"UserViews?userId={Uri.EscapeDataString(userId)}"
            : $"Users/{Uri.EscapeDataString(userId)}/Views";
        try
        {
            var views = await GetAsync<ViewsPage>(route, ct);
            return [.. (views?.Items ?? []).Where(v => v.CollectionType is "movies" or "tvshows" or null or "mixed" or "homevideos")
                .Select(v => new ImportLibrary(v.Name ?? "", v.CollectionType, []))];
        }
        catch (ImportException)
        {
            return [];
        }
    }

    /// <summary>
    /// What one user played, is resuming and favourited (movies, episodes; favourite shows too), and their shows.
    /// Items they once played but marked unplayed aren't asked for: unplayed is their last word.
    /// </summary>
    public async Task<SourceUserData> UserDataAsync(ImportSourceUser user, string? pin, CancellationToken ct)
    {
        var userId = user.Id;
        var items = new Dictionary<string, ImportItem>();
        foreach (var (types, filter) in new[] { ("Movie,Episode", "IsPlayed"), ("Movie,Episode", "IsResumable"), ("Movie,Series,Episode", "IsFavorite") })
        {
            await foreach (var dto in PagesAsync(userId, $"IncludeItemTypes={types}&Filters={filter}&Fields={ItemFields}&EnableUserData=true", ct))
            {
                if (ToItem(dto) is { } item)
                    items.TryAdd(item.SourceId, item);
            }
        }

        var series = new Dictionary<string, ImportSeries>();
        await foreach (var dto in PagesAsync(userId, "IncludeItemTypes=Series&Fields=ProviderIds,Path&EnableUserData=false", ct))
            if (dto.Id is not null)
                series.TryAdd(dto.Id, new ImportSeries(dto.Id, dto.Name ?? "", dto.ProductionYear, Ids(dto.ProviderIds), dto.Path));

        return new SourceUserData([.. items.Values], series);
    }

    /// <summary>Their profile picture (Jellyfin and Emby: the user's Primary image), at most 512 pixels.</summary>
    public Task<byte[]?> PictureAsync(ImportSourceUser user, CancellationToken ct) =>
        _pictures.Contains(user.Id)
            ? ImportPictures.DownloadAsync(_http, new Uri(_base, $"Users/{Uri.EscapeDataString(user.Id)}/Images/Primary?maxWidth=512&quality=90"),
                AuthHeaders(), ct)
            : Task.FromResult<byte[]?>(null);

    private async IAsyncEnumerable<ItemDto> PagesAsync(string userId, string query, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        // Jellyfin 10.9 moved user items to /Items?userId=; Emby and older Jellyfin have /Users/{id}/Items.
        var route = IsJellyfin && Version >= new Version(10, 9)
            ? $"Items?userId={Uri.EscapeDataString(userId)}&"
            : $"Users/{Uri.EscapeDataString(userId)}/Items?";
        for (var start = 0; ;)
        {
            var page = await GetAsync<ItemsPage>($"{route}Recursive=true&{query}&EnableImages=false&StartIndex={start}&Limit={PageSize}", ct);
            var batch = page?.Items ?? [];
            foreach (var item in batch)
                yield return item;
            start += batch.Count;
            if (batch.Count == 0 || start >= (page?.TotalRecordCount ?? 0))
                yield break;
        }
    }

    private static ImportItem? ToItem(ItemDto dto)
    {
        if (dto.Id is null) return null;
        var kind = dto.Type switch
        {
            "Movie" => ImportItemKind.Movie,
            "Episode" => ImportItemKind.Episode,
            "Series" => ImportItemKind.Series,
            _ => (ImportItemKind?)null,
        };
        if (kind is null) return null;

        var user = dto.UserData;
        var data = new WatchData(
            user?.Played == true,
            Math.Max(0, user?.PlayCount ?? 0),
            Utc(user?.LastPlayedDate),
            Math.Max(0, user?.PlaybackPositionTicks ?? 0),
            user?.IsFavorite == true);
        var files = (dto.MediaSources ?? [])
            .Where(s => !string.IsNullOrEmpty(s.Path))
            .Select(s => new ImportFile(s.Path!, s.Size))
            .ToList();
        if (files.Count == 0 && kind is not ImportItemKind.Series && !string.IsNullOrEmpty(dto.Path))
            files.Add(new ImportFile(dto.Path, null));

        return new ImportItem(
            kind.Value,
            dto.Id,
            dto.Name ?? "",
            dto.ProductionYear,
            Ids(dto.ProviderIds),
            files,
            data,
            dto.SeriesId,
            dto.SeriesName,
            dto.ParentIndexNumber,
            dto.IndexNumber,
            dto.Path);
    }

    private static ProviderIds Ids(Dictionary<string, string?>? ids)
    {
        if (ids is null) return ProviderIds.None;
        string? Get(string key) => ids.FirstOrDefault(p => string.Equals(p.Key, key, StringComparison.OrdinalIgnoreCase)).Value?.Trim();
        static int? Int(string? s) => int.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n > 0 ? n : null;
        var imdb = Get("Imdb");
        return new ProviderIds(string.IsNullOrEmpty(imdb) ? null : imdb, Int(Get("Tmdb")), Int(Get("Tvdb")));
    }

    private static DateTime? Utc(DateTime? value) => value is not { } v ? null
        : v.Kind switch
        {
            DateTimeKind.Utc => v,
            DateTimeKind.Local => v.ToUniversalTime(),
            _ => DateTime.SpecifyKind(v, DateTimeKind.Utc),
        };

    private async Task<T?> GetAsync<T>(string relative, CancellationToken ct) => (await GetAsync<T>(_http, new Uri(_base, relative), this, ct)).Value;

    /// <summary>A GET and its JSON, and the URL it came from after redirects (only without a key or token: see FindAsync).</summary>
    private static async Task<(T? Value, Uri Url)> GetAsync<T>(HttpClient http, Uri url, JellyfinClient? auth, CancellationToken ct)
    {
        for (var hop = 0; ; hop++)
        {
            using var request = auth?.Request(HttpMethod.Get, url) ?? new HttpRequestMessage(HttpMethod.Get, url);
            if (auth is null)
            {
                request.Headers.TryAddWithoutValidation("Accept", "application/json");
                request.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
            }

            using (var response = await SendAsync(http, request, ct))
            {
                if ((int)response.StatusCode is >= 300 and < 400 && response.Headers.Location is { } location)
                {
                    var next = new Uri(url, location);
                    if (auth is not null)
                        throw new ImportException($"{auth.Product} sends its requests on to {next.GetLeftPart(UriPartial.Authority)}: enter that address.");
                    if (hop >= 5)
                        throw new ImportException($"{url.Host} redirects too often.");
                    url = next;
                    continue;
                }
                return (await ReadAsync<T>(response, url, auth, ct), url);
            }
        }
    }

    private static async Task<HttpResponseMessage> SendAsync(HttpClient http, HttpRequestMessage request, CancellationToken ct)
    {
        var host = request.RequestUri!.Host;
        try
        {
            return await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        }
        catch (HttpRequestException ex)
        {
            throw new ImportException($"Couldn't connect to {host}: {ex.Message}", ex);
        }
        catch (TaskCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw new ImportException($"{host} took too long to answer.", ex);
        }
    }

    private static async Task<T?> ReadAsync<T>(HttpResponseMessage response, Uri url, JellyfinClient? auth, CancellationToken ct)
    {
        var product = auth?.Product ?? "The server";
        if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            throw new ImportException(auth is null ? $"{url.Host} wants a sign-in for its public information: is this a Jellyfin or Emby server?"
                : auth._login is not null ? $"{product} ended the sign-in: sign in again."
                : $"{product} didn't accept the API key.");
        if (response.StatusCode == HttpStatusCode.NotFound)
            return auth is null ? default : throw new ImportException($"{product} doesn't know {url.AbsolutePath}: is it a recent version?");
        if (!response.IsSuccessStatusCode)
            throw new ImportException($"{product} answered {(int)response.StatusCode}.");

        try
        {
            await using var stream = await response.Content.ReadAsStreamAsync(ct);
            return await JsonSerializer.DeserializeAsync<T>(stream, Json, ct);
        }
        catch (JsonException ex)
        {
            throw new ImportException(auth is null ? "That doesn't look like a Jellyfin or Emby server." : $"{product} answered something that isn't JSON.", ex);
        }
    }

    // ---- What the servers send (PascalCase; read case-insensitively and leniently) ----------------------------------

    private sealed record PublicInfo(string? ServerName, string? Version, string? ProductName, string? Id);

    private sealed record UserDto(string? Id, string? Name, UserPolicy? Policy, DateTime? LastActivityDate, string? PrimaryImageTag);

    private sealed record UserPolicy(bool IsAdministrator);

    private sealed record VirtualFolderDto(string? Name, string? CollectionType, List<string>? Locations);

    private sealed record ItemsPage(List<ItemDto>? Items, int TotalRecordCount);

    private sealed record ViewsPage(List<ViewDto>? Items);

    private sealed record ViewDto(string? Name, string? CollectionType);

    /// <summary>The sign-in's body, sent with these names (PascalCase).</summary>
    private sealed record SignInBody(string Username, string Pw);

    private sealed record AuthResult(UserDto? User, string? AccessToken);

    private sealed record ItemDto(
        string? Id,
        string? Name,
        string? Type,
        string? Path,
        int? ProductionYear,
        Dictionary<string, string?>? ProviderIds,
        string? SeriesId,
        string? SeriesName,
        int? ParentIndexNumber,
        int? IndexNumber,
        List<MediaSourceDto>? MediaSources,
        UserDataDto? UserData);

    private sealed record MediaSourceDto(string? Path, long? Size);

    private sealed record UserDataDto(bool Played, int PlayCount, long PlaybackPositionTicks, DateTime? LastPlayedDate, bool IsFavorite);
}
