using System.Globalization;
using System.Text.Json;

namespace StroopwafelCast.Core.LiveTv.Tvheadend;

/// <summary>A tvheadend server: its address (scheme, host, port and any path it's served under) and the login, if it asks for one.</summary>
public sealed record TvheadendCredentials(Uri Server, HttpLogin? Login, bool AtHome = false);

/// <summary>What <c>/api/serverinfo</c> says: the server's name and version.</summary>
public sealed record TvheadendServer(string Name, string Version, DateTime CheckedAt);

public sealed record TvheadendTag(string Id, string Name, bool Enabled, bool Internal, int Index);

public sealed record TvheadendChannel(string Id, string Name, bool Enabled, string? Number, string? Icon, IReadOnlyList<string> Tags);

/// <summary>
/// tvheadend's HTTP API, as a user with streaming rights sees it (no admin rights needed): <c>/api/serverinfo</c>,
/// <c>/api/channel/grid</c> and <c>/api/channeltag/grid</c> (JSON), the guide as XMLTV (<c>/xmltv/channels</c>, its
/// channel ids are the channels' uuids) and a channel's stream as MPEG-TS as broadcast (<c>/stream/channel/{uuid}?profile=pass</c>).
/// Logins are Digest by default (Basic when tvheadend is set to plain); <see cref="LiveTvHttp.GetAsync"/> answers the
/// challenge, so the password is never in a URL.
/// </summary>
public static class TvheadendClient
{
    public const int MaxResponseBytes = 32 * 1024 * 1024;

    /// <summary>
    /// tvheadend's own tags for a channel's kind (the service mapper's "type tags"): never a channel's group, and a
    /// channel tagged as radio isn't a TV channel.
    /// </summary>
    private static readonly HashSet<string> TypeTags = new(StringComparer.OrdinalIgnoreCase)
    {
        "TV channels", "Radio channels", "SDTV", "HDTV", "FHDTV", "UHDTV",
    };

    public const string RadioTag = "Radio channels";

    /// <summary>
    /// The server from what an admin typed: <c>http://host:9981</c>, with or without a trailing slash, or a page of its
    /// web interface (<c>…/extjs.html</c>, <c>…/api/…</c>, <c>…/stream/…</c>, <c>…/playlist/…</c>, <c>…/xmltv/…</c>: what
    /// comes before). Null when it isn't an http(s) URL.
    /// </summary>
    public static Uri? Server(string input)
    {
        if (LiveTvHttp.AsUrl(input) is not { } url) return null;
        var path = url.AbsolutePath;
        foreach (var marker in new[] { "/api/", "/stream/", "/playlist/", "/xmltv/", "/imagecache/", "/dvrfile/" })
        {
            var at = path.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
            if (at >= 0)
            {
                path = path[..at];
                break;
            }
        }
        var last = path.LastIndexOf('/');
        if (last >= 0 && path[(last + 1)..].EndsWith(".html", StringComparison.OrdinalIgnoreCase)) path = path[..last];
        path = path.TrimEnd('/');
        return new Uri(url.GetLeftPart(UriPartial.Authority) + path + "/");
    }

    public static Uri GuideUrl(TvheadendCredentials c) => new(c.Server, "xmltv/channels");

    /// <summary>A channel's stream as broadcast (the <c>pass</c> profile: no conversion on tvheadend's side).</summary>
    public static Uri StreamUrl(Uri server, string channelId) => new(server, $"stream/channel/{Uri.EscapeDataString(channelId)}?profile=pass");

    /// <summary>A logo path tvheadend gives (<c>imagecache/12</c>) as a URL on the server; outside URLs as they are.</summary>
    public static string? IconUrl(Uri server, string? icon)
    {
        if (string.IsNullOrWhiteSpace(icon)) return null;
        if (LiveTvHttp.AsUrl(icon) is { } absolute) return absolute.AbsoluteUri;
        return Uri.TryCreate(server, icon.TrimStart('/'), out var relative) && relative.Scheme is "http" or "https" ? relative.AbsoluteUri : null;
    }

    /// <summary>What to tell the player when tvheadend refuses a stream, by its status; null for the usual wording.</summary>
    public static string? Refusal(int status) => status switch
    {
        401 => "tvheadend didn't accept the user name or password: enter them again in Administration.",
        403 => "The tvheadend user may not watch this channel: give it streaming rights in tvheadend.",
        404 => "tvheadend doesn't have this channel any more: refresh the source in Administration.",
        405 => "The tvheadend user is at its connection limit in tvheadend.",
        503 => "tvheadend has no free tuner for this channel.",
        _ => null,
    };

    public static async Task<TvheadendServer> GetServerAsync(HttpClient http, TvheadendCredentials c, string? userAgent, DateTime now, CancellationToken ct)
    {
        using var json = await GetJsonAsync(http, c, "api/serverinfo", userAgent, ct);
        return ParseServer(json.RootElement, now);
    }

    public static async Task<IReadOnlyList<TvheadendTag>> GetTagsAsync(HttpClient http, TvheadendCredentials c, string? userAgent, CancellationToken ct)
    {
        using var json = await GetJsonAsync(http, c, "api/channeltag/grid?start=0&limit=100000", userAgent, ct);
        return ParseTags(json.RootElement);
    }

    public static async Task<IReadOnlyList<TvheadendChannel>> GetChannelsAsync(HttpClient http, TvheadendCredentials c, string? userAgent, CancellationToken ct)
    {
        using var json = await GetJsonAsync(http, c, "api/channel/grid?start=0&limit=100000&sort=number&dir=ASC", userAgent, ct);
        return ParseChannels(json.RootElement);
    }

    private static async Task<JsonDocument> GetJsonAsync(HttpClient http, TvheadendCredentials c, string path, string? userAgent, CancellationToken ct)
    {
        var (response, _) = await LiveTvHttp.GetAsync(http, new Uri(c.Server, path), userAgent, null, ct, login: c.Login, atHome: c.AtHome);
        using (response)
        {
            switch ((int)response.StatusCode)
            {
                case 401:
                    throw new LiveTvException(c.Login is null
                        ? "tvheadend asks for a user name and password."
                        : "tvheadend didn't accept the user name or password (with Digest, its algorithm must be MD5 or SHA-256).");
                case 403:
                    throw new LiveTvException("tvheadend didn't accept the user name or password, or the user has no rights to its channels.");
                case 404:
                    throw new LiveTvException("That's not a tvheadend server (it doesn't know /api/serverinfo).");
                case var status when status is < 200 or > 299:
                    throw new LiveTvException($"tvheadend answered {status}.");
            }
            await using var body = await response.Content.ReadAsStreamAsync(ct);
            var text = await LiveTvHttp.ReadTextAsync(body, MaxResponseBytes, ct);
            try
            {
                return JsonDocument.Parse(text);
            }
            catch (JsonException)
            {
                throw new LiveTvException(text.TrimStart().StartsWith('<')
                    ? "That's not a tvheadend server (it answers with a web page)."
                    : "That's not a tvheadend server (its answer isn't JSON).");
            }
        }
    }

    // ---- Channels as a playlist ----------------------------------------------------------------------------------------

    /// <summary>
    /// The TV channels to import, in number order then name: enabled, not tagged as radio. Each channel's group is its
    /// first tag in tvheadend's tag order that isn't internal, disabled or one of tvheadend's type tags; none: no group.
    /// </summary>
    public static IReadOnlyList<(TvheadendChannel Channel, string? Group)> TvChannels(IReadOnlyList<TvheadendChannel> channels, IReadOnlyList<TvheadendTag> tags)
    {
        var byId = tags.DistinctBy(t => t.Id).ToDictionary(t => t.Id);
        var order = tags.Select((t, i) => (t.Id, i)).DistinctBy(t => t.Id).ToDictionary(t => t.Id, t => t.i);
        return channels
            .Where(c => c.Enabled)
            .Where(c => !c.Tags.Any(t => byId.TryGetValue(t, out var tag) && tag.Name.Equals(RadioTag, StringComparison.OrdinalIgnoreCase)))
            .OrderBy(c => decimal.TryParse(c.Number, NumberStyles.Number, CultureInfo.InvariantCulture, out var n) && n > 0 ? n : decimal.MaxValue)
            .ThenBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(c => (c, c.Tags
                .Select(t => byId.GetValueOrDefault(t))
                .OfType<TvheadendTag>()
                .Where(t => t is { Enabled: true, Internal: false } && !TypeTags.Contains(t.Name))
                .OrderBy(t => t.Index)
                .ThenBy(t => order.GetValueOrDefault(t.Id))
                .Select(t => t.Name)
                .FirstOrDefault()))
            .ToList();
    }

    // ---- Parsing (public for tests) ------------------------------------------------------------------------------------

    public static TvheadendServer ParseServer(JsonElement root, DateTime now)
    {
        if (root.ValueKind != JsonValueKind.Object || Str(root, "sw_version") is not { } version)
            throw new LiveTvException("That's not a tvheadend server (no version in its server information).");
        return new TvheadendServer(Str(root, "name") ?? "Tvheadend", version, now);
    }

    public static IReadOnlyList<TvheadendTag> ParseTags(JsonElement root) =>
        Entries(root)
            .Select(t => (Id: Str(t, "uuid"), Name: Str(t, "name")?.Trim(), t))
            .Where(t => t.Id is not null && !string.IsNullOrEmpty(t.Name))
            .Select(t => new TvheadendTag(t.Id!, t.Name!, Bool(t.t, "enabled") ?? true, Bool(t.t, "internal") ?? false, (int)(Number(t.t, "index") ?? 0)))
            .ToList();

    public static IReadOnlyList<TvheadendChannel> ParseChannels(JsonElement root)
    {
        var channels = new List<TvheadendChannel>();
        foreach (var c in Entries(root))
        {
            if (Str(c, "uuid") is not { } id) continue;
            var name = Str(c, "name")?.Trim();
            var number = Number(c, "number") is { } n and > 0 ? n.ToString("0.###", CultureInfo.InvariantCulture) : null;
            var tags = c.TryGetProperty("tags", out var t) && t.ValueKind == JsonValueKind.Array
                ? t.EnumerateArray().Select(Text).OfType<string>().ToList()
                : [];
            channels.Add(new TvheadendChannel(id, string.IsNullOrEmpty(name) ? number is null ? "Channel" : $"Channel {number}" : name,
                Bool(c, "enabled") ?? true, number, Str(c, "icon_public_url") ?? Str(c, "icon"), tags));
        }
        return channels;
    }

    private static IEnumerable<JsonElement> Entries(JsonElement root) =>
        root.ValueKind == JsonValueKind.Object && root.TryGetProperty("entries", out var entries) && entries.ValueKind == JsonValueKind.Array
            ? entries.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.Object)
            : throw new LiveTvException("That's not a tvheadend server (its answer has no entries).");

    private static string? Str(JsonElement o, string name) => o.TryGetProperty(name, out var v) ? Text(v) : null;

    private static string? Text(JsonElement v) => v.ValueKind switch
    {
        JsonValueKind.String => v.GetString() is { Length: > 0 } s ? s : null,
        JsonValueKind.Number => v.GetRawText(),
        _ => null,
    };

    private static bool? Bool(JsonElement o, string name) =>
        !o.TryGetProperty(name, out var v) ? null
            : v.ValueKind switch
            {
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                JsonValueKind.Number => v.GetDouble() != 0,
                _ => null,
            };

    private static decimal? Number(JsonElement o, string name) =>
        Str(o, name) is { } s && decimal.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : null;
}
