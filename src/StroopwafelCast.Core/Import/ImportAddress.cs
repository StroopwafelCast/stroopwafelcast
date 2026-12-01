namespace StroopwafelCast.Core.Import;

public static class ImportAddress
{
    /// <summary>
    /// A server's base URL from what an admin types or pastes: "192.168.1.10:8096" gets http:// (and
    /// <paramref name="defaultPort"/> when no port was typed: Plex's 32400), and a pasted web page ("…/web/#/home",
    /// "…/jellyfin/web/index.html", Plex's "…/web/index.html#!/") is cut back to the server, keeping a base path.
    /// </summary>
    public static Uri? Parse(string? input, int? defaultPort = null)
    {
        var text = input?.Trim();
        if (string.IsNullOrEmpty(text)) return null;
        var typedScheme = text.Contains("://", StringComparison.Ordinal);
        if (!typedScheme) text = "http://" + text;
        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") || uri.Host.Length == 0)
            return null;

        var port = uri.Port;
        if (!typedScheme && defaultPort is { } fallback && uri.IsDefaultPort && !HasPort(text))
            port = fallback;
        var path = uri.AbsolutePath;
        var web = path.IndexOf("/web/", StringComparison.OrdinalIgnoreCase);
        if (web >= 0) path = path[..web];
        else if (path.EndsWith("/web", StringComparison.OrdinalIgnoreCase)) path = path[..^4];
        path = path.TrimEnd('/') + "/";
        return new UriBuilder(uri.Scheme, uri.Host, port, path).Uri;
    }

    private static bool HasPort(string url)
    {
        var authority = url[(url.IndexOf("://", StringComparison.Ordinal) + 3)..];
        var end = authority.IndexOfAny(['/', '?', '#']);
        if (end >= 0) authority = authority[..end];
        var bracket = authority.LastIndexOf(']');
        return authority.LastIndexOf(':') > bracket;
    }
}
