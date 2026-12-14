using System.Globalization;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;

namespace StroopwafelCast.Core.LiveTv;

/// <summary>
/// A user name and password a server asks for with a 401 (tvheadend's HTTP login). Never printed: <see cref="ToString"/>
/// leaves the password out.
/// </summary>
public sealed record HttpLogin(string Username, string Password)
{
    public override string ToString() => $"HttpLogin {{ Username = {Username} }}";
}

/// <summary>
/// Answers a 401's challenge (<c>WWW-Authenticate</c>): Digest (RFC 7616: MD5 or SHA-256, with or without
/// <c>-sess</c>, qop auth or none) or Basic. Only asked for by <see cref="LiveTvHttp.GetAsync"/>, which sends the
/// answer to the host that asked, never to another one a redirect leads to.
/// </summary>
public static class HttpChallenge
{
    /// <summary>The Authorization header value for a GET of <paramref name="url"/>, or null when no challenge can be answered.</summary>
    public static string? Answer(HttpResponseMessage unauthorized, HttpLogin login, Uri url, string? cnonce = null)
    {
        string? basic = null;
        foreach (var challenge in unauthorized.Headers.WwwAuthenticate)
        {
            if (challenge.Scheme.Equals("Digest", StringComparison.OrdinalIgnoreCase)
                && Digest(Parameters(challenge.Parameter), login, url, cnonce) is { } digest)
                return digest;
            if (challenge.Scheme.Equals("Basic", StringComparison.OrdinalIgnoreCase)) basic ??= Basic(login);
        }
        return basic;
    }

    public static string Basic(HttpLogin login) =>
        "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes($"{login.Username}:{login.Password}"));

    private static string? Digest(Dictionary<string, string> p, HttpLogin login, Uri url, string? cnonce)
    {
        if (!p.TryGetValue("realm", out var realm) || !p.TryGetValue("nonce", out var nonce)) return null;
        var algorithm = p.GetValueOrDefault("algorithm") ?? "MD5";
        var session = algorithm.EndsWith("-sess", StringComparison.OrdinalIgnoreCase);
        Func<string, string>? hash = (session ? algorithm[..^5] : algorithm).ToUpperInvariant() switch
        {
            "MD5" => s => Hex(MD5.HashData(Encoding.UTF8.GetBytes(s))),
            "SHA-256" => s => Hex(SHA256.HashData(Encoding.UTF8.GetBytes(s))),
            _ => null, // SHA-512-256 has no .NET implementation
        };
        if (hash is null) return null;
        var qops = p.GetValueOrDefault("qop")?.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries) ?? [];
        var qop = qops.FirstOrDefault(q => q.Equals("auth", StringComparison.OrdinalIgnoreCase));
        if (qops.Length > 0 && qop is null) return null; // only auth-int offered
        cnonce ??= Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8));
        const string count = "00000001";
        var uri = url.PathAndQuery;
        var a1 = hash($"{login.Username}:{realm}:{login.Password}");
        if (session) a1 = hash($"{a1}:{nonce}:{cnonce}");
        var a2 = hash($"GET:{uri}");
        var response = qop is null ? hash($"{a1}:{nonce}:{a2}") : hash($"{a1}:{nonce}:{count}:{cnonce}:{qop}:{a2}");
        var header = new StringBuilder("Digest ");
        header.Append(CultureInfo.InvariantCulture, $"username=\"{Quote(login.Username)}\", realm=\"{Quote(realm)}\", nonce=\"{Quote(nonce)}\", uri=\"{Quote(uri)}\"");
        header.Append(CultureInfo.InvariantCulture, $", algorithm={algorithm}, response=\"{response}\"");
        if (qop is not null) header.Append(CultureInfo.InvariantCulture, $", qop={qop}, nc={count}, cnonce=\"{cnonce}\"");
        if (p.TryGetValue("opaque", out var opaque)) header.Append(CultureInfo.InvariantCulture, $", opaque=\"{Quote(opaque)}\"");
        return header.ToString();
    }

    /// <summary>A challenge's <c>key=value, key="quoted, value"</c> list.</summary>
    public static Dictionary<string, string> Parameters(string? text)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrEmpty(text)) return result;
        var i = 0;
        while (i < text.Length)
        {
            while (i < text.Length && (text[i] == ',' || char.IsWhiteSpace(text[i]))) i++;
            var start = i;
            while (i < text.Length && text[i] != '=' && text[i] != ',') i++;
            var key = text[start..i].Trim();
            if (i >= text.Length || text[i] != '=')
            {
                continue;
            }
            i++; // '='
            while (i < text.Length && char.IsWhiteSpace(text[i])) i++;
            var value = new StringBuilder();
            if (i < text.Length && text[i] == '"')
            {
                i++;
                while (i < text.Length && text[i] != '"')
                {
                    if (text[i] == '\\' && i + 1 < text.Length) i++;
                    value.Append(text[i++]);
                }
                i++; // closing quote
            }
            else
            {
                while (i < text.Length && text[i] != ',') value.Append(text[i++]);
            }
            if (key.Length > 0) result[key] = value.ToString().Trim();
        }
        return result;
    }

    private static string Quote(string value) => value.Replace("\\", "\\\\").Replace("\"", "\\\"");

    private static string Hex(byte[] bytes) => Convert.ToHexStringLower(bytes);

    /// <summary>Sets a request's Authorization header to an answer from <see cref="Answer"/>.</summary>
    public static void Apply(HttpRequestMessage request, string authorization)
    {
        var space = authorization.IndexOf(' ');
        request.Headers.Authorization = space < 0
            ? new AuthenticationHeaderValue(authorization)
            : new AuthenticationHeaderValue(authorization[..space], authorization[(space + 1)..]);
    }
}
