using StroopwafelCast.Core.Network;

namespace StroopwafelCast.Core.LiveTv;

/// <summary>
/// Whether a source (a playlist, account, tvheadend server or guide) is at home. Such a source may lead to other
/// addresses at home: its channels, logos and guide. One on the internet never may. Decided when an administrator saves
/// the source, and kept (<c>AtHome</c>): a provider can point its name at our network later.
/// </summary>
public static class SourceHome
{
    /// <summary>A file on the server is the administrator's own, so at home. Null: the name can't be looked up now.</summary>
    public static async Task<bool?> LookAsync(string location, CancellationToken ct) =>
        LiveTvHttp.AsUrl(location) is { } url ? await HomeAddresses.ContainsAsync(url.IdnHost, ct) : true;
}
