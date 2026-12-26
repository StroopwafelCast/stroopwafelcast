using StroopwafelCast.Core.Configuration;
using StroopwafelCast.Core.Data;
using StroopwafelCast.Core.Entities;
using StroopwafelCast.Core.LiveTv.Tuners;
using StroopwafelCast.Core.LiveTv.Tvheadend;
using StroopwafelCast.Core.LiveTv.Xtream;
using Microsoft.EntityFrameworkCore;

namespace StroopwafelCast.Core.LiveTv;

/// <summary>What it takes to stream a channel: from a tuner, or from a playlist (and how), or why it can't.</summary>
public abstract record ResolvedChannel
{
    public sealed record Tuner(TunerChannel Channel) : ResolvedChannel;

    /// <summary>
    /// A playlist channel (its <see cref="PlaylistChannel.StreamUrl"/> is the stream itself, an Xtream link built with the
    /// account's login); <paramref name="StoredLink"/> is the link as stored, <paramref name="Kind"/> and
    /// <paramref name="Converted"/> what the channel row says.
    /// </summary>
    public sealed record Playlist(PlaylistChannel Channel, string StoredLink, ChannelKind Kind, bool Converted) : ResolvedChannel;

    /// <summary>A stream StroopwafelCast can't play (DASH, a file, RTMP…).</summary>
    public sealed record Unsupported : ResolvedChannel;

    /// <summary>It can't stream now: 409 with this title (moved, the account's password can't be read).</summary>
    public sealed record Conflict(string Title) : ResolvedChannel;

    public sealed record Missing : ResolvedChannel;
}

/// <summary>Turns a channel row into what <see cref="TunerHub"/> or <see cref="PlaylistHub"/> needs: for Play and for recordings.</summary>
public static class ChannelResolver
{
    /// <param name="includeHidden">Recordings keep recording a channel the admin hid since.</param>
    /// <param name="convert">The browser couldn't decode it as it is: it plays converted.</param>
    public static async Task<ResolvedChannel> ResolveAsync(StroopwafelCastDbContext db, ISecretProtector secrets, Guid id, bool includeHidden, bool convert,
        CancellationToken ct)
    {
        var row = await db.TvChannels.AsNoTracking().Where(c => c.Id == id && (includeHidden || !c.Hidden))
            .Select(c => new
            {
                c.StreamUrl, c.Name, c.TunerSourceId, c.TunerMuxId, c.ServiceId, c.M3uSourceId, Kind = c.SniffedKind ?? c.Kind, c.Convert, c.UserAgent,
                c.Referrer,
            })
            .FirstOrDefaultAsync(ct);
        if (row is null) return new ResolvedChannel.Missing();
        if (row.TunerSourceId is not null)
        {
            var mux = await db.TunerMuxes.AsNoTracking().Where(m => m.Id == row.TunerMuxId)
                .Join(db.TunerSources, m => m.TunerSourceId, s => s.Id, (m, s) => new { s.DeviceKey, m.System, m.FrequencyHz, m.BandwidthHz, m.PlpId })
                .FirstOrDefaultAsync(ct);
            if (mux is null || row.ServiceId is not { } serviceId) return new ResolvedChannel.Conflict("This channel moved: scan for channels again.");
            return new ResolvedChannel.Tuner(new TunerChannel(id, row.Name, mux.DeviceKey,
                new TuneRequest(mux.System, mux.FrequencyHz, mux.BandwidthHz, mux.PlpId), serviceId));
        }
        if (row.Kind == ChannelKind.Unsupported) return new ResolvedChannel.Unsupported();

        var source = await db.M3uSources.AsNoTracking().FirstOrDefaultAsync(s => s.Id == row.M3uSourceId, ct);
        if (source is null) return new ResolvedChannel.Missing();
        if (source.Kind == PlaylistKind.Tvheadend)
        {
            // A tvheadend channel's link becomes a stream URL on the server's current address, sent with its login.
            if (TvheadendSources.Credentials(source, secrets) is not { } credentials)
                return new ResolvedChannel.Conflict("The tvheadend password can't be read any more: enter it again in Administration.");
            if (TvheadendSources.ChannelId(row.StreamUrl) is not { } channelId) return new ResolvedChannel.Missing();
            return new ResolvedChannel.Playlist(new PlaylistChannel(id, row.Name, source.Id, source.Name, source.MaxStreams,
                TvheadendClient.StreamUrl(credentials.Server, channelId).AbsoluteUri, row.UserAgent ?? source.UserAgent, null, PlaylistPlayMode.ConvertTs,
                Login: credentials.Login, SourceKind: PlaylistKind.Tvheadend, AtHome: credentials.AtHome), row.StreamUrl, ChannelKind.Ts, row.Convert);
        }
        // An Xtream channel's link becomes the account's stream URL only now (the password is in one row).
        if (XtreamSources.StreamUrl(source, row.StreamUrl, row.Kind, secrets) is not { } streamUrl)
            return new ResolvedChannel.Conflict("The account's password can't be read any more: enter it again in Administration.");
        var account = source.Kind == PlaylistKind.Xtream ? XtreamSources.Account(source.AccountJson) : null;
        var limit = XtreamSources.Limit(source.MaxStreams, account);
        var refused = source.Kind != PlaylistKind.Xtream ? null
            : "The provider refused the stream: " + (account?.MaxConnections is { } connections
                ? $"are all {connections} of the account's connections in use? "
                : "are all the account's connections in use? ") + "Another app on this account counts too.";
        var mode = row.Kind == ChannelKind.Ts ? PlaylistPlayMode.ConvertTs
            : row.Convert || convert ? PlaylistPlayMode.ConvertHls
            : PlaylistPlayMode.Proxy;
        return new ResolvedChannel.Playlist(new PlaylistChannel(id, row.Name, source.Id, source.Name, limit, streamUrl,
            row.UserAgent ?? source.UserAgent, row.Referrer ?? source.Referrer, mode, refused, AtHome: source.AtHome == true), row.StreamUrl, row.Kind, row.Convert);
    }
}
