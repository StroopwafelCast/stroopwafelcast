using StroopwafelCast.Core.Network;
using System.Globalization;
using System.Net;
using System.Runtime.CompilerServices;
using System.Text.Json;

namespace StroopwafelCast.Core.Import.Plex;

/// <summary>
/// A Plex Media Server, read with one person's token (M11): its sections, and every movie, show and episode in them
/// with that person's watch state. Only ever reads. The token goes in the <c>X-Plex-Token</c> header, only to the server
/// whose <c>/identity</c> said it's the one chosen, and never along a redirect.
/// </summary>
public sealed class PlexServerClient
{
    public const int PageSize = 500;
    public static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(4);

    private readonly HttpClient _http;
    private readonly string _token;

    private PlexServerClient(HttpClient http, Uri baseUri, string token, string name)
    {
        _http = http;
        Base = baseUri;
        _token = token;
        Name = name;
    }

    public Uri Base { get; }
    public string Name { get; }

    /// <summary>The same server with someone else's token.</summary>
    public PlexServerClient As(string token) => new(_http, Base, token, Name);

    /// <summary>
    /// Where to try a server, best first, as Plex's own apps do: local before remote, its https (plex.direct) address
    /// before plain http, IPv4 before IPv6. Relays are left out (slow, and the server is usually nearby).
    /// </summary>
    public static IReadOnlyList<Uri> Candidates(PlexResource resource)
    {
        var list = new List<Uri>();
        foreach (var local in new[] { true, false })
        {
            var group = (resource.Connections ?? []).Where(c => !c.Relay && c.Local == local).OrderBy(c => c.IPv6 ? 1 : 0).ToList();
            foreach (var c in group)
                if (Uri.TryCreate(c.Uri, UriKind.Absolute, out var uri) && uri.Scheme is "https" or "http")
                    list.Add(new Uri(uri.GetLeftPart(UriPartial.Authority) + "/"));
            foreach (var c in group)
            {
                if (string.IsNullOrEmpty(c.Address) || c.Port is not > 0) continue;
                var host = c.Address.Contains(':') && !c.Address.StartsWith('[') ? $"[{c.Address}]" : c.Address;
                if (Uri.TryCreate($"http://{host}:{c.Port.Value.ToString(CultureInfo.InvariantCulture)}/", UriKind.Absolute, out var http))
                    list.Add(http);
            }
        }
        return [.. list.Distinct()];
    }

    /// <summary>
    /// Asks every candidate's <c>/identity</c> at once (no token) and takes the best that answers as
    /// <paramref name="machineId"/> (any Plex server when it's null: a typed address).
    /// </summary>
    public static async Task<PlexServerClient> ConnectAsync(HttpClient http, IReadOnlyList<Uri> candidates, string? machineId, string token,
        string name, CancellationToken ct)
    {
        if (candidates.Count == 0)
            throw new ImportException($"Plex doesn't know an address for {name}: enter it under Advanced.");
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(ProbeTimeout);
        var probes = candidates.Select(c => ProbeAsync(http, c, machineId, name, cts.Token)).ToList();

        string? lastError = null;
        foreach (var probe in probes)
        {
            try
            {
                var (found, _) = await probe;
                return new PlexServerClient(http, found, token, name);
            }
            catch (ImportException ex)
            {
                lastError = ex.Message;
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                lastError = null;
            }
        }
        ct.ThrowIfCancellationRequested();
        if (candidates.Count == 1)
            throw new ImportException(lastError ?? $"{candidates[0].Host} took too long to answer.");
        throw new ImportException($"StroopwafelCast can't reach {name} at {string.Join(", ", candidates.Select(c => c.Authority).Distinct())}: enter its address under Advanced.");
    }

    private static async Task<(Uri Base, PlexMediaContainer Identity)> ProbeAsync(HttpClient http, Uri candidate, string? machineId, string name, CancellationToken ct)
    {
        var url = new Uri(candidate, "identity");
        for (var hop = 0; ; hop++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.TryAddWithoutValidation("Accept", "application/json");
            HttpResponseMessage response;
            try
            {
                response = await http.SendAsync(request.MayGoHome(), HttpCompletionOption.ResponseHeadersRead, ct);
            }
            catch (HttpRequestException ex)
            {
                throw new ImportException($"Couldn't connect to {url.Host}: {ex.Message}", ex);
            }
            using (response)
            {
                // Anonymous, so a redirect (http → https behind a proxy) is followed; the token goes where it landed.
                if ((int)response.StatusCode is >= 300 and < 400 && response.Headers.Location is { } location && hop < 3)
                {
                    url = new Uri(url, location);
                    continue;
                }
                PlexMediaContainer? identity = null;
                if (response.IsSuccessStatusCode)
                {
                    try
                    {
                        await using var stream = await response.Content.ReadAsStreamAsync(ct);
                        identity = (await JsonSerializer.DeserializeAsync<PlexResponse>(stream, PlexJson.Options, ct))?.MediaContainer;
                    }
                    catch (JsonException) { }
                }
                if (identity?.MachineIdentifier is not { Length: > 0 } id)
                    throw new ImportException($"{url.Authority} doesn't look like a Plex server.");
                if (machineId is not null && id != machineId)
                    throw new ImportException($"{url.Authority} is another Plex server than {name}.");
                var path = url.AbsolutePath.EndsWith("/identity", StringComparison.OrdinalIgnoreCase) ? url.AbsolutePath[..^"identity".Length] : "/";
                return (new UriBuilder(url.Scheme, url.Host, url.Port, path).Uri, identity);
            }
        }
    }

    /// <summary>The server's name and version (and, for its owner's token, the owner's Plex name).</summary>
    public async Task<PlexMediaContainer> RootAsync(CancellationToken ct) =>
        await GetAsync("", ct) ?? throw new ImportException($"{Name} didn't say what it is.");

    public async Task<List<PlexDirectory>> SectionsAsync(CancellationToken ct) =>
        (await GetAsync("library/sections", ct))?.Directory ?? [];

    /// <summary>Every item of a <paramref name="type"/> (1 movie, 2 show, 4 episode) in a section, page by page.</summary>
    public async IAsyncEnumerable<PlexMetadata> ItemsAsync(string sectionKey, int type, [EnumeratorCancellation] CancellationToken ct)
    {
        for (var start = 0; ;)
        {
            var page = await GetAsync($"library/sections/{Uri.EscapeDataString(sectionKey)}/all?type={type.ToString(CultureInfo.InvariantCulture)}" +
                                      $"&includeGuids=1&X-Plex-Container-Start={start.ToString(CultureInfo.InvariantCulture)}" +
                                      $"&X-Plex-Container-Size={PageSize.ToString(CultureInfo.InvariantCulture)}", ct);
            var batch = page?.Metadata ?? [];
            foreach (var item in batch)
                yield return item;
            start += batch.Count;
            if (batch.Count == 0 || start >= (page?.TotalSize ?? page?.Size ?? 0))
                yield break;
        }
    }

    private async Task<PlexMediaContainer?> GetAsync(string relative, CancellationToken ct)
    {
        var url = new Uri(Base, relative);
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.TryAddWithoutValidation("Accept", "application/json");
        request.Headers.TryAddWithoutValidation("X-Plex-Product", PlexTv.Product);
        request.Headers.TryAddWithoutValidation("X-Plex-Token", _token);

        HttpResponseMessage response;
        try
        {
            response = await _http.SendAsync(request.MayGoHome(), HttpCompletionOption.ResponseHeadersRead, ct);
        }
        catch (HttpRequestException ex)
        {
            throw new ImportException($"Couldn't connect to {url.Host}: {ex.Message}", ex);
        }
        catch (TaskCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw new ImportException($"{Name} took too long to answer.", ex);
        }

        using (response)
        {
            if ((int)response.StatusCode is >= 300 and < 400)
                throw new ImportException($"{Name} sends its requests on to {response.Headers.Location?.GetLeftPart(UriPartial.Authority) ?? "elsewhere"}: enter that address under Advanced.");
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                throw new PlexUnauthorizedException($"{Name} didn't accept the sign-in.");
            if (response.StatusCode == HttpStatusCode.NotFound)
                return null;
            if (!response.IsSuccessStatusCode)
                throw new ImportException($"{Name} answered {(int)response.StatusCode}.");
            try
            {
                await using var stream = await response.Content.ReadAsStreamAsync(ct);
                return (await JsonSerializer.DeserializeAsync<PlexResponse>(stream, PlexJson.Options, ct))?.MediaContainer;
            }
            catch (JsonException ex)
            {
                throw new ImportException($"{Name} answered something that isn't JSON.", ex);
            }
        }
    }
}

/// <summary>The server refused a token (someone's access was taken away, or the sign-in ended).</summary>
public sealed class PlexUnauthorizedException(string message) : ImportException(message);
