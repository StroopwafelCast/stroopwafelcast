using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using StroopwafelCast.Core.Configuration;
using StroopwafelCast.Core.Data;
using StroopwafelCast.Core.Entities;
using StroopwafelCast.Core.Images;
using StroopwafelCast.Core.Network;
using StroopwafelCast.Core.LiveTv.Tvheadend;
using StroopwafelCast.Core.LiveTv.Xtream;
using StroopwafelCast.Core.Radio;
using StroopwafelCast.Core.Scanning;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using StroopwafelCast.Core.IO;

namespace StroopwafelCast.Core.LiveTv;

/// <summary>What a check of a playlist, Xtream account, tvheadend server or guide found, before it's added.</summary>
public sealed record SourceCheck(bool Ok, string? Error, int ChannelCount, IReadOnlyList<string> GuideUrls,
    IReadOnlyList<GroupCount>? Groups = null, XtreamAccount? Account = null, TvheadendServer? Server = null);

/// <summary>
/// Refreshes playlists and guides and keeps channels mapped to guide channels. Runs on <see cref="LiveTvQueue"/>.
/// A failed refresh keeps the last good data and records the error on the source. Guide files are kept in
/// data/cache/epg so a mapping change re-imports without downloading again; programmes are only imported for mapped
/// channels, from 6 hours ago to 7 days ahead.
/// </summary>
public sealed class LiveTvRefresher(
    IDbContextFactory<StroopwafelCastDbContext> dbFactory,
    IHttpClientFactory http,
    StroopwafelCastPaths paths,
    ImageStore images,
    ISecretProtector secrets,
    TimeProvider time,
    ILogger<LiveTvRefresher> logger)
{
    public const int MaxPlaylistBytes = 32 * 1024 * 1024;
    public const long MaxGuideBytes = 512L * 1024 * 1024;
    private static readonly TimeSpan PastWindow = TimeSpan.FromHours(6);
    private static readonly TimeSpan FutureWindow = TimeSpan.FromDays(7);
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(60);

    private readonly string _epgDir = Path.Combine(paths.CacheDir, "epg");

    public Task RunAsync(LiveTvJob job, CancellationToken ct) => job.Kind switch
    {
        LiveTvJobKind.RefreshPlaylist => RefreshPlaylistAsync(job.SourceId!.Value, ct),
        LiveTvJobKind.RefreshGuide => RefreshGuideAsync(job.SourceId!.Value, ct),
        _ => RemapAsync([], ct),
    };

    /// <summary>Where a guide is read from: the downloaded copy for URLs and an Xtream account's guide, the file itself otherwise.</summary>
    public string GuidePath(EpgSource source) =>
        LiveTvHttp.AsUrl(source.Location) is null && source.M3uSourceId is null ? source.Location.Trim() : Path.Combine(_epgDir, source.Id.ToString("N"));

    /// <summary>Removes a deleted guide's downloaded copy.</summary>
    public void DeleteGuideFile(Guid sourceId)
    {
        try
        {
            File.Delete(Path.Combine(_epgDir, sourceId.ToString("N")));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning("Could not delete the guide file of {Source}: {Message}", sourceId, ex.Message);
        }
    }

    // ---- Checking a source before it's added -----------------------------------------------------------------------

    public async Task<SourceCheck> CheckAsync(bool guide, string location, string? userAgent, string? referrer, CancellationToken ct)
    {
        try
        {
            // An administrator typed it, at home or not.
            var atHome = await SourceHome.LookAsync(location, ct) == true;
            if (!guide)
            {
                var playlist = await LoadPlaylistAsync(location, userAgent, referrer, atHome, ct);
                playlist = playlist with { GuideUrls = Guides(playlist, atHome) };
                return playlist.Entries.Count == 0
                    ? new SourceCheck(false, "The playlist has no channels.", 0, playlist.GuideUrls)
                    : new SourceCheck(true, null, playlist.Entries.Count, playlist.GuideUrls, PlaylistGroups.Count(playlist.Entries));
            }
            // Only up to the first programme: enough to know it's a guide, without reading (or downloading) it all.
            List<XmltvChannel> channels;
            if (LiveTvHttp.AsUrl(location) is { } url)
            {
                using var timeout = Timeout(ct);
                var (response, _) = await LiveTvHttp.GetAsync(http.CreateClient(LiveTvHttp.ClientName), url, userAgent, referrer, timeout.Token, atHome: atHome);
                using (response)
                {
                    response.EnsureSuccessStatusCode();
                    await using var body = await response.Content.ReadAsStreamAsync(timeout.Token);
                    channels = await Task.Run(() => XmltvReader.ReadChannels(XmltvReader.Decompress(body), stopAtFirstProgramme: true, timeout.Token), timeout.Token);
                }
            }
            else
            {
                channels = await Task.Run(() =>
                {
                    using var stream = XmltvReader.Open(location.Trim());
                    return XmltvReader.ReadChannels(stream, stopAtFirstProgramme: true, ct);
                }, ct);
            }
            return channels.Count == 0
                ? new SourceCheck(false, "The guide lists no channels.", 0, [])
                : new SourceCheck(true, null, channels.Count, []);
        }
        catch (Exception ex) when (IsSourceError(ex, ct))
        {
            return new SourceCheck(false, LiveTvHttp.Describe(ex), 0, []);
        }
    }

    /// <summary>An Xtream account: its login and status, its live channels and their groups.</summary>
    public async Task<SourceCheck> CheckXtreamAsync(XtreamCredentials credentials, string? userAgent, CancellationToken ct)
    {
        XtreamAccount? account = null;
        try
        {
            using var timeout = Timeout(ct);
            credentials = credentials with { AtHome = await SourceHome.LookAsync(credentials.Server.AbsoluteUri, ct) == true };
            var client = http.CreateClient(LiveTvHttp.ClientName);
            account = await XtreamClient.GetAccountAsync(client, credentials, userAgent, Now, timeout.Token);
            if (!account.IsActive) return new SourceCheck(false, $"The account is {account.Status.ToLowerInvariant()}.", 0, [], null, account);
            var playlist = await LoadXtreamChannelsAsync(credentials, userAgent, false, timeout.Token);
            return playlist.Entries.Count == 0
                ? new SourceCheck(false, "The account has no live channels.", 0, [], [], account)
                : new SourceCheck(true, null, playlist.Entries.Count, [], PlaylistGroups.Count(playlist.Entries), account);
        }
        catch (Exception ex) when (IsSourceError(ex, ct))
        {
            return new SourceCheck(false, LiveTvHttp.Describe(ex), 0, [], null, account);
        }
    }

    /// <summary>A tvheadend server: its login and version, its TV channels and their groups.</summary>
    public async Task<SourceCheck> CheckTvheadendAsync(TvheadendCredentials credentials, string? userAgent, CancellationToken ct)
    {
        TvheadendServer? server = null;
        try
        {
            using var timeout = Timeout(ct);
            credentials = credentials with { AtHome = await SourceHome.LookAsync(credentials.Server.AbsoluteUri, ct) == true };
            server = await TvheadendClient.GetServerAsync(http.CreateClient(LiveTvHttp.ClientName), credentials, userAgent, Now, timeout.Token);
            var playlist = await LoadTvheadendChannelsAsync(credentials, userAgent, timeout.Token);
            return playlist.Entries.Count == 0
                ? new SourceCheck(false, "tvheadend has no TV channels this user may watch.", 0, [], [], Server: server)
                : new SourceCheck(true, null, playlist.Entries.Count, [], PlaylistGroups.Count(playlist.Entries), Server: server);
        }
        catch (Exception ex) when (IsSourceError(ex, ct))
        {
            return new SourceCheck(false, LiveTvHttp.Describe(ex), 0, [], null, Server: server);
        }
    }

    /// <summary>
    /// A tvheadend server's TV channels as playlist entries (<c>tvh:{uuid}</c> links, MPEG-TS, so always converted;
    /// tvg-id = the uuid, which is the channel's id in tvheadend's XMLTV), in number order.
    /// </summary>
    private async Task<M3uPlaylist> LoadTvheadendChannelsAsync(TvheadendCredentials credentials, string? userAgent, CancellationToken ct)
    {
        var client = http.CreateClient(LiveTvHttp.ClientName);
        var tags = await TvheadendClient.GetTagsAsync(client, credentials, userAgent, ct);
        var channels = await TvheadendClient.GetChannelsAsync(client, credentials, userAgent, ct);
        var entries = TvheadendClient.TvChannels(channels, tags)
            .Select(c =>
            {
                var attributes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["tvg-id"] = c.Channel.Id };
                if (TvheadendClient.IconUrl(credentials.Server, c.Channel.Icon) is { } icon) attributes["tvg-logo"] = icon;
                if (c.Channel.Number is { } number) attributes["tvg-chno"] = number;
                if (c.Group is { } group) attributes["group-title"] = group;
                return new M3uEntry(c.Channel.Name, TvheadendSources.Link(c.Channel.Id), attributes, null, null) { KnownKind = ChannelKind.Ts };
            })
            .ToList();
        return new M3uPlaylist([], entries);
    }

    /// <summary>An Xtream account's live channels as playlist entries (<c>xtream:{id}</c> links), in its category order.</summary>
    private async Task<M3uPlaylist> LoadXtreamChannelsAsync(XtreamCredentials credentials, string? userAgent, bool ts, CancellationToken ct)
    {
        var client = http.CreateClient(LiveTvHttp.ClientName);
        var categories = await XtreamClient.GetLiveCategoriesAsync(client, credentials, userAgent, ct);
        var streams = await XtreamClient.GetLiveStreamsAsync(client, credentials, userAgent, ct);
        var names = categories.DistinctBy(c => c.Id).ToDictionary(c => c.Id, c => c.Name);
        var order = categories.Select((c, i) => (c.Id, i)).DistinctBy(c => c.Id).ToDictionary(c => c.Id, c => c.i);
        var entries = streams
            .OrderBy(s => s.CategoryId is { } c && order.TryGetValue(c, out var i) ? i : int.MaxValue)
            .Select(s =>
            {
                var attributes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                if (s.EpgChannelId is { } epg) attributes["tvg-id"] = epg;
                if (s.Icon is { } icon) attributes["tvg-logo"] = icon;
                if (s.Number is { } number) attributes["tvg-chno"] = number;
                if (s.CategoryId is { } category) attributes["group-title"] = names.GetValueOrDefault(category) ?? category;
                return new M3uEntry(s.Name, XtreamSources.Link(s.StreamId), attributes, null, null)
                {
                    KnownKind = ts ? ChannelKind.Ts : ChannelKind.Hls,
                };
            })
            .ToList();
        return new M3uPlaylist([], entries);
    }

    /// <summary>
    /// Fills in whether sources from before this was kept are at home. False when a name couldn't be looked up: the
    /// network isn't there yet, try again.
    /// </summary>
    public async Task<bool> LearnHomeAsync(CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var all = true;
        foreach (var source in await db.M3uSources.AsNoTracking().Where(s => s.AtHome == null).Select(s => new { s.Id, s.Location }).ToListAsync(ct))
        {
            if (await SourceHome.LookAsync(source.Location, ct) is { } home)
                await db.M3uSources.Where(s => s.Id == source.Id && s.AtHome == null).ExecuteUpdateAsync(u => u.SetProperty(s => s.AtHome, home), ct);
            else all = false;
        }
        var guides = db.EpgSources.Where(s => s.Kind == EpgSourceKind.Xmltv && s.M3uSourceId == null);
        foreach (var guide in await guides.AsNoTracking().Where(s => s.AtHome == null).Select(s => new { s.Id, s.Location }).ToListAsync(ct))
        {
            if (await SourceHome.LookAsync(guide.Location, ct) is { } home)
                await db.EpgSources.Where(s => s.Id == guide.Id && s.AtHome == null).ExecuteUpdateAsync(u => u.SetProperty(s => s.AtHome, home), ct);
            else all = false;
        }
        return all;
    }

    // ---- Playlists -------------------------------------------------------------------------------------------------

    public async Task RefreshPlaylistAsync(Guid sourceId, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var source = await db.M3uSources.FirstOrDefaultAsync(s => s.Id == sourceId, ct);
        if (source is null) return;
        source.LastAttemptAt = Now;
        source.AtHome ??= await SourceHome.LookAsync(source.Location, ct);

        M3uPlaylist playlist;
        try
        {
            if (source.Kind == PlaylistKind.Xtream)
            {
                var credentials = XtreamSources.Credentials(source, secrets)
                                  ?? throw new LiveTvException("The account's password can't be read any more: enter it again.");
                using var timeout = Timeout(ct);
                var account = await XtreamClient.GetAccountAsync(http.CreateClient(LiveTvHttp.ClientName), credentials, source.UserAgent, Now, timeout.Token);
                source.AccountJson = XtreamSources.Serialize(account);
                if (!account.IsActive) throw new LiveTvException($"The account is {account.Status.ToLowerInvariant()}; the previous channels were kept.");
                playlist = await LoadXtreamChannelsAsync(credentials, source.UserAgent, source.PreferTs || !account.OffersHls, timeout.Token);
                if (playlist.Entries.Count == 0) throw new LiveTvException("The account has no live channels; the previous channels were kept.");
            }
            else if (source.Kind == PlaylistKind.Tvheadend)
            {
                var credentials = TvheadendSources.Credentials(source, secrets)
                                  ?? throw new LiveTvException("The tvheadend password can't be read any more: enter it again.");
                using var timeout = Timeout(ct);
                var server = await TvheadendClient.GetServerAsync(http.CreateClient(LiveTvHttp.ClientName), credentials, source.UserAgent, Now, timeout.Token);
                source.AccountJson = TvheadendSources.Serialize(server);
                playlist = await LoadTvheadendChannelsAsync(credentials, source.UserAgent, timeout.Token);
                if (playlist.Entries.Count == 0) throw new LiveTvException("tvheadend has no TV channels this user may watch; the previous channels were kept.");
            }
            else
            {
                playlist = await LoadPlaylistAsync(source.Location, source.UserAgent, source.Referrer, source.AtHome == true, ct);
                if (playlist.Entries.Count == 0) throw new LiveTvException("The playlist has no channels; the previous channels were kept.");
            }
        }
        catch (Exception ex) when (IsSourceError(ex, ct))
        {
            source.LastError = Limit(LiveTvHttp.Describe(ex), 1024);
            await db.SaveChangesAsync(ct);
            logger.LogWarning("Playlist {Name} could not be refreshed: {Error}", source.Name, source.LastError);
            return;
        }

        if (source.Purpose == SourcePurpose.Radio)
        {
            // Radio stations: no guides, no channel numbers.
            await RadioPlaylists.ApplyAsync(db, source, playlist, ct);
            source.ChannelCount = playlist.Entries.Count;
            source.GuideUrlsJson = null;
            source.LastRefreshAt = Now;
            source.LastError = null;
            await db.SaveChangesAsync(ct);
            logger.LogInformation("Radio playlist {Name}: {Count} stations", source.Name, playlist.Entries.Count);
            await images.SweepAsync(ct);
            return;
        }

        // Only the chosen groups (all without a choice); every group is remembered with its count for the picker.
        var groups = PlaylistGroups.Count(playlist.Entries);
        source.GroupsJson = PlaylistGroups.Write(groups);
        if (PlaylistGroups.Names(source.IncludedGroupsJson) is { } included)
        {
            source.KnownGroupsJson ??= PlaylistGroups.Write(groups.Select(g => g.Name));
            playlist = playlist with { Entries = playlist.Entries.Where(e => included.Contains(e.Group ?? "")).ToList() };
        }

        var existing = await db.TvChannels.Where(c => c.M3uSourceId == sourceId).ToListAsync(ct);
        var matches = ChannelMatcher.Match(
            existing.Select(c => (c.Id, new ChannelIdentity(c.TvgId, c.StreamUrl, c.SourceName ?? c.Name))).ToList(),
            playlist.Entries.Select(e => new ChannelIdentity(e.TvgId, e.Url, e.Name)).ToList());
        var byId = existing.ToDictionary(c => c.Id);
        var kept = new HashSet<Guid>();
        for (var i = 0; i < playlist.Entries.Count; i++)
        {
            var entry = playlist.Entries[i];
            TvChannel channel;
            if (matches[i] is { } id)
            {
                channel = byId[id];
            }
            else
            {
                channel = new TvChannel { M3uSourceId = sourceId, Name = entry.Name, StreamUrl = entry.Url };
                db.TvChannels.Add(channel);
            }
            kept.Add(channel.Id);
            if (channel.StreamUrl != entry.Url)
            {
                // What the old link turned out to be says nothing about the new one.
                channel.SniffedKind = null;
                channel.Convert = false;
            }
            channel.StreamUrl = entry.Url;
            channel.Position = i;
            channel.TvgId = Limit(entry.TvgId, 256);
            channel.TvgName = Limit(entry.TvgName, 256);
            channel.SourceName = Limit(entry.Name, 256)!;
            if (!channel.NameLocked) channel.Name = channel.SourceName;
            channel.SourceNumber = ChannelNumbering.Given(entry.Number); // the number shown is set by RemapAsync
            channel.SourceGroup = Limit(entry.Group, 256);
            if (!channel.GroupLocked) channel.Group = channel.SourceGroup;
            channel.Kind = entry.Kind;
            channel.LogoUrl = entry.Logo is { Length: <= 2048 } logo && LiveTvHttp.AsUrl(logo) is not null ? logo : null;
            channel.UserAgent = Limit(entry.UserAgent, 512);
            channel.Referrer = Limit(entry.Referrer, 2048);
        }
        db.TvChannels.RemoveRange(existing.Where(c => !kept.Contains(c.Id)));

        source.ChannelCount = playlist.Entries.Count;
        source.GuideUrlsJson = Guides(playlist, source.AtHome == true) is { Count: > 0 } guides ? JsonSerializer.Serialize(guides.Take(20)) : null;
        source.LastRefreshAt = Now;
        source.LastError = null;
        // An Xtream account comes with its guide (xmltv.php), a tvheadend server with its own (/xmltv/channels): a guide
        // of its own that goes with it.
        EpgSource? newGuide = null;
        if (source.Kind is PlaylistKind.Xtream or PlaylistKind.Tvheadend && !await db.EpgSources.AnyAsync(g => g.M3uSourceId == sourceId, ct))
        {
            var next = await db.EpgSources.Select(g => (int?)g.SortOrder).MaxAsync(ct) is { } max ? max + 1 : 0;
            newGuide = new EpgSource
            {
                Name = Limit(OwnedGuideName(source), 128)!, M3uSourceId = sourceId, SortOrder = next,
                Location = source.Kind == PlaylistKind.Tvheadend ? TvheadendSources.GuideLocation(sourceId) : XtreamSources.GuideLocation(sourceId),
            };
            db.EpgSources.Add(newGuide);
        }
        await db.SaveChangesAsync(ct);
        logger.LogInformation("Playlist {Name}: {Count} channels", source.Name, playlist.Entries.Count);

        await RemapAsync([], ct); // numbers, guides and logos (also when the account's new guide can't be fetched)
        if (newGuide is not null) await RefreshGuideAsync(newGuide.Id, ct);
        await images.SweepAsync(ct);
    }

    /// <summary>The guides a playlist names, to suggest: one on the internet doesn't get to suggest an address at home.</summary>
    private static IReadOnlyList<string> Guides(M3uPlaylist playlist, bool atHome) =>
        atHome ? playlist.GuideUrls
            : playlist.GuideUrls.Where(u => LiveTvHttp.AsUrl(u) is { } url && !(IPAddress.TryParse(url.IdnHost, out var ip) && HomeAddresses.Contains(ip))).ToList();

    /// <summary>The name of the guide an Xtream account or tvheadend server comes with.</summary>
    public static string OwnedGuideName(M3uSource source) =>
        source.Kind == PlaylistKind.Tvheadend ? $"tvheadend · {source.Name}" : $"Provider · {source.Name}";

    private async Task<M3uPlaylist> LoadPlaylistAsync(string location, string? userAgent, string? referrer, bool atHome, CancellationToken ct)
    {
        string text;
        if (LiveTvHttp.AsUrl(location) is { } url)
        {
            using var timeout = Timeout(ct);
            var (response, _) = await LiveTvHttp.GetAsync(http.CreateClient(LiveTvHttp.ClientName), url, userAgent, referrer, timeout.Token, atHome: atHome);
            using (response)
            {
                response.EnsureSuccessStatusCode();
                await using var body = await response.Content.ReadAsStreamAsync(timeout.Token);
                text = await LiveTvHttp.ReadTextAsync(body, MaxPlaylistBytes, timeout.Token);
            }
        }
        else
        {
            await using var file = new FileStream(location.Trim(), FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 81920, FileOptions.Asynchronous);
            text = await LiveTvHttp.ReadTextAsync(file, MaxPlaylistBytes, ct);
        }
        if (text.TrimStart('﻿', ' ', '\r', '\n', '\t').StartsWith('<'))
            throw new LiveTvException("That's not a playlist (it looks like a web page or XML).");
        return M3uParser.IsPls(text) ? M3uParser.ParsePls(new StringReader(text)) : M3uParser.Parse(new StringReader(text));
    }

    // ---- Guides ----------------------------------------------------------------------------------------------------

    public async Task RefreshGuideAsync(Guid sourceId, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var source = await db.EpgSources.FirstOrDefaultAsync(s => s.Id == sourceId, ct);
        if (source is null || source.Kind == EpgSourceKind.OverTheAir) return; // written from the tuner, never refreshed here
        source.LastAttemptAt = Now;
        try
        {
            if (source.M3uSourceId is { } accountId
                && await db.M3uSources.AsNoTracking().FirstOrDefaultAsync(s => s.Id == accountId, ct) is { Kind: PlaylistKind.Tvheadend } server)
            {
                // A tvheadend server's guide: on its current address, with its login.
                var credentials = TvheadendSources.Credentials(server, secrets)
                                  ?? throw new LiveTvException("The tvheadend password can't be read any more: enter it again.");
                await DownloadGuideAsync(source, TvheadendClient.GuideUrl(credentials), server.UserAgent, credentials.AtHome, ct, credentials.Login);
            }
            else if (source.M3uSourceId is { } xtreamId)
            {
                // An Xtream account's guide: its URL holds the password, so it's made here and never stored.
                var account = await db.M3uSources.AsNoTracking().FirstOrDefaultAsync(s => s.Id == xtreamId, ct);
                var credentials = account is null ? null : XtreamSources.Credentials(account, secrets);
                if (credentials is null) throw new LiveTvException("The account's password can't be read any more: enter it again.");
                await DownloadGuideAsync(source, XtreamClient.GuideUrl(credentials), account!.UserAgent, credentials.AtHome, ct);
            }
            else if (LiveTvHttp.AsUrl(source.Location) is { } url)
            {
                source.AtHome ??= await SourceHome.LookAsync(source.Location, ct);
                await DownloadGuideAsync(source, url, null, source.AtHome == true, ct);
            }
            var path = GuidePath(source);
            var channels = await Task.Run(() =>
            {
                using var stream = XmltvReader.Open(path);
                return XmltvReader.ReadChannels(stream, ct: ct);
            }, ct);
            if (channels.Count == 0) throw new LiveTvException("The guide lists no channels.");

            await db.EpgChannels.Where(c => c.EpgSourceId == sourceId).ExecuteDeleteAsync(ct);
            db.EpgChannels.AddRange(channels.Select(c => new EpgChannel
            {
                EpgSourceId = sourceId,
                XmltvId = Limit(c.Id, 256)!,
                DisplayName = Limit(c.DisplayNames.FirstOrDefault(), 256),
                IconUrl = c.IconUrl is { Length: <= 2048 } icon && LiveTvHttp.AsUrl(icon) is not null ? icon : null,
            }).DistinctBy(c => c.XmltvId));
            source.ChannelCount = channels.Count;
            source.LastError = null;
            source.LastRefreshAt = Now;
            await db.SaveChangesAsync(ct);
            logger.LogInformation("Guide {Name}: {Count} channels", source.Name, channels.Count);
        }
        catch (Exception ex) when (IsSourceError(ex, ct))
        {
            source.LastError = Limit(LiveTvHttp.Describe(ex), 1024);
            await db.SaveChangesAsync(ct);
            logger.LogWarning("Guide {Name} could not be refreshed: {Error}", source.Name, source.LastError);
            return;
        }
        await RemapAsync([sourceId], ct);
    }

    /// <summary>Streams the guide into a temp file next to its cached copy, then swaps it in; the old copy stays on failure.</summary>
    private async Task DownloadGuideAsync(EpgSource source, Uri url, string? userAgent, bool atHome, CancellationToken ct, HttpLogin? login = null)
    {
        Directory.CreateDirectory(_epgDir);
        var destination = Path.Combine(_epgDir, source.Id.ToString("N"));
        var temp = destination + $".{Guid.NewGuid():N}.tmp";
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(10));
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeout.Token);
            var (response, _) = await LiveTvHttp.GetAsync(http.CreateClient(LiveTvHttp.ClientName), url, userAgent, null, linked.Token, login: login,
                atHome: atHome);
            using (response)
            {
                response.EnsureSuccessStatusCode();
                if (response.Content.Headers.ContentLength > MaxGuideBytes) throw new LiveTvException("The guide is larger than 512 MB.");
                await using var body = await response.Content.ReadAsStreamAsync(linked.Token);
                await using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, FileOptions.Asynchronous))
                {
                    var buffer = new byte[81920];
                    long total = 0;
                    int n;
                    while ((n = await body.ReadAsync(buffer, linked.Token)) > 0)
                    {
                        total += n;
                        if (total > MaxGuideBytes) throw new LiveTvException("The guide is larger than 512 MB.");
                        await file.WriteAsync(buffer.AsMemory(0, n), linked.Token);
                    }
                }
            }
            SharedFile.Replace(temp, destination);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }

    // ---- Mapping, logos and programmes ------------------------------------------------------------------------------

    /// <summary>
    /// Maps every channel to its guide channel and syncs logos. Guides whose mapped channels changed (or that were just
    /// refreshed, <paramref name="reimport"/>) get their programmes imported again from their file.
    /// </summary>
    public async Task RemapAsync(IReadOnlyCollection<Guid> reimport, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        await RemoveDeletedAsync(db, ct);
        var channels = await db.TvChannels.ToListAsync(ct);
        var guides = await db.EpgSources.AsNoTracking().OrderBy(g => g.SortOrder).ThenBy(g => g.CreatedAt).ToListAsync(ct);
        var guideChannels = await db.EpgChannels.AsNoTracking().ToListAsync(ct);
        var idsBySource = guideChannels.GroupBy(c => c.EpgSourceId).ToDictionary(g => g.Key, g => g.Select(c => c.XmltvId).ToList());
        var icons = guideChannels.Where(c => c.IconUrl is not null).ToDictionary(c => (c.EpgSourceId, c.XmltvId), c => c.IconUrl!);

        var resolved = GuideMapper.Resolve(
            channels.Select(c => new MappableChannel(c.Id, c.TvgId, c.GuideOverride, c.OverrideEpgSourceId, c.OverrideXmltvId)),
            guides.Select(g => new GuideChannels(g.Id, idsBySource.GetValueOrDefault(g.Id) ?? [])).ToList());
        foreach (var channel in channels)
        {
            var match = resolved[channel.Id];
            channel.EpgSourceId = match?.SourceId;
            channel.XmltvId = match?.XmltvId;
            channel.GuideMatch = match?.Match ?? GuideMatch.None;
        }
        await SyncLogosAsync(db, channels, icons, ct);
        await NumberAsync(db, channels, ct);
        await db.SaveChangesAsync(ct);

        var imported = await db.Programmes.AsNoTracking().GroupBy(p => new { p.EpgSourceId, p.XmltvId }).Select(g => g.Key).ToListAsync(ct);
        foreach (var guide in guides.Where(g => g.Kind == EpgSourceKind.Xmltv)) // guides from the air keep every service's programmes
        {
            var wanted = channels.Where(c => c.EpgSourceId == guide.Id && c.XmltvId is not null).Select(c => c.XmltvId!).ToHashSet(StringComparer.Ordinal);
            var have = imported.Where(k => k.EpgSourceId == guide.Id).Select(k => k.XmltvId).ToHashSet(StringComparer.Ordinal);
            if (reimport.Contains(guide.Id) || !have.IsSubsetOf(wanted) || wanted.Except(have).Any())
                await ImportProgrammesAsync(guide.Id, wanted, ct);
        }
        await images.SweepAsync(ct); // programme images of programmes that are gone
    }

    /// <summary>
    /// A tuner's deleted channels go for good, because a scan lists them again. What was planned on them goes too: it could
    /// never be recorded. (A playlist's stay as they are, so a refresh recognises them.)
    /// </summary>
    private static async Task RemoveDeletedAsync(StroopwafelCastDbContext db, CancellationToken ct)
    {
        var deleted = db.TvChannels.Where(c => c.Hidden && c.TunerSourceId != null);
        if (!await deleted.AnyAsync(ct)) return;
        var sources = await deleted.Select(c => c.TunerSourceId!.Value).Distinct().ToListAsync(ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.Recordings.Where(r => r.Status == RecordingStatus.Scheduled && deleted.Any(c => c.Id == r.ChannelId)).ExecuteDeleteAsync(ct);
        await db.RecordingRules.Where(r => !r.AnyChannel && deleted.Any(c => c.Id == r.ChannelId)).ExecuteDeleteAsync(ct);
        await deleted.ExecuteDeleteAsync(ct); // with their hearts and logos (database cascades)
        await db.TunerSources.Where(s => sources.Contains(s.Id)).ExecuteUpdateAsync(u => u.SetProperty(s => s.ChannelCount,
            s => db.TvChannels.Count(c => c.TunerSourceId == s.Id)), ct);
        await transaction.CommitAsync(ct);
    }

    private async Task ImportProgrammesAsync(Guid sourceId, HashSet<string> wanted, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var source = await db.EpgSources.FirstOrDefaultAsync(s => s.Id == sourceId, ct);
        if (source is null || source.Kind == EpgSourceKind.OverTheAir) return;
        var path = GuidePath(source);

        List<XmltvProgramme> programmes = [];
        if (wanted.Count > 0)
        {
            if (!File.Exists(path)) return; // never downloaded yet: the refresh imports
            var now = Now;
            try
            {
                programmes = await Task.Run(() =>
                {
                    using var stream = XmltvReader.Open(path);
                    return XmltvReader.ReadProgrammes(stream, wanted, now - PastWindow, now + FutureWindow, ct);
                }, ct);
            }
            catch (Exception ex) when (IsSourceError(ex, ct))
            {
                source.LastError = Limit(LiveTvHttp.Describe(ex), 1024);
                await db.SaveChangesAsync(ct);
                return;
            }
        }

        // Parsed first, then one short write: delete this guide's programmes and insert the new ones.
        db.ChangeTracker.AutoDetectChangesEnabled = false;
        await using (var transaction = await db.Database.BeginTransactionAsync(ct))
        {
            await db.Programmes.Where(p => p.EpgSourceId == sourceId).ExecuteDeleteAsync(ct);
            foreach (var batch in programmes.Chunk(2000))
            {
                db.Programmes.AddRange(batch.Select(p => new Programme
                {
                    EpgSourceId = sourceId,
                    XmltvId = p.ChannelId,
                    StartUtc = p.Start,
                    EndUtc = p.End,
                    Title = p.Title,
                    SubTitle = p.SubTitle,
                    Description = p.Description,
                    CategoriesJson = p.Categories.Count == 0 ? null : Limit(JsonSerializer.Serialize(p.Categories), 1024),
                    IconUrl = p.IconUrl is { Length: <= 2048 } icon ? icon : null,
                    Season = p.Season,
                    Episode = p.Episode,
                    Year = p.Year,
                    IsLive = p.IsLive,
                    IsNew = p.IsNew,
                    IsRepeat = p.IsRepeat,
                }));
                await db.SaveChangesAsync(ct);
                db.ChangeTracker.Clear();
            }
            await db.EpgSources.Where(s => s.Id == sourceId).ExecuteUpdateAsync(u => u
                .SetProperty(s => s.ProgrammeCount, programmes.Count)
                .SetProperty(s => s.CoverageStartUtc, programmes.Count == 0 ? null : programmes.Min(p => p.Start))
                .SetProperty(s => s.CoverageEndUtc, programmes.Count == 0 ? null : programmes.Max(p => p.End)), ct);
            await transaction.CommitAsync(ct);
        }
        logger.LogInformation("Guide {Name}: {Count} programmes for {Channels} channels", source.Name, programmes.Count, wanted.Count);
    }

    /// <summary>A channel's logo is the playlist's, else its guide channel's icon; an admin's choice shows instead (<see cref="ChannelLogos"/>).</summary>
    private static async Task SyncLogosAsync(StroopwafelCastDbContext db, List<TvChannel> channels, Dictionary<(Guid, string), string> icons, CancellationToken ct)
    {
        var artwork = await db.Artwork.Where(a => a.ChannelId != null).ToListAsync(ct);
        var byChannel = artwork.GroupBy(a => a.ChannelId!.Value).ToDictionary(g => g.Key, g => g.ToList());
        foreach (var channel in channels)
        {
            var url = channel.LogoUrl
                      ?? (channel.EpgSourceId is { } source && channel.XmltvId is { } xmltv ? icons.GetValueOrDefault((source, xmltv)) : null);
            var rows = byChannel.GetValueOrDefault(channel.Id) ?? [];
            var shown = ChannelLogos.Sync(db, rows, url,
                hash => new Artwork { ChannelId = channel.Id, Kind = ArtKind.Logo, Source = ArtworkSource.Remote, Hash = hash, RemoteUrl = url });
            channel.LogoImageId = shown?.Id;
            channel.LogoImageHash = shown?.Hash;
        }
        // Rows of channels that no longer exist cascade away with them.
    }

    /// <summary>Numbers every channel of every source at once, so no two share one (<see cref="ChannelNumbering"/>).</summary>
    private static async Task NumberAsync(StroopwafelCastDbContext db, List<TvChannel> channels, CancellationToken ct)
    {
        var created = (await db.M3uSources.AsNoTracking().Select(s => new { s.Id, s.CreatedAt }).ToListAsync(ct))
            .Concat(await db.TunerSources.AsNoTracking().Select(s => new { s.Id, s.CreatedAt }).ToListAsync(ct))
            .ToDictionary(s => s.Id, s => s.CreatedAt);
        var quality = await db.TunerMuxes.AsNoTracking().ToDictionaryAsync(m => m.Id, m => m.CnrDb, ct);
        ChannelNumbering.Apply(channels, created, quality);
    }

    /// <summary>8 hex characters of the URL: part of the image URL, so a new logo busts caches.</summary>
    public static string UrlHash(string url) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes("url|" + url)).AsSpan(0, 4));

    private DateTime Now => time.GetUtcNow().UtcDateTime;

    private static CancellationTokenSource Timeout(CancellationToken ct)
    {
        var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(RequestTimeout);
        return cts;
    }

    /// <summary>Errors that belong to the source (shown to the admin), not cancellation of the job itself.</summary>
    private static bool IsSourceError(Exception ex, CancellationToken ct) =>
        ex is LiveTvException or XmltvException or HttpRequestException or IOException or UnauthorizedAccessException or InvalidDataException
        || (ex is OperationCanceledException && !ct.IsCancellationRequested);

    private static string? Limit(string? value, int max) => value is null || value.Length <= max ? value : value[..max];
}
