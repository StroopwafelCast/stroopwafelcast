using System.Text.Json;
using StroopwafelCast.Core.Configuration;
using StroopwafelCast.Core.Entities;

namespace StroopwafelCast.Core.LiveTv.Tvheadend;

/// <summary>
/// A tvheadend source as it's stored: the server in <see cref="M3uSource.Location"/>, the user name and the password
/// (encrypted) when it asks for a login, channels as <c>tvh:{channel uuid}</c> links that become stream URLs on the
/// server's current address only when something plays them, and the server's guide as a guide that goes with it.
/// </summary>
public static class TvheadendSources
{
    public const string LinkScheme = "tvh:";

    public static string Link(string channelId) => LinkScheme + channelId;

    public static bool IsLink(string url) => url.StartsWith(LinkScheme, StringComparison.Ordinal);

    public static string? ChannelId(string url) => IsLink(url) && url.Length > LinkScheme.Length ? url[LinkScheme.Length..] : null;

    /// <summary>The <see cref="EpgSource.Location"/> of the server's own guide.</summary>
    public static string GuideLocation(Guid sourceId) => LinkScheme + sourceId.ToString("N");

    /// <summary>The server and its login; null when it isn't a tvheadend source or its password can't be read (the keys changed).</summary>
    public static TvheadendCredentials? Credentials(M3uSource source, ISecretProtector secrets)
    {
        if (source.Kind != PlaylistKind.Tvheadend || TvheadendClient.Server(source.Location) is not { } server) return null;
        if (source.Username is not { Length: > 0 } user) return new TvheadendCredentials(server, null, source.AtHome == true);
        return source.ProtectedPassword is { } protectedPassword && secrets.Unprotect(protectedPassword) is { } password
            ? new TvheadendCredentials(server, new HttpLogin(user, password), source.AtHome == true)
            : null;
    }

    public static TvheadendServer? Server(string? json)
    {
        if (string.IsNullOrEmpty(json)) return null;
        try
        {
            return JsonSerializer.Deserialize<TvheadendServer>(json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static string Serialize(TvheadendServer server) => JsonSerializer.Serialize(server);
}
