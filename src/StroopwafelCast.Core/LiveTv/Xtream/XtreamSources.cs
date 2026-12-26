using System.Globalization;
using System.Text.Json;
using StroopwafelCast.Core.Configuration;
using StroopwafelCast.Core.Entities;

namespace StroopwafelCast.Core.LiveTv.Xtream;

/// <summary>
/// An Xtream source as it's stored: the server in <see cref="M3uSource.Location"/>, the password encrypted, channels
/// as <c>xtream:{stream id}</c> links (so the password is in one row, and a new password needs no refresh), turned into
/// real stream URLs only when something plays them.
/// </summary>
public static class XtreamSources
{
    public const string LinkScheme = "xtream:";

    public static string Link(int streamId) => LinkScheme + streamId.ToString(CultureInfo.InvariantCulture);

    public static bool IsLink(string url) => url.StartsWith(LinkScheme, StringComparison.Ordinal);

    public static int? StreamId(string url) =>
        IsLink(url) && int.TryParse(url.AsSpan(LinkScheme.Length), NumberStyles.None, CultureInfo.InvariantCulture, out var id) ? id : null;

    /// <summary>The <see cref="EpgSource.Location"/> of an account's own guide.</summary>
    public static string GuideLocation(Guid sourceId) => LinkScheme + sourceId.ToString("N");

    public static XtreamCredentials? Credentials(M3uSource source, ISecretProtector secrets) =>
        source.Kind == PlaylistKind.Xtream && XtreamClient.Server(source.Location) is { } server && source.Username is { Length: > 0 } user
        && source.ProtectedPassword is { } protectedPassword && secrets.Unprotect(protectedPassword) is { } password
            ? new XtreamCredentials(server, user, password, source.AtHome == true)
            : null;

    public static XtreamAccount? Account(string? json)
    {
        if (string.IsNullOrEmpty(json)) return null;
        try
        {
            return JsonSerializer.Deserialize<XtreamAccount>(json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static string Serialize(XtreamAccount account) => JsonSerializer.Serialize(account);

    /// <summary>How many channels may stream at once: the admin's number and the account's own, the lower; null without either.</summary>
    public static int? Limit(int? adminMax, XtreamAccount? account) =>
        (adminMax, account?.MaxConnections) switch
        {
            ({ } a, { } b) => Math.Min(a, b),
            ({ } a, null) => a,
            (null, { } b) => b,
            _ => null,
        };

    /// <summary>
    /// The URL to play a channel at: its own link, or for an <c>xtream:</c> link the account's stream URL (MPEG-TS
    /// when the channel is, else HLS). Null when the password can't be read (the keys changed).
    /// </summary>
    public static string? StreamUrl(M3uSource source, string channelUrl, ChannelKind kind, ISecretProtector secrets) =>
        StreamId(channelUrl) is not { } id ? channelUrl
            : Credentials(source, secrets) is { } credentials ? XtreamClient.StreamUrl(credentials, id, kind == ChannelKind.Ts).AbsoluteUri
            : null;
}
