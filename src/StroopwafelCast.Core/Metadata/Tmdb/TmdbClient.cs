using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using System.Threading.RateLimiting;
using StroopwafelCast.Core.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace StroopwafelCast.Core.Metadata.Tmdb;

/// <summary>A TMDB request failed for this request only (bad response, unexpected status).</summary>
public class TmdbException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>TMDB can't be used right now: no network, timeouts, retries exhausted, or the key was rejected.</summary>
public sealed class TmdbUnavailableException(string message, Exception? inner = null, bool keyRejected = false) : TmdbException(message, inner)
{
    /// <summary>TMDB answered 401: the key was revoked or is wrong.</summary>
    public bool KeyRejected { get; } = keyRejected;
}

/// <summary>
/// A thin client for the TMDB v3 endpoints StroopwafelCast uses. One global rate limiter; 429s wait for Retry-After, 5xx and
/// network errors are retried, and every attempt gets its own timeout. The API key travels in the query string, so
/// the HttpClients are registered without loggers and only paths are logged.
/// </summary>
public sealed class TmdbClient : IDisposable
{
    public const string HttpClientName = "tmdb";
    public const string ImageHttpClientName = "tmdb-images";

    /// <summary>TMDB allows 20 <c>append_to_response</c> entries per call.</summary>
    public const int MaxAppends = 20;

    private static readonly string[] MovieAppends = ["credits", "images", "release_dates", "external_ids", "translations"];
    private static readonly string[] TvAppends = ["aggregate_credits", "images", "content_ratings", "external_ids", "translations"];

    private const int MaxRateLimitRetries = 3;
    private const int MaxTransientRetries = 2;
    private static readonly TimeSpan MaxRetryAfter = TimeSpan.FromSeconds(10);

    private readonly IHttpClientFactory _http;
    private readonly IOptions<StroopwafelCastOptions> _options;
    private readonly TimeProvider _time;
    private readonly ILogger<TmdbClient> _logger;
    private readonly TokenBucketRateLimiter _limiter;
    private readonly SemaphoreSlim _imageSlots = new(8);
    private readonly TmdbStatus? _status;
    private readonly MetadataSettingsStore? _settings;

    /// <param name="status">Told about every answer and failure, for the admin (the app passes it; tests may not).</param>
    /// <param name="settings">The key, or TMDB off (Administration → Metadata fetching); without it, the built-in key.</param>
    public TmdbClient(IHttpClientFactory http, IOptions<StroopwafelCastOptions> options, TimeProvider time, ILogger<TmdbClient> logger, TmdbStatus? status = null,
        MetadataSettingsStore? settings = null)
    {
        _status = status;
        _settings = settings;
        _http = http;
        _options = options;
        _time = time;
        _logger = logger;
        var perSecond = Math.Max(1, options.Value.Tmdb.RequestsPerSecond);
        _limiter = new TokenBucketRateLimiter(new TokenBucketRateLimiterOptions
        {
            TokenLimit = perSecond,
            TokensPerPeriod = perSecond,
            ReplenishmentPeriod = TimeSpan.FromSeconds(1),
            QueueLimit = 100_000,
            QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
            AutoReplenishment = true,
        });
    }

    private TmdbOptions Options => _options.Value.Tmdb;

    private string? ApiKey => _settings is null ? MetadataSettings.BuiltInTmdbApiKey : _settings.Current.TmdbKey;

    public bool IsConfigured => ApiKey is not null;

    /// <summary>
    /// Whether TMDB takes <paramref name="apiKey"/>: null when it does, else what went wrong (for Administration → Metadata
    /// fetching, before a key is saved; not counted in <see cref="TmdbStatus"/>).
    /// </summary>
    public async Task<string?> CheckKeyAsync(string apiKey, CancellationToken ct)
    {
        var url = $"{Options.BaseUrl.TrimEnd('/')}/configuration?api_key={Uri.EscapeDataString(apiKey)}";
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(Options.RequestTimeoutSeconds));
        try
        {
            using var lease = await _limiter.AcquireAsync(1, timeout.Token);
            using var response = await _http.CreateClient(HttpClientName).GetAsync(url, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            return response.StatusCode switch
            {
                HttpStatusCode.OK => null,
                HttpStatusCode.Unauthorized => "TMDB doesn't accept this key.",
                _ => $"TMDB answered HTTP {(int)response.StatusCode}; try again later.",
            };
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return "TMDB didn't answer in time; try again later.";
        }
        catch (HttpRequestException ex)
        {
            return $"TMDB couldn't be reached ({ex.Message}).";
        }
    }

    // ---- Endpoints ---------------------------------------------------------------------------

    public async Task<List<TmdbMovieResult>> SearchMoviesAsync(string query, int? year, string language, CancellationToken ct)
    {
        var result = await GetAsync("search/movie", [("query", query), ("year", year?.ToString(CultureInfo.InvariantCulture)), ("language", language), ("include_adult", "false")],
            TmdbJsonContext.Default.TmdbResultsTmdbMovieResult, ct);
        return result?.Results ?? [];
    }

    public async Task<List<TmdbTvResult>> SearchTvAsync(string query, int? year, string language, CancellationToken ct)
    {
        var result = await GetAsync("search/tv", [("query", query), ("first_air_date_year", year?.ToString(CultureInfo.InvariantCulture)), ("language", language), ("include_adult", "false")],
            TmdbJsonContext.Default.TmdbResultsTmdbTvResult, ct);
        return result?.Results ?? [];
    }

    public Task<TmdbFindResult?> FindByImdbIdAsync(string imdbId, string language, CancellationToken ct) =>
        GetAsync($"find/{Uri.EscapeDataString(imdbId)}", [("external_source", "imdb_id"), ("language", language)], TmdbJsonContext.Default.TmdbFindResult, ct);

    public Task<TmdbMovie?> GetMovieAsync(int id, string language, CancellationToken ct) =>
        GetAsync($"movie/{id}", [("language", language), ("append_to_response", string.Join(',', MovieAppends)), ("include_image_language", ImageLanguages(language))],
            TmdbJsonContext.Default.TmdbMovie, ct);

    /// <summary>A collection's films and its overview (in the library language, with its translations for English).</summary>
    public Task<TmdbCollection?> GetCollectionAsync(int id, string language, CancellationToken ct) =>
        GetAsync($"collection/{id}", [("language", language), ("append_to_response", "translations")], TmdbJsonContext.Default.TmdbCollection, ct);

    /// <summary>
    /// A person in English with every translation of their biography appended: TMDB doesn't fall back to English for
    /// biographies, so one call covers the library language and the fallback.
    /// </summary>
    public Task<TmdbPerson?> GetPersonAsync(int id, CancellationToken ct) =>
        GetAsync($"person/{id}", [("language", "en-US"), ("append_to_response", "translations")], TmdbJsonContext.Default.TmdbPerson, ct);

    /// <summary>Series details plus the given seasons (with episodes). Calls are split to stay within 20 appends.</summary>
    public async Task<TmdbTv?> GetTvAsync(int id, string language, IReadOnlyCollection<int> seasons, CancellationToken ct)
    {
        var wanted = seasons.Distinct().Order().ToList();
        var first = wanted.Take(MaxAppends - TvAppends.Length).ToList();
        var appends = TvAppends.Concat(first.Select(n => $"season/{n}"));
        var tv = await GetAsync($"tv/{id}", [("language", language), ("append_to_response", string.Join(',', appends)), ("include_image_language", ImageLanguages(language))],
            TmdbJsonContext.Default.TmdbTv, ct);
        if (tv is null) return null;
        tv.SeasonDetails = ReadSeasons(tv);
        var rest = wanted.Skip(first.Count).ToList();
        if (rest.Count > 0)
        {
            foreach (var (number, season) in await GetSeasonsAsync(id, language, rest, ct))
                tv.SeasonDetails[number] = season;
        }
        return tv;
    }

    /// <summary>Only seasons (e.g. the English fallback): 20 per call.</summary>
    public async Task<Dictionary<int, TmdbSeason>> GetSeasonsAsync(int id, string language, IReadOnlyCollection<int> seasons, CancellationToken ct)
    {
        var result = new Dictionary<int, TmdbSeason>();
        foreach (var chunk in seasons.Distinct().Order().Chunk(MaxAppends))
        {
            var tv = await GetAsync($"tv/{id}", [("language", language), ("append_to_response", string.Join(',', chunk.Select(n => $"season/{n}")))],
                TmdbJsonContext.Default.TmdbTv, ct);
            if (tv is null) break;
            foreach (var (number, season) in ReadSeasons(tv))
                result[number] = season;
        }
        return result;
    }

    /// <summary>The show's alternative episode orders.</summary>
    public async Task<List<TmdbEpisodeGroupSummary>> GetEpisodeGroupsAsync(int tvId, CancellationToken ct)
    {
        var result = await GetAsync($"tv/{tvId}/episode_groups", [], TmdbJsonContext.Default.TmdbResultsTmdbEpisodeGroupSummary, ct);
        return result?.Results ?? [];
    }

    /// <summary>
    /// An episode order as seasons: the group's parts become seasons numbered by their order, and their episodes are
    /// numbered 1, 2, ... in the group's order. Null when TMDB doesn't have the group.
    /// </summary>
    public async Task<Dictionary<int, TmdbSeason>?> GetEpisodeGroupSeasonsAsync(string groupId, string language, CancellationToken ct)
    {
        var group = await GetAsync($"tv/episode_group/{Uri.EscapeDataString(groupId)}", [("language", language)], TmdbJsonContext.Default.TmdbEpisodeGroup, ct);
        if (group is null) return null;
        var seasons = new Dictionary<int, TmdbSeason>();
        foreach (var part in group.Groups.OrderBy(g => g.Order))
        {
            if (seasons.ContainsKey(part.Order)) continue;
            seasons[part.Order] = new TmdbSeason
            {
                SeasonNumber = part.Order,
                Name = part.Name.Trim(),
                AirDate = part.Episodes.Select(e => e.AirDate).Where(d => d is not null).Min(),
                Episodes = part.Episodes.OrderBy(e => e.Order ?? 0).Select((e, i) => new TmdbEpisode
                {
                    SeasonNumber = part.Order, EpisodeNumber = i + 1, Name = e.Name, Overview = e.Overview, AirDate = e.AirDate,
                    Runtime = e.Runtime, VoteAverage = e.VoteAverage, VoteCount = e.VoteCount, StillPath = e.StillPath,
                }).ToList(),
            };
        }
        return seasons;
    }

    /// <summary>The image bytes, or null when TMDB doesn't have it. Not rate limited (the image CDN isn't), 8 at a time.</summary>
    public async Task<byte[]?> DownloadImageAsync(string size, string filePath, CancellationToken ct)
    {
        var url = Options.ImageBaseUrl.TrimEnd('/') + "/" + size + filePath;
        await _imageSlots.WaitAsync(ct);
        try
        {
            for (var attempt = 0; ; attempt++)
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromSeconds(Options.RequestTimeoutSeconds * 2));
                try
                {
                    using var response = await _http.CreateClient(ImageHttpClientName).GetAsync(url, HttpCompletionOption.ResponseContentRead, timeout.Token);
                    if (response.StatusCode == HttpStatusCode.NotFound) return null;
                    if ((int)response.StatusCode >= 500 && attempt < 1) continue;
                    if (!response.IsSuccessStatusCode) throw new TmdbException($"TMDB image {filePath}: HTTP {(int)response.StatusCode}");
                    if (response.Content.Headers.ContentType?.MediaType is { } type && !type.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
                        throw new TmdbException($"TMDB image {filePath}: unexpected content type {type}");
                    return await response.Content.ReadAsByteArrayAsync(timeout.Token);
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    if (attempt < 1) continue;
                    throw new TmdbUnavailableException($"TMDB image {filePath} timed out.");
                }
                catch (HttpRequestException ex)
                {
                    if (attempt < 1) continue;
                    throw new TmdbUnavailableException($"TMDB image {filePath}: {ex.Message}", ex);
                }
            }
        }
        finally
        {
            _imageSlots.Release();
        }
    }

    /// <summary><c>include_image_language</c> takes two-letter codes: nl-NL → "nl,en,null".</summary>
    public static string ImageLanguages(string language)
    {
        var two = language.Split('-')[0].ToLowerInvariant();
        return two == "en" ? "en,null" : $"{two},en,null";
    }

    private static Dictionary<int, TmdbSeason> ReadSeasons(TmdbTv tv)
    {
        var seasons = new Dictionary<int, TmdbSeason>();
        if (tv.Extra is null) return seasons;
        foreach (var (key, value) in tv.Extra)
        {
            if (!key.StartsWith("season/", StringComparison.Ordinal) || value.ValueKind != JsonValueKind.Object) continue;
            if (value.Deserialize(TmdbJsonContext.Default.TmdbSeason) is { } season)
                seasons[season.SeasonNumber] = season;
        }
        tv.Extra = null; // the rest isn't needed
        return seasons;
    }

    // ---- Transport ---------------------------------------------------------------------------

    private async Task<T?> GetAsync<T>(string path, (string Key, string? Value)[] query, JsonTypeInfo<T> type, CancellationToken ct) where T : class
    {
        if (!IsConfigured) throw new TmdbUnavailableException("TMDB is turned off (Administration → Metadata fetching).");

        var url = new StringBuilder(Options.BaseUrl.TrimEnd('/')).Append('/').Append(path).Append('?');
        foreach (var (key, value) in query)
        {
            if (value is null) continue;
            url.Append(key).Append('=').Append(Uri.EscapeDataString(value)).Append('&');
        }
        url.Append("api_key=").Append(Uri.EscapeDataString(ApiKey ?? throw new TmdbUnavailableException("TMDB is turned off (Administration → Metadata fetching).")));

        var rateLimited = 0;
        var transient = 0;
        while (true)
        {
            using var lease = await _limiter.AcquireAsync(1, ct);
            if (!lease.IsAcquired) throw Unavailable("TMDB request queue is full.");

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(Options.RequestTimeoutSeconds));
            var stopwatch = Stopwatch.StartNew();
            string failure;
            try
            {
                using var response = await _http.CreateClient(HttpClientName).GetAsync(url.ToString(), HttpCompletionOption.ResponseHeadersRead, timeout.Token);
                _logger.LogDebug("TMDB GET {Path} → {Status} in {Ms} ms", path, (int)response.StatusCode, stopwatch.ElapsedMilliseconds);
                switch (response.StatusCode)
                {
                    case HttpStatusCode.OK:
                        _status?.Succeeded();
                        await using (var body = await response.Content.ReadAsStreamAsync(timeout.Token))
                        {
                            try
                            {
                                return await JsonSerializer.DeserializeAsync(body, type, timeout.Token);
                            }
                            catch (JsonException ex)
                            {
                                throw new TmdbException($"TMDB {path}: unreadable response ({ex.Message})", ex);
                            }
                        }
                    case HttpStatusCode.NotFound:
                        _status?.Succeeded();
                        return null;
                    case HttpStatusCode.Unauthorized:
                        throw Unavailable("TMDB rejected the API key (401).", keyRejected: true);
                    case HttpStatusCode.TooManyRequests:
                        if (++rateLimited > MaxRateLimitRetries)
                            throw Unavailable("TMDB keeps answering 429 Too Many Requests.");
                        await Task.Delay(RetryAfter(response), _time, ct);
                        continue;
                    case >= HttpStatusCode.InternalServerError:
                        failure = $"HTTP {(int)response.StatusCode}";
                        break;
                    default:
                        throw new TmdbException($"TMDB {path}: HTTP {(int)response.StatusCode}");
                }
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                failure = $"no answer within {Options.RequestTimeoutSeconds:0.#} s";
            }
            catch (HttpRequestException ex)
            {
                failure = ex.Message;
            }

            if (++transient > MaxTransientRetries)
                throw Unavailable($"TMDB is unreachable: {failure}.");
            _logger.LogDebug("TMDB GET {Path} failed ({Failure}); retrying", path, failure);
            await Task.Delay(TimeSpan.FromSeconds(transient), _time, ct);
        }
    }

    /// <summary>The exception for TMDB being unusable, told to the admin's status first.</summary>
    private TmdbUnavailableException Unavailable(string message, bool keyRejected = false)
    {
        _status?.Failed(message, keyRejected);
        return new TmdbUnavailableException(message, keyRejected: keyRejected);
    }

    private static TimeSpan RetryAfter(HttpResponseMessage response)
    {
        var retryAfter = response.Headers.RetryAfter;
        var wait = retryAfter?.Delta ?? (retryAfter?.Date is { } date ? date - DateTimeOffset.UtcNow : TimeSpan.FromSeconds(1));
        if (wait < TimeSpan.Zero) wait = TimeSpan.Zero;
        return wait > MaxRetryAfter ? MaxRetryAfter : wait;
    }

    public void Dispose()
    {
        _limiter.Dispose();
        _imageSlots.Dispose();
    }
}
