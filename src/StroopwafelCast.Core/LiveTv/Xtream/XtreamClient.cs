using System.Globalization;
using System.Text.Json;

namespace StroopwafelCast.Core.LiveTv.Xtream;

/// <summary>
/// An Xtream Codes login: the server (scheme, host, port and any path before the .php files), the account, and whether
/// the server is at home (<see cref="SourceHome"/>).
/// </summary>
public sealed record XtreamCredentials(Uri Server, string Username, string Password, bool AtHome = false);

/// <summary>
/// What the provider says about the account (<c>player_api.php</c>): its status, when it ends, how many streams it
/// allows at once and how many it uses now, and the stream formats it offers.
/// </summary>
public sealed record XtreamAccount(
    string Status,
    DateTime? ExpiresAt,
    int? MaxConnections,
    int? ActiveConnections,
    IReadOnlyList<string> Formats,
    string? TimeZone,
    DateTime CheckedAt)
{
    public bool IsActive => Status.Equals("Active", StringComparison.OrdinalIgnoreCase);

    /// <summary>HLS links work (<c>.m3u8</c>); otherwise MPEG-TS (<c>.ts</c>), which every panel serves.</summary>
    public bool OffersHls => Formats.Count == 0 || Formats.Any(f => f.Equals("m3u8", StringComparison.OrdinalIgnoreCase) || f.Equals("hls", StringComparison.OrdinalIgnoreCase));
}

public sealed record XtreamCategory(string Id, string Name);

public sealed record XtreamStream(int StreamId, string Name, string? Number, string? Icon, string? EpgChannelId, string? CategoryId, int ArchiveDays);

/// <summary>
/// The Xtream Codes API: plain HTTP GETs with the account in the query, answered with JSON (<c>player_api.php</c>),
/// XMLTV (<c>xmltv.php</c>) or M3U (<c>get.php</c>). The <c>.php</c> paths are the original panel's, kept by its
/// clones so players keep working. Panels are loose with types (<c>"num": "1"</c> or <c>1</c>, <c>"tv_archive": 0</c>,
/// <c>exp_date</c> null or a string of Unix seconds), so everything is read leniently. The password is in every URL:
/// callers log hosts only.
/// </summary>
public static class XtreamClient
{
    public const int MaxResponseBytes = 64 * 1024 * 1024;

    /// <summary>
    /// The server from what an admin typed: <c>http://host:8080</c>, with or without a trailing slash, or any of the
    /// panel's own URLs (<c>…/get.php?username=…</c>, <c>…/player_api.php</c>): everything before the file. Null when
    /// it isn't an http(s) URL.
    /// </summary>
    public static Uri? Server(string input)
    {
        if (LiveTvHttp.AsUrl(input) is not { } url) return null;
        var path = url.AbsolutePath;
        var last = path.LastIndexOf('/');
        if (last >= 0 && path[(last + 1)..].EndsWith(".php", StringComparison.OrdinalIgnoreCase)) path = path[..last];
        path = path.TrimEnd('/');
        return new Uri(url.GetLeftPart(UriPartial.Authority) + path + "/");
    }

    private static string Account(XtreamCredentials c) =>
        $"username={Uri.EscapeDataString(c.Username)}&password={Uri.EscapeDataString(c.Password)}";

    public static Uri ApiUrl(XtreamCredentials c, string? action = null) =>
        new(c.Server, $"player_api.php?{Account(c)}{(action is null ? "" : "&action=" + action)}");

    /// <summary>The provider's guide for every channel of the account.</summary>
    public static Uri GuideUrl(XtreamCredentials c) => new(c.Server, $"xmltv.php?{Account(c)}");

    /// <summary>A live channel's stream: <c>/live/{user}/{password}/{id}.m3u8</c> (HLS) or <c>.ts</c> (MPEG-TS).</summary>
    public static Uri StreamUrl(XtreamCredentials c, int streamId, bool ts) =>
        new(c.Server, $"live/{Uri.EscapeDataString(c.Username)}/{Uri.EscapeDataString(c.Password)}/{streamId.ToString(CultureInfo.InvariantCulture)}.{(ts ? "ts" : "m3u8")}");

    /// <summary>The account, or <see cref="LiveTvException"/> with what to tell the admin (wrong login, not a panel).</summary>
    public static async Task<XtreamAccount> GetAccountAsync(HttpClient http, XtreamCredentials c, string? userAgent, DateTime now, CancellationToken ct)
    {
        using var json = await GetJsonAsync(http, c, null, userAgent, ct, login: true);
        return ParseAccount(json.RootElement, now);
    }

    public static async Task<IReadOnlyList<XtreamCategory>> GetLiveCategoriesAsync(HttpClient http, XtreamCredentials c, string? userAgent, CancellationToken ct)
    {
        using var json = await GetJsonAsync(http, c, "get_live_categories", userAgent, ct);
        return ParseCategories(json.RootElement);
    }

    public static async Task<IReadOnlyList<XtreamStream>> GetLiveStreamsAsync(HttpClient http, XtreamCredentials c, string? userAgent, CancellationToken ct)
    {
        using var json = await GetJsonAsync(http, c, "get_live_streams", userAgent, ct);
        return ParseStreams(json.RootElement);
    }

    private static async Task<JsonDocument> GetJsonAsync(HttpClient http, XtreamCredentials c, string? action, string? userAgent, CancellationToken ct,
        bool login = false)
    {
        var (response, _) = await LiveTvHttp.GetAsync(http, ApiUrl(c, action), userAgent, null, ct, atHome: c.AtHome);
        using (response)
        {
            if (login && (int)response.StatusCode is 401 or 403)
                throw new LiveTvException("The provider didn't accept the username or password.");
            if (!response.IsSuccessStatusCode) throw new LiveTvException($"The provider answered {(int)response.StatusCode}.");
            await using var body = await response.Content.ReadAsStreamAsync(ct);
            var text = await LiveTvHttp.ReadTextAsync(body, MaxResponseBytes, ct);
            try
            {
                return JsonDocument.Parse(text);
            }
            catch (JsonException)
            {
                throw new LiveTvException(text.TrimStart().StartsWith('<')
                    ? "That's not an Xtream Codes server (it answers with a web page)."
                    : "That's not an Xtream Codes server (its answer isn't JSON).");
            }
        }
    }

    // ---- Parsing (public for tests) ------------------------------------------------------------------------------------

    public static XtreamAccount ParseAccount(JsonElement root, DateTime now)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("user_info", out var user) || user.ValueKind != JsonValueKind.Object)
            throw new LiveTvException("That's not an Xtream Codes server (no account information).");
        if (Int(user, "auth") != 1)
            throw new LiveTvException("The provider didn't accept the username or password.");
        var formats = user.TryGetProperty("allowed_output_formats", out var f) && f.ValueKind == JsonValueKind.Array
            ? f.EnumerateArray().Select(x => Text(x)).OfType<string>().ToList()
            : [];
        var server = root.TryGetProperty("server_info", out var s) && s.ValueKind == JsonValueKind.Object ? s : default;
        return new XtreamAccount(
            Str(user, "status") ?? "Active",
            Long(user, "exp_date") is > 0 and var seconds ? DateTimeOffset.FromUnixTimeSeconds(seconds).UtcDateTime : null,
            Int(user, "max_connections") is > 0 and var max ? max : null,
            Int(user, "active_cons"),
            formats,
            server.ValueKind == JsonValueKind.Object ? Str(server, "timezone") : null,
            now);
    }

    public static IReadOnlyList<XtreamCategory> ParseCategories(JsonElement root) =>
        root.ValueKind != JsonValueKind.Array ? []
            : root.EnumerateArray()
                .Where(c => c.ValueKind == JsonValueKind.Object)
                .Select(c => (Id: Str(c, "category_id"), Name: Str(c, "category_name")))
                .Where(c => c.Id is not null)
                .Select(c => new XtreamCategory(c.Id!, string.IsNullOrWhiteSpace(c.Name) ? c.Id! : c.Name.Trim()))
                .ToList();

    public static IReadOnlyList<XtreamStream> ParseStreams(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Array) return [];
        var streams = new List<XtreamStream>();
        foreach (var s in root.EnumerateArray())
        {
            if (s.ValueKind != JsonValueKind.Object || Int(s, "stream_id") is not { } id) continue;
            var name = Str(s, "name")?.Trim();
            streams.Add(new XtreamStream(id, string.IsNullOrEmpty(name) ? $"Channel {id}" : name, Str(s, "num"), Str(s, "stream_icon"),
                Str(s, "epg_channel_id"), Str(s, "category_id"),
                Int(s, "tv_archive") == 1 ? Math.Max(0, Int(s, "tv_archive_duration") ?? 0) : 0));
        }
        return streams;
    }

    /// <summary>A string, number or boolean as text; null for null, empty or missing.</summary>
    private static string? Str(JsonElement o, string name) => o.TryGetProperty(name, out var v) ? Text(v) : null;

    private static string? Text(JsonElement v) => v.ValueKind switch
    {
        JsonValueKind.String => v.GetString() is { Length: > 0 } s ? s : null,
        JsonValueKind.Number => v.GetRawText(),
        JsonValueKind.True => "1",
        JsonValueKind.False => "0",
        _ => null,
    };

    private static long? Long(JsonElement o, string name) =>
        Str(o, name) is { } s && double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? (long)d : null;

    private static int? Int(JsonElement o, string name) => Long(o, name) is { } l and >= int.MinValue and <= int.MaxValue ? (int)l : null;
}
