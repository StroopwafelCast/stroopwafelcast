using StroopwafelCast.Core.Data;
using StroopwafelCast.Core.Entities;
using StroopwafelCast.Core.Metadata;
using StroopwafelCast.Core.Playback;
using Microsoft.EntityFrameworkCore;

namespace StroopwafelCast.Api.Endpoints;

/// <summary>The item list and detail queries every endpoint shares, with one user's played/favourite state.</summary>
internal static class ItemQueries
{
    public static ImageRef? Ref(Guid? id, string? hash) => id is { } i && hash is not null ? new ImageRef(i, hash) : null;

    /// <summary>
    /// Slim list rows for <paramref name="query"/>, in its order, in one SQL query: user data and a series' or season's
    /// episode counts are correlated subqueries (never N+1, never a long id list). Series get the date their newest
    /// episode was added. <paramref name="withSeriesTitle"/> adds each episode's series title (Home, search, people).
    /// </summary>
    public static async Task<List<ItemSummary>> SummariesAsync(
        StroopwafelCastDbContext db, IQueryable<MediaItem> query, Guid userId, CancellationToken ct, bool withSeriesTitle = false)
    {
        var rows = await query.Select(i => new
        {
            i.Id, i.Kind, i.LibraryId, i.Title, i.Year, i.PrimaryImageId, i.PrimaryImageHash, i.RuntimeTicks, i.SeasonNumber,
            i.EpisodeNumber, i.EpisodeNumberEnd, i.ExtraType, i.DateAdded, i.PremiereDate, i.CommunityRating, i.Genres,
            Overview = i.Kind == ItemKind.Episode ? i.Overview : null, // only episode lists show it
            SeriesTitle = withSeriesTitle && i.Kind == ItemKind.Episode
                ? db.Items.Where(s => s.Id == i.SeriesId).Select(s => s.Title).FirstOrDefault()
                : null,
            Children = i.Kind == ItemKind.Series ? db.Items.Count(c => c.SeriesId == i.Id && c.Kind == ItemKind.Episode)
                : i.Kind == ItemKind.Season ? db.Items.Count(c => c.ParentId == i.Id && c.Kind == ItemKind.Episode)
                : 0,
            LatestAdded = i.Kind == ItemKind.Series
                ? db.Items.Where(c => c.SeriesId == i.Id && c.Kind == ItemKind.Episode).Max(c => (DateTime?)c.DateAdded)
                : null,
            // Episodes that count towards played: with a file that's there; a series leaves out its Specials.
            Counted = i.Kind == ItemKind.Series
                ? db.Items.Count(c => c.SeriesId == i.Id && c.Kind == ItemKind.Episode && c.SeasonNumber != 0 && c.Files.Any(f => f.MissingSince == null))
                : i.Kind == ItemKind.Season
                    ? db.Items.Count(c => c.ParentId == i.Id && c.Kind == ItemKind.Episode && c.Files.Any(f => f.MissingSince == null))
                    : 0,
            CountedPlayed = i.Kind == ItemKind.Series
                ? db.Items.Count(c => c.SeriesId == i.Id && c.Kind == ItemKind.Episode && c.SeasonNumber != 0 && c.Files.Any(f => f.MissingSince == null)
                    && db.UserItemData.Any(u => u.UserId == userId && u.ItemId == c.Id && u.Played))
                : i.Kind == ItemKind.Season
                    ? db.Items.Count(c => c.ParentId == i.Id && c.Kind == ItemKind.Episode && c.Files.Any(f => f.MissingSince == null)
                        && db.UserItemData.Any(u => u.UserId == userId && u.ItemId == c.Id && u.Played))
                    : 0,
            User = db.UserItemData.Where(u => u.UserId == userId && u.ItemId == i.Id).Select(u => new { u.Played, u.IsFavorite, u.PositionTicks }).FirstOrDefault(),
            File = i.Files.OrderByDescending(f => f.Size)
                .Select(f => new { f.VideoCodec, f.Height, f.DefaultAudioCodec, f.Playability, f.LastProbedAt, f.MissingSince, f.DurationTicks })
                .FirstOrDefault(),
        }).ToListAsync(ct);

        return rows.Select(r =>
        {
            var container = r.Kind is ItemKind.Series or ItemKind.Season;
            long? position = r.User?.PositionTicks is > 0 ? r.User.PositionTicks : null;
            return new ItemSummary(
                r.Id, r.Kind, r.Title, r.Year, Ref(r.PrimaryImageId, r.PrimaryImageHash), r.Children, r.RuntimeTicks,
                r.SeasonNumber, r.EpisodeNumber, r.EpisodeNumberEnd, r.ExtraType,
                r.File?.VideoCodec, r.File?.Height, r.File?.DefaultAudioCodec,
                r.File?.LastProbedAt is null ? null : r.File.Playability,
                r.File?.MissingSince is not null,
                r.LatestAdded ?? r.DateAdded,
                r.Overview,
                r.PremiereDate,
                r.CommunityRating,
                r.Genres,
                r.SeriesTitle,
                container ? r.Counted > 0 && r.CountedPlayed == r.Counted : r.User?.Played == true,
                r.User?.IsFavorite == true,
                container ? r.Counted - r.CountedPlayed : null,
                container ? r.CountedPlayed : null,
                position,
                position is { } p && (r.File?.DurationTicks ?? r.RuntimeTicks) is { } d && d > 0 ? Math.Round((double)p / d, 4) : null,
                r.LibraryId);
        }).ToList();
    }

    /// <summary>A movie, series, season, episode or extra with everything its page shows.</summary>
    public static async Task<ItemDetail?> DetailAsync(StroopwafelCastDbContext db, Guid id, Guid userId, CancellationToken ct)
    {
        var item = await db.Items.AsNoTracking().FirstOrDefaultAsync(i => i.Id == id, ct);
        if (item is null) return null;

        var folders = await db.LibraryFolders.AsNoTracking().Where(f => f.LibraryId == item.LibraryId).ToDictionaryAsync(f => f.Id, f => f.Path, ct);
        var files = await db.MediaFiles.AsNoTracking().Where(f => f.ItemId == id).OrderByDescending(f => f.Size).ToListAsync(ct);
        var seriesTitle = item.SeriesId is { } sid ? await db.Items.Where(i => i.Id == sid).Select(i => i.Title).FirstOrDefaultAsync(ct) : null;
        var self = (await SummariesAsync(db, db.Items.AsNoTracking().Where(i => i.Id == id), userId, ct)).Single();
        var recording = item.Kind == ItemKind.Recording
            ? await db.Recordings.AsNoTracking().Where(r => r.ItemId == id)
                .Select(r => new RecordingInfo(r.Id, r.SubTitle, r.ChannelId, r.ChannelName, r.ProgrammeStartUtc, r.ProgrammeEndUtc, r.Complete, r.Problem,
                    r.CreatedByUserId == userId))
                .FirstOrDefaultAsync(ct)
            : null;

        var seasons = new List<SeasonDetail>();
        var extras = new List<ItemSummary>();
        if (item.Kind == ItemKind.Series)
        {
            var children = await SummariesAsync(db, db.Items.AsNoTracking().Where(i => i.SeriesId == item.Id || i.ParentId == item.Id)
                .OrderBy(i => i.SeasonNumber).ThenBy(i => i.EpisodeNumber == null).ThenBy(i => i.EpisodeNumber).ThenBy(i => i.SortTitle), userId, ct);
            var parents = await db.Items.AsNoTracking().Where(i => i.SeriesId == item.Id || i.ParentId == item.Id)
                .Select(i => new { i.Id, i.ParentId, i.Kind, i.Overview }).ToDictionaryAsync(i => i.Id, ct);
            foreach (var season in children.Where(c => c.Kind == ItemKind.Season).OrderBy(s => s.SeasonNumber == 0).ThenBy(s => s.SeasonNumber))
            {
                var inSeason = children.Where(c => parents.GetValueOrDefault(c.Id)?.ParentId == season.Id).ToList();
                seasons.Add(new SeasonDetail(season.Id, season.SeasonNumber ?? 0, season.Title, parents.GetValueOrDefault(season.Id)?.Overview, season.Primary,
                    inSeason.Where(c => c.Kind == ItemKind.Episode).ToList(), inSeason.Where(c => c.Kind == ItemKind.Extra).ToList(),
                    season.Played, season.UnplayedCount ?? 0, season.PlayedCount ?? 0));
            }
            extras = children.Where(c => c.Kind == ItemKind.Extra && parents.GetValueOrDefault(c.Id)?.ParentId == item.Id).ToList();
        }
        else if (item.Kind is ItemKind.Movie or ItemKind.Season)
        {
            extras = await SummariesAsync(db, db.Items.AsNoTracking().Where(i => i.ParentId == item.Id && i.Kind == ItemKind.Extra).OrderBy(i => i.SortTitle), userId, ct);
        }

        // What a show's Play button plays: Next Up, else the first unplayed episode, else the first.
        ItemSummary? playNext = null;
        if (item.Kind == ItemKind.Series && EpisodeSequence.PlayNext(EpisodeSequence.Sort(await EpisodeRefsAsync(db, item.Id, userId, ct))) is { } next)
            playNext = (await SummariesAsync(db, db.Items.AsNoTracking().Where(i => i.Id == next.Id), userId, ct, withSeriesTitle: true)).SingleOrDefault();

        var collections = item.Kind != ItemKind.Movie ? []
            : await CollectionRules.Shown(db)
                .Where(c => db.CollectionItems.Any(m => m.CollectionId == c.Id && m.ItemId == id && !m.Removed))
                .OrderBy(c => c.Name).Select(c => new CollectionRef(c.Id, c.Name)).ToListAsync(ct);

        var credits = await db.Credits.AsNoTracking().Where(c => c.ItemId == id).OrderBy(c => c.Order)
            .Select(c => new CreditResponse(c.PersonId, c.Person.Name, c.Role, c.Kind,
                c.Person.ImageId != null && c.Person.ImageHash != null ? new ImageRef(c.Person.ImageId.Value, c.Person.ImageHash) : null))
            .ToListAsync(ct);

        return new ItemDetail(
            item.Id, item.Kind, item.LibraryId, item.Title, item.OriginalTitle, item.Year, item.Overview, item.Tagline,
            item.PremiereDate, item.EndDate, item.Status, item.RuntimeTicks, item.CommunityRating, AgeRatings.Display(item.OfficialRating),
            item.Genres, item.Studios, item.ImdbId, item.TmdbId, item.TvdbId, item.MetadataSource, item.MatchState, item.ResolvedBy,
            Ref(item.PrimaryImageId, item.PrimaryImageHash), Ref(item.BackdropImageId, item.BackdropImageHash), Ref(item.LogoImageId, item.LogoImageHash),
            item.SeasonNumber, item.EpisodeNumber, item.EpisodeNumberEnd, item.ExtraType, item.ParentId, item.SeriesId, seriesTitle,
            item.DateAdded, item.MetadataRefreshedAt, item.TmdbEpisodeGroupId,
            files.Select(f => new FileDetail(f.Id, f.RelativePath, folders.GetValueOrDefault(f.LibraryFolderId) ?? "", f.Size, f.Container,
                f.DurationTicks, f.Bitrate, f.VideoCodec, f.VideoProfile, f.Width, f.Height, f.BitDepth, f.Hdr, f.AudioCodecs,
                f.DefaultAudioCodec, f.AudioChannels, f.Playability, f.ProbeError, f.MissingSince != null,
                StroopwafelCast.Core.Discs.DvdProbe.IsDisc(f.RelativePath) && f.Container != "bluray")).ToList(),
            seasons, extras,
            credits.Where(c => c.Kind == CreditKind.Actor).ToList(),
            credits.Where(c => c.Kind != CreditKind.Actor).ToList(),
            self.Played, self.IsFavorite, self.UnplayedCount, self.PlayedCount, self.PositionTicks, self.Progress, playNext, collections, recording,
            item.MinAge, item.ChosenAge);
    }

    /// <summary>A series' episodes as <see cref="EpisodeRef"/>s for "what's next", with one user's played state.</summary>
    public static async Task<List<EpisodeRef>> EpisodeRefsAsync(StroopwafelCastDbContext db, Guid seriesId, Guid userId, CancellationToken ct) =>
        (await db.Items.AsNoTracking().Where(e => e.SeriesId == seriesId && e.Kind == ItemKind.Episode)
            .Select(e => new
            {
                e.Id, e.SeasonNumber, e.EpisodeNumber, e.EpisodeNumberEnd, e.SortTitle,
                User = db.UserItemData.Where(u => u.UserId == userId && u.ItemId == e.Id).Select(u => new { u.Played, u.LastPlayedAt }).FirstOrDefault(),
                HasFile = e.Files.Any(f => f.MissingSince == null),
            })
            .ToListAsync(ct))
        .Select(e => new EpisodeRef(e.Id, e.SeasonNumber, e.EpisodeNumber, e.EpisodeNumberEnd, e.SortTitle, e.User?.Played == true, e.User?.LastPlayedAt, e.HasFile))
        .ToList();

    /// <summary>"Newest first" for a library list: a series counts from its newest episode.</summary>
    public static IOrderedQueryable<MediaItem> OrderByDateAdded(this IQueryable<MediaItem> query, StroopwafelCastDbContext db, bool desc)
    {
        System.Linq.Expressions.Expression<Func<MediaItem, DateTime>> added = i => i.Kind == ItemKind.Series
            ? db.Items.Where(c => c.SeriesId == i.Id && c.Kind == ItemKind.Episode).Max(c => (DateTime?)c.DateAdded) ?? i.DateAdded
            : i.DateAdded;
        return desc ? query.OrderByDescending(added) : query.OrderBy(added);
    }
}
