using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Xml.Linq;
using StroopwafelCast.Core.Configuration;
using Microsoft.Extensions.Options;

namespace StroopwafelCast.Core.Import.Plex;

/// <summary>
/// plex.tv, for the import's "Sign in with Plex" (M11): the PIN sign-in, the account, the servers it reaches, and the
/// people on an owned server with their own tokens (friends from <c>shared_servers</c>; Plex Home members by
/// switching). Tokens go in the <c>X-Plex-Token</c> header, never in a URL; the HttpClient has no loggers. Plex shows
/// us as one "StroopwafelCast" device per install: the client id is made once and kept in <c>data/import</c>.
/// </summary>
public sealed class PlexTv
{
    public const string Product = ImportClient.Product;

    private static readonly string AppVersion = ImportClient.Version;

    private readonly IHttpClientFactory _http;
    private readonly Uri _base;
    private readonly string _authUrl;
    private readonly InstallId _clientId;

    public PlexTv(IHttpClientFactory http, IOptions<StroopwafelCastOptions> options, StroopwafelCastPaths paths)
    {
        _http = http;
        var import = options.Value.Import;
        _base = new Uri(import.PlexTvUrl.TrimEnd('/') + "/");
        _authUrl = import.PlexAuthUrl;
        _clientId = new InstallId(Path.Combine(paths.DataDir, "import", "plex-client-id"));
    }

    /// <summary>This install's <c>X-Plex-Client-Identifier</c>: made once, then the same across restarts.</summary>
    public string ClientId => _clientId.Value;

    // ---- Sign-in ----------------------------------------------------------------------------------------------------

    public async Task<PlexPin> CreatePinAsync(CancellationToken ct)
    {
        using var response = await SendAsync(HttpMethod.Post, "api/v2/pins?strong=true", null, ct);
        var pin = await ReadJsonAsync<PlexPin>(response, ct);
        return pin is { Id: > 0, Code.Length: > 0 } ? pin : throw new ImportException("plex.tv didn't start a sign-in: try again.");
    }

    /// <summary>The PIN as it stands (its <c>authToken</c> once someone signed in), or null when plex.tv forgot it.</summary>
    public async Task<PlexPin?> PinAsync(long id, CancellationToken ct)
    {
        using var response = await SendAsync(HttpMethod.Get, $"api/v2/pins/{id.ToString(CultureInfo.InvariantCulture)}", null, ct);
        if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone) return null;
        return await ReadJsonAsync<PlexPin>(response, ct);
    }

    /// <summary>Plex's sign-in page for a PIN; after it, plex.tv sends the browser to <paramref name="forwardUrl"/>.</summary>
    public string AuthUrl(string code, string? forwardUrl)
    {
        var query = $"clientID={Uri.EscapeDataString(ClientId)}&code={Uri.EscapeDataString(code)}" +
                    $"&{Uri.EscapeDataString("context[device][product]")}={Uri.EscapeDataString(Product)}";
        if (forwardUrl is not null)
            query += $"&forwardUrl={Uri.EscapeDataString(forwardUrl)}";
        return $"{_authUrl}#?{query}";
    }

    public async Task<PlexAccount> AccountAsync(string token, CancellationToken ct)
    {
        using var response = await SendAsync(HttpMethod.Get, "api/v2/user", token, ct);
        return await ReadJsonAsync<PlexAccount>(response, ct) ?? throw new ImportException("plex.tv didn't say who signed in.");
    }

    /// <summary>The servers the account reaches, with their connections and the account's token for each.</summary>
    public async Task<List<PlexResource>> ServersAsync(string token, CancellationToken ct)
    {
        using var response = await SendAsync(HttpMethod.Get, "api/v2/resources?includeHttps=1&includeRelay=1&includeIPv6=1", token, ct);
        return [.. (await ReadJsonAsync<List<PlexResource>>(response, ct) ?? []).Where(r => r.IsServer && !string.IsNullOrEmpty(r.ClientIdentifier))];
    }

    public async Task SignOutAsync(string token, CancellationToken ct)
    {
        using var response = await SendAsync(HttpMethod.Delete, "api/v2/users/signout", token, ct);
    }

    // ---- The people on an owned server --------------------------------------------------------------------------------

    /// <summary>The owner's Plex Home (empty without one). The owner is among them as <c>admin</c>.</summary>
    public async Task<List<PlexHomeUser>> HomeUsersAsync(string token, CancellationToken ct)
    {
        using var response = await SendAsync(HttpMethod.Get, "api/v2/home/users", token, ct);
        if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Forbidden or HttpStatusCode.BadRequest) return [];
        var json = await ReadJsonAsync<JsonElement>(response, ct);
        var list = json.ValueKind == JsonValueKind.Array ? json
            : json.ValueKind == JsonValueKind.Object && json.TryGetProperty("users", out var users) ? users : default;
        return list.ValueKind == JsonValueKind.Array ? list.Deserialize<List<PlexHomeUser>>(PlexJson.Options) ?? [] : [];
    }

    /// <summary>
    /// The people the owner shares <paramref name="machineId"/> with, each with their own token for it (only the
    /// owner's token gets these). Plex took the tokens out in March 2026 and put them back: one may be missing.
    /// </summary>
    public async Task<List<PlexSharedUser>> SharedUsersAsync(string token, string machineId, CancellationToken ct)
    {
        using var response = await SendAsync(HttpMethod.Get, $"api/servers/{Uri.EscapeDataString(machineId)}/shared_servers", token, ct, xml: true);
        if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Forbidden) return [];
        var xml = await ReadXmlAsync(response, ct);
        return [.. xml.Descendants("SharedServer")
            .Select(s => new PlexSharedUser(
                long.TryParse((string?)s.Attribute("userID"), NumberStyles.None, CultureInfo.InvariantCulture, out var id) ? id : 0,
                (string?)s.Attribute("username"),
                (string?)s.Attribute("accessToken") is { Length: > 0 } access ? access : null))
            .Where(s => s.UserId > 0)];
    }

    /// <summary>The owner's friends' pictures (plex.tv's <c>/api/users</c>), by their plex.tv id.</summary>
    public async Task<Dictionary<long, string>> FriendPicturesAsync(string token, CancellationToken ct)
    {
        using var response = await SendAsync(HttpMethod.Get, "api/users", token, ct, xml: true);
        if (!response.IsSuccessStatusCode) return [];
        var xml = await ReadXmlAsync(response, ct);
        var pictures = new Dictionary<long, string>();
        foreach (var user in xml.Descendants("User"))
            if (long.TryParse((string?)user.Attribute("id"), NumberStyles.None, CultureInfo.InvariantCulture, out var id)
                && (string?)user.Attribute("thumb") is { Length: > 0 } thumb)
                pictures.TryAdd(id, thumb);
        return pictures;
    }

    /// <summary>Switches to a Plex Home member: a token for them on plex.tv (servers refuse it: see <see cref="ServersAsync"/>).</summary>
    public async Task<string> SwitchAsync(string token, long homeUserId, string? pin, string name, CancellationToken ct)
    {
        var path = $"api/home/users/{homeUserId.ToString(CultureInfo.InvariantCulture)}/switch";
        if (pin is not null) path += $"?pin={Uri.EscapeDataString(pin)}";
        using var response = await SendAsync(HttpMethod.Post, path, token, ct, xml: true);
        if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.UnprocessableEntity)
            throw new ImportException(pin is null ? $"{name} has a PIN: enter it next to their name." : $"Plex didn't accept {name}'s PIN.");
        var xml = await ReadXmlAsync(response, ct);
        var root = xml.Root;
        return (string?)root?.Attribute("authenticationToken") ?? (string?)root?.Attribute("authToken")
            ?? throw new ImportException($"plex.tv didn't switch to {name}.");
    }

    // ---- HTTP ---------------------------------------------------------------------------------------------------------

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string relative, string? token, CancellationToken ct, bool xml = false)
    {
        using var request = new HttpRequestMessage(method, new Uri(_base, relative));
        request.Headers.TryAddWithoutValidation("Accept", xml ? "application/xml" : "application/json");
        request.Headers.TryAddWithoutValidation("X-Plex-Product", Product);
        request.Headers.TryAddWithoutValidation("X-Plex-Version", AppVersion);
        request.Headers.TryAddWithoutValidation("X-Plex-Client-Identifier", ClientId);
        request.Headers.TryAddWithoutValidation("X-Plex-Platform", "Web");
        request.Headers.TryAddWithoutValidation("X-Plex-Device", Product);
        request.Headers.TryAddWithoutValidation("X-Plex-Device-Name", Product);
        if (token is not null)
            request.Headers.TryAddWithoutValidation("X-Plex-Token", token);

        HttpResponseMessage response;
        try
        {
            response = await _http.CreateClient(Jellyfin.JellyfinClient.HttpClientName).SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        }
        catch (HttpRequestException ex)
        {
            throw new ImportException($"Couldn't reach plex.tv: {ex.Message}", ex);
        }
        catch (TaskCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw new ImportException("plex.tv took too long to answer.", ex);
        }

        if ((int)response.StatusCode is >= 300 and < 400)
        {
            response.Dispose();
            throw new ImportException("plex.tv sent the request elsewhere: try again later.");
        }
        if (response.StatusCode == HttpStatusCode.TooManyRequests)
        {
            response.Dispose();
            throw new ImportException("plex.tv is busy: try again in a minute.");
        }
        return response;
    }

    private static void Check(HttpResponseMessage response)
    {
        if (response.StatusCode == HttpStatusCode.Unauthorized)
            throw new ImportException("plex.tv didn't accept the sign-in: sign in with Plex again.");
        if (!response.IsSuccessStatusCode)
            throw new ImportException($"plex.tv answered {(int)response.StatusCode}.");
    }

    private static async Task<T?> ReadJsonAsync<T>(HttpResponseMessage response, CancellationToken ct)
    {
        Check(response);
        try
        {
            await using var stream = await response.Content.ReadAsStreamAsync(ct);
            return await JsonSerializer.DeserializeAsync<T>(stream, PlexJson.Options, ct);
        }
        catch (JsonException ex)
        {
            throw new ImportException("plex.tv answered something that isn't JSON.", ex);
        }
    }

    private static async Task<XDocument> ReadXmlAsync(HttpResponseMessage response, CancellationToken ct)
    {
        Check(response);
        try
        {
            await using var stream = await response.Content.ReadAsStreamAsync(ct);
            return await XDocument.LoadAsync(stream, LoadOptions.None, ct);
        }
        catch (System.Xml.XmlException ex)
        {
            throw new ImportException("plex.tv answered something that isn't XML.", ex);
        }
    }
}
