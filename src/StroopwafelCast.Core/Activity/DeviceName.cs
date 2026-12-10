namespace StroopwafelCast.Core.Activity;

/// <summary>
/// A user agent as people say it: "Chrome on Windows", "Safari on iPhone", "StroopwafelCast app on iPhone" or on Xbox
/// (pure). Edge on an Xbox says Windows like a PC; only the Xbox app's WebView2 adds "Xbox StroopwafelCastXbox/…". The
/// phone app says "StroopwafelCastApp/…" with Android or iPhone (docs/phone-app.md).
/// </summary>
public static class DeviceName
{
    public static string? Of(string? userAgent)
    {
        if (string.IsNullOrWhiteSpace(userAgent)) return null;
        var ua = userAgent;
        var device = Has(ua, "iPhone") ? "iPhone"
            : Has(ua, "iPad") ? "iPad"
            : Has(ua, "Android") ? "Android"
            : Has(ua, "Xbox") ? "Xbox"
            : Has(ua, "Windows") ? "Windows"
            : Has(ua, "CrOS") ? "ChromeOS"
            : Has(ua, "Macintosh") ? "Mac"
            : Has(ua, "Linux") ? "Linux"
            : null;
        var apple = device is "iPhone" or "iPad";
        var browser = Has(ua, "StroopwafelCastXbox/") || Has(ua, "StroopwafelCastApp/") ? "StroopwafelCast app"
            : Has(ua, "Edg/") || Has(ua, "EdgiOS/") || Has(ua, "EdgA/") ? "Edge"
            : Has(ua, "OPR/") ? "Opera"
            : Has(ua, "Firefox/") || Has(ua, "FxiOS/") ? "Firefox"
            : Has(ua, "CriOS/") || Has(ua, "Chrome/") ? "Chrome"
            : Has(ua, "Safari/") ? "Safari"
            // Apple's WebKit without "Safari": the app added to the home screen.
            : apple && Has(ua, "AppleWebKit") ? "StroopwafelCast app"
            : null;
        return (browser, device) switch
        {
            (null, null) => null,
            (null, _) => device,
            (_, null) => browser,
            _ => $"{browser} on {device}",
        };
    }

    private static bool Has(string ua, string token) => ua.Contains(token, StringComparison.Ordinal);
}
