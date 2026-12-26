using System.Net;
using System.Text.Json;
using System.Threading.RateLimiting;
using StroopwafelCast.Core.Configuration;
using StroopwafelCast.Core.Metadata;
using StroopwafelCast.Core.Import;
using Microsoft.Extensions.Options;

namespace StroopwafelCast.Core.Music.Online;

/// <summary>An online source failed (network, 5xx, rate limited): the lookup stops and is tried again later.</summary>
public sealed class MusicInfoUnavailableException(string message) : Exception(message);

/// <summary>A MusicBrainz artist as search and lookup give it.</summary>
public sealed record MbArtist(
    string Id,
    string Name,
    string? Country,
    string? Type,
    int? BeginYear,
    int? EndYear,
    IReadOnlyList<string> Aliases,
    IReadOnlyList<(string Name, int Count)> Genres,
    string? WikidataId);

public sealed record DeezerArtist(long Id, string Name, string? Picture, int Fans);

public sealed record WikiInfo(string? ImageFile, IReadOnlyDictionary<string, string> Sitelinks);

public sealed record WikiSummary(string Extract, string Url);

/// <summary>A song's record on LRCLIB: synced lyrics as LRC, plain lyrics, or neither for an instrumental.</summary>
public sealed record LrclibRecord(long Id, string Title, string Artist, string? Album, double DurationSeconds, bool Instrumental, string? Plain, string? Synced);

/// <summary>
/// The HTTP side of music lookups: one named client without loggers (nothing logs a URL), the app as User-Agent, no
/// keys. MusicBrainz is held to its one request a second for the whole app. LRCLIB's address is
/// <see cref="MetadataSettings.Lrclib"/> (lrclib.net without <paramref name="settings"/>).
/// </summary>
public sealed class MusicInfoClients(
    IHttpClientFactory http, IOptions<StroopwafelCastOptions> options, MetadataSettingsStore? settings = null, TimeProvider? time = null)
{
    public const string HttpClientName = "music-info";

    private MusicInfoOptions Options => options.Value.MusicInfo;

    /// <summary>
    /// What every request says it is: the app, its version and the app's contact (MusicBrainz and Wikimedia ask for
    /// all three; without a contact MusicBrainz puts a client in its shared anonymous bucket, which answers mostly 503).
    /// </summary>
    public string UserAgent => UserAgentFor(Options.Contact);

    public static string UserAgentFor(string? contact) =>
        string.IsNullOrWhiteSpace(contact) ? $"StroopwafelCast/{ImportClient.Version}" : $"StroopwafelCast/{ImportClient.Version} ( {contact.Trim()} )";

    private readonly Lazy<RateLimiter> _musicBrainzLimit = new(() => new TokenBucketRateLimiter(new TokenBucketRateLimiterOptions
    {
        TokenLimit = 1,
        TokensPerPeriod = 1,
        ReplenishmentPeriod = TimeSpan.FromSeconds(1 / Math.Max(0.01, options.Value.MusicInfo.MusicBrainzPerSecond)),
        QueueLimit = 1000,
        QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
        AutoReplenishment = true,
    }));

    // ---- MusicBrainz --------------------------------------------------------------------------------------------------

    /// <summary>
    /// The waits between tries of a refused request, 69 seconds in all. MusicBrainz refuses about half of all requests
    /// at busy times, however slowly we ask, and an artist takes 4 requests or more: with few tries most artists fail.
    /// </summary>
    public static readonly IReadOnlyList<TimeSpan> MusicBrainzBackoff =
        new[] { 1, 1, 2, 2, 3, 5, 5, 10, 10, 15, 15 }.Select(s => TimeSpan.FromSeconds(s)).ToArray();

    /// <summary>Artists whose name or alias is this name (MusicBrainz's search, best first).</summary>
    public async Task<List<MbArtist>> SearchArtistsAsync(string name, CancellationToken ct)
    {
        var q = Lucene(name);
        using var doc = await MusicBrainzAsync($"artist?query={Query($"artist:\"{q}\" OR alias:\"{q}\"")}&limit=10&fmt=json", ct);
        return doc is null ? [] : Items(doc.RootElement, "artists").Select(ParseArtist).ToList();
    }

    /// <summary>
    /// Whether this artist has a release group (an album, a single) or else a recording (a song) titled like one of
    /// these (<see cref="ArtistMatcher.Overlaps"/>): how we know a name is them.
    /// </summary>
    public async Task<bool> KnowsAsync(string artistId, IReadOnlyList<string> titles, CancellationToken ct)
    {
        var search = ArtistMatcher.SearchTitles(titles);
        if (search.Count == 0) return false;
        foreach (var (path, field, list) in new[] { ("release-group", "releasegroup", "release-groups"), ("recording", "recording", "recordings") })
        {
            var any = string.Join(" OR ", search.Select(t => $"{field}:\"{Lucene(t)}\""));
            using var doc = await MusicBrainzAsync($"{path}?query={Query($"arid:{artistId} AND ({any})")}&limit=50&fmt=json", ct);
            if (doc is not null && ArtistMatcher.Overlaps(Items(doc.RootElement, list).Select(x => Str(x, "title")).OfType<string>(), titles))
                return true;
        }
        return false;
    }

    /// <summary>An artist with aliases, genres and their Wikidata link.</summary>
    public async Task<MbArtist?> ArtistAsync(string id, CancellationToken ct)
    {
        using var doc = await MusicBrainzAsync($"artist/{id}?inc=aliases+genres+url-rels&fmt=json", ct);
        return doc is null ? null : ParseArtist(doc.RootElement);
    }

    /// <summary>The release group of an album by this artist (exact title key), for its cover.</summary>
    public async Task<IReadOnlyList<string>> ReleaseGroupsAsync(string artistId, string title, CancellationToken ct)
    {
        using var doc = await MusicBrainzAsync($"release-group?query={Query($"arid:{artistId} AND releasegroup:\"{Lucene(title)}\"")}&limit=10&fmt=json", ct);
        if (doc is null) return [];
        var key = MusicNaming.Key(title);
        return Items(doc.RootElement, "release-groups").Where(rg => Str(rg, "title") is { } t && MusicNaming.Key(t) == key)
            .Select(rg => Str(rg, "id")).OfType<string>().ToList();
    }

    /// <summary>
    /// Whether the Cover Art Archive has a front cover for this release group: true or false, or null when it couldn't
    /// say (down, slow). MusicBrainz knows many release groups the archive has nothing for, and a front-500 link to one
    /// of those answers 404 forever.
    /// </summary>
    public async Task<bool?> HasFrontCoverAsync(string releaseGroupId, CancellationToken ct)
    {
        try
        {
            var (status, doc) = await GetJsonAsync(new Uri(new Uri(Options.CoverArtUrl), $"release-group/{releaseGroupId}"), ct);
            using (doc)
            {
                if (doc is not null)
                    return Items(doc.RootElement, "images").Any(i => i.TryGetProperty("front", out var front) && front.ValueKind == JsonValueKind.True);
                return status == HttpStatusCode.NotFound ? false : null;
            }
        }
        catch (MusicInfoUnavailableException)
        {
            return null;
        }
    }

    private async Task<JsonDocument?> MusicBrainzAsync(string pathAndQuery, CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            using (var lease = await _musicBrainzLimit.Value.AcquireAsync(1, ct))
            {
                if (!lease.IsAcquired) throw new MusicInfoUnavailableException("MusicBrainz is busy.");
            }
            var (status, doc) = await GetJsonAsync(new Uri(new Uri(Options.MusicBrainzUrl), pathAndQuery), ct);
            // 503: we're too fast, or (mostly) MusicBrainz refuses requests from everyone for a moment ("global",
            // "search-shed", retry-after 0 or 1; the same request answers seconds later): try again, slower each time.
            if (status is HttpStatusCode.ServiceUnavailable or HttpStatusCode.TooManyRequests && attempt < MusicBrainzBackoff.Count)
            {
                await Task.Delay(MusicBrainzBackoff[attempt], time ?? TimeProvider.System, ct);
                continue;
            }
            return Checked(status, doc, "MusicBrainz");
        }
    }

    private static MbArtist ParseArtist(JsonElement a)
    {
        var life = a.TryGetProperty("life-span", out var l) ? l : default;
        string? wikidata = null;
        foreach (var rel in Items(a, "relations"))
        {
            if (Str(rel, "type") != "wikidata" || !rel.TryGetProperty("url", out var url)) continue;
            var resource = Str(url, "resource");
            if (resource?.LastIndexOf('/') is { } slash and >= 0) wikidata = resource[(slash + 1)..];
        }
        return new MbArtist(
            Str(a, "id") ?? "",
            Str(a, "name") ?? "",
            Str(a, "country"),
            Str(a, "type"),
            Year(life.ValueKind == JsonValueKind.Object ? Str(life, "begin") : null),
            Year(life.ValueKind == JsonValueKind.Object ? Str(life, "end") : null),
            Items(a, "aliases").Select(x => Str(x, "name")).OfType<string>().Distinct().ToList(),
            Items(a, "genres").Select(g => (Str(g, "name") ?? "", g.TryGetProperty("count", out var c) && c.TryGetInt32(out var n) ? n : 0))
                .Where(g => g.Item1.Length > 0).ToList(),
            wikidata);
    }

    private static int? Year(string? date) => date is { Length: >= 4 } && int.TryParse(date[..4], out var y) ? y : null;

    /// <summary>A phrase inside Lucene quotes: backslashes and quotes escaped.</summary>
    private static string Lucene(string text) => text.Replace("\\", "\\\\").Replace("\"", "\\\"");

    /// <summary>A query string value (a title's <c>&amp;</c>, <c>#</c> or <c>+</c> would otherwise end or change it).</summary>
    private static string Query(string value) => Uri.EscapeDataString(value);

    // ---- Wikidata and Wikipedia ---------------------------------------------------------------------------------------

    /// <summary>An item's image (P18, a Commons file name) and its Wikipedia pages by site ("nlwiki" → title).</summary>
    public async Task<WikiInfo?> WikidataAsync(string id, CancellationToken ct)
    {
        var (status, doc) = await GetJsonAsync(new Uri(new Uri(Options.WikidataUrl), $"wiki/Special:EntityData/{id}.json"), ct);
        using var json = Checked(status, doc, "Wikidata");
        if (json is null || !json.RootElement.TryGetProperty("entities", out var entities)) return null;
        var entity = entities.EnumerateObject().Select(p => p.Value).FirstOrDefault();
        if (entity.ValueKind != JsonValueKind.Object) return null;
        string? image = null;
        if (entity.TryGetProperty("claims", out var claims) && claims.TryGetProperty("P18", out var p18))
        {
            image = p18.EnumerateArray().Select(c => c.TryGetProperty("mainsnak", out var s) && s.TryGetProperty("datavalue", out var v) && v.TryGetProperty("value", out var f)
                && f.ValueKind == JsonValueKind.String ? f.GetString() : null).OfType<string>().FirstOrDefault();
        }
        var sitelinks = new Dictionary<string, string>(StringComparer.Ordinal);
        if (entity.TryGetProperty("sitelinks", out var links) && links.ValueKind == JsonValueKind.Object)
            foreach (var link in links.EnumerateObject())
                if (Str(link.Value, "title") is { } title) sitelinks[link.Name] = title;
        return new WikiInfo(image, sitelinks);
    }

    /// <summary>A Commons file at about this width (a redirect to the scaled image; <c>ImageStore</c> follows it).</summary>
    public string CommonsImageUrl(string file, int width = 1000) =>
        new Uri(new Uri(Options.CommonsUrl), $"wiki/Special:FilePath/{Uri.EscapeDataString(file.Replace(' ', '_'))}?width={width}").ToString();

    /// <summary>The first paragraph of a Wikipedia page, and its address (null for a disambiguation page).</summary>
    public async Task<WikiSummary?> WikipediaSummaryAsync(string language, string title, CancellationToken ct)
    {
        var site = new Uri(string.Format(System.Globalization.CultureInfo.InvariantCulture, Options.WikipediaUrl, language));
        var (status, doc) = await GetJsonAsync(new Uri(site, $"api/rest_v1/page/summary/{Uri.EscapeDataString(title.Replace(' ', '_'))}"), ct);
        if (status == HttpStatusCode.NotFound) return null;
        using var json = Checked(status, doc, "Wikipedia");
        if (json is null || Str(json.RootElement, "type") == "disambiguation") return null;
        var extract = Str(json.RootElement, "extract");
        var url = json.RootElement.TryGetProperty("content_urls", out var urls) && urls.TryGetProperty("desktop", out var desktop) ? Str(desktop, "page") : null;
        return string.IsNullOrWhiteSpace(extract) ? null : new WikiSummary(extract.Trim(), url ?? new Uri(site, $"wiki/{Uri.EscapeDataString(title.Replace(' ', '_'))}").ToString());
    }

    // ---- Deezer -------------------------------------------------------------------------------------------------------

    public async Task<List<DeezerArtist>> DeezerArtistsAsync(string name, CancellationToken ct)
    {
        using var doc = await DeezerAsync($"search/artist?q={Uri.EscapeDataString(name)}&limit=10", ct);
        return doc is null ? [] : Items(doc.RootElement, "data").Select(a => new DeezerArtist(
            a.TryGetProperty("id", out var id) && id.TryGetInt64(out var n) ? n : 0,
            Str(a, "name") ?? "",
            Str(a, "picture_xl"),
            a.TryGetProperty("nb_fan", out var f) && f.TryGetInt32(out var fans) ? fans : 0)).ToList();
    }

    /// <summary>The titles of an artist's albums and singles on Deezer.</summary>
    public async Task<List<string>> DeezerAlbumTitlesAsync(long artistId, CancellationToken ct)
    {
        using var doc = await DeezerAsync($"artist/{artistId}/albums?limit=100", ct);
        return doc is null ? [] : Items(doc.RootElement, "data").Select(a => Str(a, "title")).OfType<string>().ToList();
    }

    /// <summary>The titles of an artist's most played songs on Deezer.</summary>
    public async Task<List<string>> DeezerTopTitlesAsync(long artistId, CancellationToken ct)
    {
        using var doc = await DeezerAsync($"artist/{artistId}/top?limit=50", ct);
        return doc is null ? [] : Items(doc.RootElement, "data").Select(a => Str(a, "title")).OfType<string>().ToList();
    }

    private async Task<JsonDocument?> DeezerAsync(string pathAndQuery, CancellationToken ct)
    {
        var (status, doc) = await GetJsonAsync(new Uri(new Uri(Options.DeezerUrl), pathAndQuery), ct);
        var json = Checked(status, doc, "Deezer");
        // Deezer answers its errors (a quota) with 200 and an "error" object.
        if (json is not null && json.RootElement.TryGetProperty("error", out _))
        {
            json.Dispose();
            throw new MusicInfoUnavailableException("Deezer refused the request (quota).");
        }
        return json;
    }

    // ---- LRCLIB ---------------------------------------------------------------------------------------------------------

    /// <summary>LRCLIB asks for requests one after another with a short pause between them.</summary>
    private readonly SemaphoreSlim _lrclibGate = new(1, 1);

    private static readonly TimeSpan LrclibPause = TimeSpan.FromMilliseconds(250);

    /// <summary>
    /// LRCLIB's best record for a song (it only answers when the length is within 2 s of its record); null when it has none.
    /// </summary>
    public async Task<LrclibRecord?> LrclibGetAsync(string track, string artist, string? album, int? durationSeconds, CancellationToken ct)
    {
        var query = $"api/get?track_name={Uri.EscapeDataString(track)}&artist_name={Uri.EscapeDataString(artist)}";
        if (!string.IsNullOrWhiteSpace(album)) query += $"&album_name={Uri.EscapeDataString(album)}";
        if (durationSeconds is >= 1 and <= 3600) query += $"&duration={durationSeconds}";
        using var doc = await LrclibAsync(query, ct);
        return doc is null ? null : ParseLrclib(doc.RootElement);
    }

    /// <summary>A record by its id; null when it's gone.</summary>
    public async Task<LrclibRecord?> LrclibByIdAsync(long id, CancellationToken ct)
    {
        using var doc = await LrclibAsync($"api/get/{id}", ct);
        return doc is null ? null : ParseLrclib(doc.RootElement);
    }

    /// <summary>LRCLIB's search (at most 20): by title and artist, or with <paramref name="artist"/> null, words anywhere.</summary>
    public async Task<List<LrclibRecord>> LrclibSearchAsync(string text, string? artist, CancellationToken ct)
    {
        var query = artist is null
            ? $"api/search?q={Uri.EscapeDataString(text)}"
            : $"api/search?track_name={Uri.EscapeDataString(text)}&artist_name={Uri.EscapeDataString(artist)}";
        using var doc = await LrclibAsync(query, ct);
        return doc is null || doc.RootElement.ValueKind != JsonValueKind.Array
            ? []
            : doc.RootElement.EnumerateArray().Select(ParseLrclib).OfType<LrclibRecord>().ToList();
    }

    private async Task<JsonDocument?> LrclibAsync(string pathAndQuery, CancellationToken ct)
    {
        await _lrclibGate.WaitAsync(ct);
        try
        {
            var (status, doc) = await GetJsonAsync(new Uri(new Uri(settings?.Current.Lrclib ?? MetadataSettings.DefaultLrclibUrl), pathAndQuery), ct);
            return Checked(status, doc, "LRCLIB");
        }
        finally
        {
            _ = Task.Delay(LrclibPause, CancellationToken.None).ContinueWith(_ => _lrclibGate.Release(), TaskScheduler.Default);
        }
    }

    /// <summary>
    /// Whether an LRCLIB answers at <paramref name="baseUrl"/> (a search, as the lyrics view's): null when it does, else
    /// what went wrong. For Administration → Music, before the address is saved.
    /// </summary>
    public async Task<string?> CheckLrclibAsync(string baseUrl, CancellationToken ct)
    {
        try
        {
            var (status, doc) = await GetJsonAsync(new Uri(new Uri(baseUrl), "api/search?q=hello"), ct);
            using (doc)
                return doc?.RootElement.ValueKind == JsonValueKind.Array ? null
                    : doc is null ? $"It answered HTTP {(int)status}: is this an LRCLIB server?"
                    : "It didn't answer like LRCLIB.";
        }
        catch (MusicInfoUnavailableException ex)
        {
            return $"It couldn't be reached ({ex.Message}).";
        }
    }

    private static LrclibRecord? ParseLrclib(JsonElement e)
    {
        if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty("id", out var id) || !id.TryGetInt64(out var n)) return null;
        return new LrclibRecord(
            n,
            Str(e, "trackName") ?? Str(e, "name") ?? "",
            Str(e, "artistName") ?? "",
            Str(e, "albumName"),
            e.TryGetProperty("duration", out var d) && d.TryGetDouble(out var seconds) ? seconds : 0,
            e.TryGetProperty("instrumental", out var i) && i.ValueKind == JsonValueKind.True,
            Str(e, "plainLyrics") is { } plain && !string.IsNullOrWhiteSpace(plain) ? plain.Replace("\r\n", "\n").Trim() : null,
            Str(e, "syncedLyrics") is { } synced && !string.IsNullOrWhiteSpace(synced) ? synced.Replace("\r\n", "\n").Trim() : null);
    }

    // ---- Shared ---------------------------------------------------------------------------------------------------------

    private async Task<(HttpStatusCode Status, JsonDocument? Doc)> GetJsonAsync(Uri url, CancellationToken ct)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(20));
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
            request.Headers.Accept.ParseAdd("application/json");
            using var response = await http.CreateClient(HttpClientName).SendAsync(request, timeout.Token);
            if (!response.IsSuccessStatusCode) return (response.StatusCode, null);
            await using var body = await response.Content.ReadAsStreamAsync(timeout.Token);
            return (response.StatusCode, await JsonDocument.ParseAsync(body, cancellationToken: timeout.Token));
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or IOException
                                       || (ex is OperationCanceledException && !ct.IsCancellationRequested))
        {
            throw new MusicInfoUnavailableException($"{url.Host}: {ex.Message}");
        }
    }

    /// <summary>The document of a good answer; null for "not there" (404, 400); a failure for anything worse.</summary>
    private static JsonDocument? Checked(HttpStatusCode status, JsonDocument? doc, string source)
    {
        if (doc is not null) return doc;
        if (status is HttpStatusCode.NotFound or HttpStatusCode.BadRequest) return null;
        throw new MusicInfoUnavailableException(status is HttpStatusCode.ServiceUnavailable or HttpStatusCode.TooManyRequests
            ? $"{source} is too busy right now."
            : $"{source} answered {(int)status}.");
    }

    private static IEnumerable<JsonElement> Items(JsonElement parent, string name) =>
        parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out var list) && list.ValueKind == JsonValueKind.Array
            ? list.EnumerateArray()
            : [];

    private static string? Str(JsonElement parent, string name) =>
        parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}
