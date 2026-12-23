using StroopwafelCast.Core.Entities;
using StroopwafelCast.Core.Libraries;
using StroopwafelCast.Core.Naming;
using Microsoft.EntityFrameworkCore;

namespace StroopwafelCast.Core.Data;

public sealed class StroopwafelCastDbContext(DbContextOptions<StroopwafelCastDbContext> options) : DbContext(options)
{
    /// <summary>
    /// Whose eyes this context looks through: the query filters below leave out what they don't have. A request's context
    /// gets the signed-in person's; one from the factory (the server's own work) sees everything.
    /// </summary>
    public LibraryAccess Access { get; set; } = LibraryAccess.Everything;

    // What the filters read: EF takes members of the context as parameters, looked up at each query.
    private bool Unfiltered => Access.IsEverything;
    private bool EveryLibrary => Access.Libraries is null;
    private IReadOnlyList<Guid> OwnLibraries => Access.Libraries ?? [];
    private bool HasLiveTv => Access.LiveTv;
    private bool HasRadio => Access.Radio;
    private bool AnyAge => Access.MaxAge is null;
    private int MaxAge => Access.MaxAge ?? 0;
    private bool HasUnrated => Access.Unrated;

    public DbSet<User> Users => Set<User>();
    public DbSet<UserLibrary> UserLibraries => Set<UserLibrary>();
    public DbSet<AppSession> AppSessions => Set<AppSession>();
    public DbSet<Device> Devices => Set<Device>();
    public DbSet<SeenSignIn> SeenSignIns => Set<SeenSignIn>();
    public DbSet<TwoFactorRecoveryCode> TwoFactorRecoveryCodes => Set<TwoFactorRecoveryCode>();
    public DbSet<ServerSetting> ServerSettings => Set<ServerSetting>();
    public DbSet<Library> Libraries => Set<Library>();
    public DbSet<LibraryFolder> LibraryFolders => Set<LibraryFolder>();
    public DbSet<MediaItem> Items => Set<MediaItem>();
    public DbSet<MediaFile> MediaFiles => Set<MediaFile>();
    public DbSet<MediaSegment> MediaSegments => Set<MediaSegment>();
    public DbSet<Artwork> Artwork => Set<Artwork>();
    public DbSet<ScanIssue> ScanIssues => Set<ScanIssue>();
    public DbSet<Person> People => Set<Person>();
    public DbSet<Collection> Collections => Set<Collection>();
    public DbSet<CollectionItem> CollectionItems => Set<CollectionItem>();
    public DbSet<Credit> Credits => Set<Credit>();
    public DbSet<UserItemData> UserItemData => Set<UserItemData>();
    public DbSet<M3uSource> M3uSources => Set<M3uSource>();
    public DbSet<EpgSource> EpgSources => Set<EpgSource>();
    public DbSet<EpgChannel> EpgChannels => Set<EpgChannel>();
    public DbSet<TvChannel> TvChannels => Set<TvChannel>();
    public DbSet<Programme> Programmes => Set<Programme>();
    public DbSet<TunerSource> TunerSources => Set<TunerSource>();
    public DbSet<TunerMux> TunerMuxes => Set<TunerMux>();
    public DbSet<RadioTunerSource> RadioTunerSources => Set<RadioTunerSource>();
    public DbSet<RadioStation> RadioStations => Set<RadioStation>();
    public DbSet<RadioReception> RadioReceptions => Set<RadioReception>();
    public DbSet<UserChannelFavorite> UserChannelFavorites => Set<UserChannelFavorite>();
    public DbSet<UserStationFavorite> UserStationFavorites => Set<UserStationFavorite>();
    public DbSet<Recording> Recordings => Set<Recording>();
    public DbSet<RecordingRule> RecordingRules => Set<RecordingRule>();
    public DbSet<TrackArtist> TrackArtists => Set<TrackArtist>();
    public DbSet<Playlist> Playlists => Set<Playlist>();
    public DbSet<PlaylistEntry> PlaylistEntries => Set<PlaylistEntry>();
    public DbSet<PlayQueue> PlayQueues => Set<PlayQueue>();
    public DbSet<PendingListen> PendingListens => Set<PendingListen>();
    public DbSet<TrackLyrics> Lyrics => Set<TrackLyrics>();

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        UpdateDerivedColumns();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        UpdateDerivedColumns();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    /// <summary>
    /// The one place search text is computed, so every way a title, original title, local title or name changes (scanner,
    /// TMDB, Identify, credits) is covered. Only titles changed through tracked entities count: nothing updates them with
    /// <c>ExecuteUpdate</c>. Also where a user's blank display name becomes their username.
    /// </summary>
    private void UpdateDerivedColumns()
    {
        foreach (var entry in ChangeTracker.Entries()) // detects changes first
        {
            if (entry.State is not (EntityState.Added or EntityState.Modified)) continue;
            switch (entry.Entity)
            {
                case MediaItem item:
                    var title = SearchText.ForItem(item.Kind, item.Title, item.OriginalTitle, item.LocalTitle);
                    if (item.SearchTitle != title) item.SearchTitle = title;
                    break;
                case Person person:
                    var name = SearchText.Normalize(person.Name);
                    if (person.SearchName != name) person.SearchName = name;
                    break;
                case Collection collection:
                    var collectionName = SearchText.Normalize(collection.Name);
                    if (collection.SearchName != collectionName) collection.SearchName = collectionName;
                    break;
                case User user when string.IsNullOrWhiteSpace(user.DisplayName):
                    user.DisplayName = user.Username;
                    break;
            }
        }
    }

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        configurationBuilder.Properties<DateTime>().HaveConversion<UtcDateTimeConverter>();
        configurationBuilder.Properties<Enum>().HaveConversion<string>().HaveMaxLength(32);
    }

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<User>(e =>
        {
            e.HasIndex(x => x.NormalizedUsername).IsUnique();
            e.HasIndex(x => new { x.OidcIssuer, x.OidcSubject }).IsUnique();
            e.Property(x => x.OidcIssuer).HasMaxLength(500);
            e.Property(x => x.OidcSubject).HasMaxLength(255);
            e.Property(x => x.OidcName).HasMaxLength(80);
            e.Property(x => x.Username).HasMaxLength(64);
            e.Property(x => x.NormalizedUsername).HasMaxLength(64);
            e.Property(x => x.DisplayName).HasMaxLength(64);
            e.Property(x => x.SecurityStamp).HasMaxLength(64);
            e.Property(x => x.ImageHash).HasMaxLength(16);
            e.Property(x => x.ProtectedAppPassword).HasMaxLength(1024);
            e.Property(x => x.MusicApp).HasMaxLength(64);
            e.Property(x => x.ListenBrainzName).HasMaxLength(128);
            e.Property(x => x.ProtectedListenBrainzToken).HasMaxLength(1024);
            // On for everyone there already; the sentinel as for Library's switches.
            e.Property(x => x.AllLibraries).HasDefaultValue(true).HasSentinel(true);
            e.Property(x => x.LiveTv).HasDefaultValue(true).HasSentinel(true);
            e.Property(x => x.Radio).HasDefaultValue(true).HasSentinel(true);
        });

        b.Entity<UserLibrary>(e =>
        {
            e.HasKey(x => new { x.UserId, x.LibraryId });
            e.HasOne<User>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Library>().WithMany().HasForeignKey(x => x.LibraryId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => x.LibraryId);
        });

        b.Entity<Device>(e =>
        {
            e.HasOne<User>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => x.UserId);
            e.HasIndex(x => x.CreatedAt);
            e.Property(x => x.Name).HasMaxLength(64);
            e.Property(x => x.UserAgent).HasMaxLength(512);
            e.Property(x => x.Address).HasMaxLength(64);
        });

        b.Entity<SeenSignIn>(e =>
        {
            e.HasKey(x => new { x.UserId, x.DeviceId });
            e.HasOne<User>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Device>().WithMany().HasForeignKey(x => x.DeviceId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<TwoFactorRecoveryCode>(e =>
        {
            e.HasKey(x => new { x.UserId, x.Hash });
            e.HasOne<User>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.Hash).HasMaxLength(32);
        });

        b.Entity<AppSession>(e =>
        {
            e.HasOne<User>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => x.TokenHash).IsUnique();
            e.HasIndex(x => x.UserId);
            e.Property(x => x.TokenHash).HasMaxLength(32);
            e.Property(x => x.DeviceName).HasMaxLength(64);
            e.Property(x => x.Stamp).HasMaxLength(64);
        });

        b.Entity<ServerSetting>(e => e.HasKey(x => x.Key));

        b.Entity<Library>(e =>
        {
            e.Property(x => x.Name).HasMaxLength(128);
            e.Property(x => x.MetadataLanguage).HasMaxLength(16);
            e.HasMany(x => x.Folders).WithOne(x => x.Library).HasForeignKey(x => x.LibraryId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.LastScanSummary).HasMaxLength(4000);
            // On unless switched off. The sentinel is the initializer's true, so an explicit false is written, not taken
            // for "unset" (EF's default sentinel for bool is false, which would turn false into the column's default).
            e.Property(x => x.FetchFromInternet).HasDefaultValue(true).HasSentinel(true);
            e.Property(x => x.FetchLyrics).HasDefaultValue(true).HasSentinel(true);
            e.Property(x => x.SeekPreviews).HasDefaultValue(true).HasSentinel(true);
            e.Property(x => x.FindIntros).HasDefaultValue(true).HasSentinel(true);
            e.Property(x => x.MeasureLoudness).HasDefaultValue(true).HasSentinel(true);
        });

        b.Entity<LibraryFolder>(e => e.Property(x => x.Path).HasMaxLength(1024));

        // Library delete uses ExecuteDeleteAsync, so every cascade must exist in the database itself.
        b.Entity<MediaItem>(e =>
        {
            e.ToTable("Items");
            e.HasOne<Library>().WithMany().HasForeignKey(x => x.LibraryId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<MediaItem>().WithMany().HasForeignKey(x => x.ParentId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<MediaItem>().WithMany().HasForeignKey(x => x.SeriesId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<LibraryFolder>().WithMany().HasForeignKey(x => x.LibraryFolderId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => x.TmdbCollectionId);
            e.Property(x => x.Title).HasMaxLength(512);
            e.Property(x => x.OriginalTitle).HasMaxLength(512);
            e.Property(x => x.SortTitle).HasMaxLength(512);
            e.Property(x => x.SearchTitle).HasMaxLength(512);
            e.Property(x => x.RelativePath).HasMaxLength(1024);
            e.Property(x => x.ImdbId).HasMaxLength(16);
            e.Property(x => x.ResolvedBy).HasMaxLength(32);
            e.Property(x => x.PrimaryImageHash).HasMaxLength(16);
            e.Property(x => x.BackdropImageHash).HasMaxLength(16);
            e.Property(x => x.LogoImageHash).HasMaxLength(16);
            e.Property(x => x.LocalTitle).HasMaxLength(512);
            e.Property(x => x.LocalIdsKey).HasMaxLength(64);
            e.Property(x => x.TmdbEpisodeGroupId).HasMaxLength(32);
            e.Property(x => x.MusicBrainzId).HasMaxLength(36);
            e.Property(x => x.Country).HasMaxLength(8);
            e.Property(x => x.AliasesJson).HasMaxLength(8192);
            e.Property(x => x.InfoUrl).HasMaxLength(1024);
            e.HasIndex(x => new { x.LibraryId, x.Kind, x.SortTitle });
            e.HasIndex(x => new { x.SeriesId, x.SeasonNumber, x.EpisodeNumber });
            e.HasIndex(x => new { x.SeriesId, x.SeasonNumber }).IsUnique().HasFilter("\"Kind\" = 'Season'");
            e.HasIndex(x => new { x.LibraryFolderId, x.RelativePath });
            e.HasIndex(x => x.ParentId);
            e.HasIndex(x => x.TmdbId);
            e.HasIndex(x => x.ImdbId);
            e.HasIndex(x => x.DateAdded);
        });

        b.Entity<MediaFile>(e =>
        {
            e.HasOne(x => x.Item).WithMany(x => x.Files).HasForeignKey(x => x.ItemId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<LibraryFolder>().WithMany().HasForeignKey(x => x.LibraryFolderId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.RelativePath).HasMaxLength(1024);
            e.Property(x => x.TagsJson).HasMaxLength(8192);
            e.Property(x => x.SegmentsKey).HasMaxLength(64);
            e.Property(x => x.LoudnessKey).HasMaxLength(64);
            e.HasIndex(x => new { x.LibraryFolderId, x.RelativePath }).IsUnique();
        });

        b.Entity<MediaSegment>(e =>
        {
            e.HasOne<MediaFile>().WithMany().HasForeignKey(x => x.MediaFileId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => new { x.MediaFileId, x.Kind }).IsUnique();
        });

        b.Entity<TrackLyrics>(e =>
        {
            e.ToTable("Lyrics");
            e.HasKey(x => x.ItemId);
            e.HasOne<MediaItem>().WithMany().HasForeignKey(x => x.ItemId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<PendingListen>(e =>
        {
            e.HasOne<User>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => new { x.UserId, x.PlayedAt });
        });

        b.Entity<PlayQueue>(e =>
        {
            e.HasKey(x => x.UserId);
            e.HasOne<User>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.Client).HasMaxLength(128);
        });

        b.Entity<Playlist>(e =>
        {
            e.HasOne<User>().WithMany().HasForeignKey(x => x.OwnerId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<LibraryFolder>().WithMany().HasForeignKey(x => x.LibraryFolderId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.Name).HasMaxLength(256);
            e.Property(x => x.RelativePath).HasMaxLength(1024);
            e.HasIndex(x => x.OwnerId);
            e.HasIndex(x => new { x.LibraryFolderId, x.RelativePath }).IsUnique().HasFilter("\"LibraryFolderId\" IS NOT NULL");
        });

        b.Entity<PlaylistEntry>(e =>
        {
            e.HasOne<Playlist>().WithMany().HasForeignKey(x => x.PlaylistId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<MediaItem>().WithMany().HasForeignKey(x => x.TrackId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => new { x.PlaylistId, x.Position });
            e.HasIndex(x => x.TrackId);
        });

        b.Entity<TrackArtist>(e =>
        {
            e.HasKey(x => new { x.TrackId, x.ArtistId });
            e.HasOne<MediaItem>().WithMany().HasForeignKey(x => x.TrackId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<MediaItem>().WithMany().HasForeignKey(x => x.ArtistId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => x.ArtistId);
        });

        b.Entity<Artwork>(e =>
        {
            e.ToTable(t => t.HasCheckConstraint("CK_Artwork_Owner",
                "(\"ItemId\" IS NOT NULL) + (\"PersonId\" IS NOT NULL) + (\"ChannelId\" IS NOT NULL) + (\"RadioStationId\" IS NOT NULL) + (\"CollectionId\" IS NOT NULL) = 1"));
            e.HasOne<MediaItem>().WithMany().HasForeignKey(x => x.ItemId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Person>().WithMany().HasForeignKey(x => x.PersonId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<TvChannel>().WithMany().HasForeignKey(x => x.ChannelId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<RadioStation>().WithMany().HasForeignKey(x => x.RadioStationId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Collection>().WithMany().HasForeignKey(x => x.CollectionId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => x.CollectionId);
            e.Property(x => x.RemoteUrl).HasMaxLength(2048);
            e.HasIndex(x => x.ChannelId);
            e.HasIndex(x => x.RadioStationId);
            e.HasOne<LibraryFolder>().WithMany().HasForeignKey(x => x.LibraryFolderId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.RelativePath).HasMaxLength(1024);
            e.Property(x => x.RemotePath).HasMaxLength(256);
            e.Property(x => x.Language).HasMaxLength(8);
            e.Property(x => x.Hash).HasMaxLength(16);
            e.HasIndex(x => new { x.ItemId, x.Kind });
            e.HasIndex(x => x.PersonId);
        });

        b.Entity<Person>(e =>
        {
            e.HasIndex(x => x.TmdbId).IsUnique();
            e.Property(x => x.Name).HasMaxLength(256);
            e.Property(x => x.SearchName).HasMaxLength(256);
            e.Property(x => x.ImageHash).HasMaxLength(16);
            e.Property(x => x.Birthplace).HasMaxLength(256);
        });

        b.Entity<Collection>(e =>
        {
            e.HasIndex(x => x.TmdbId).IsUnique();
            e.Property(x => x.Name).HasMaxLength(256);
            e.Property(x => x.SearchName).HasMaxLength(256);
            e.Property(x => x.Overview).HasMaxLength(4096);
            e.Property(x => x.PosterImageHash).HasMaxLength(16);
            e.Property(x => x.BackdropImageHash).HasMaxLength(16);
        });

        b.Entity<CollectionItem>(e =>
        {
            e.HasKey(x => new { x.CollectionId, x.ItemId });
            e.HasOne<Collection>().WithMany().HasForeignKey(x => x.CollectionId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<MediaItem>().WithMany().HasForeignKey(x => x.ItemId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => x.ItemId);
        });

        b.Entity<Credit>(e =>
        {
            e.HasOne<MediaItem>().WithMany().HasForeignKey(x => x.ItemId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Person).WithMany().HasForeignKey(x => x.PersonId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.Role).HasMaxLength(512);
            e.HasIndex(x => new { x.ItemId, x.Kind, x.Order });
            e.HasIndex(x => x.PersonId);
        });

        b.Entity<UserItemData>(e =>
        {
            e.HasKey(x => new { x.UserId, x.ItemId });
            e.HasOne<User>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<MediaItem>().WithMany().HasForeignKey(x => x.ItemId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => x.ItemId);
            e.HasIndex(x => new { x.UserId, x.LastPlayedAt });
        });

        b.Entity<ScanIssue>(e =>
        {
            e.HasOne<Library>().WithMany().HasForeignKey(x => x.LibraryId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<LibraryFolder>().WithMany().HasForeignKey(x => x.LibraryFolderId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<MediaItem>().WithMany().HasForeignKey(x => x.ItemId).OnDelete(DeleteBehavior.SetNull);
            e.Property(x => x.TopLevelPath).HasMaxLength(1024);
            e.Property(x => x.RelativePath).HasMaxLength(1024);
            e.Property(x => x.Message).HasMaxLength(1024);
            e.HasIndex(x => new { x.LibraryId, x.LibraryFolderId, x.TopLevelPath });
        });

        // Live TV. Deletes of sources use ExecuteDeleteAsync too, so the cascades live in the database.
        b.Entity<M3uSource>(e =>
        {
            e.Property(x => x.Name).HasMaxLength(128);
            e.Property(x => x.Location).HasMaxLength(2048);
            e.Property(x => x.UserAgent).HasMaxLength(512);
            e.Property(x => x.Referrer).HasMaxLength(2048);
            e.Property(x => x.LastError).HasMaxLength(1024);
            e.Property(x => x.GuideUrlsJson).HasMaxLength(8192);
            e.Property(x => x.Username).HasMaxLength(256);
            e.Property(x => x.ProtectedPassword).HasMaxLength(2048);
            e.Property(x => x.AccountJson).HasMaxLength(4096);
        });

        b.Entity<EpgSource>(e =>
        {
            e.Property(x => x.Name).HasMaxLength(128);
            e.Property(x => x.Location).HasMaxLength(2048);
            e.Property(x => x.LastError).HasMaxLength(1024);
            e.HasOne<TunerSource>().WithMany().HasForeignKey(x => x.TunerSourceId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => x.TunerSourceId);
            e.HasOne<M3uSource>().WithMany().HasForeignKey(x => x.M3uSourceId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => x.M3uSourceId);
        });

        b.Entity<TunerSource>(e =>
        {
            e.Property(x => x.Name).HasMaxLength(128);
            e.Property(x => x.DeviceKey).HasMaxLength(256);
            e.Property(x => x.DeviceName).HasMaxLength(256);
            e.Property(x => x.LastError).HasMaxLength(1024);
            e.Property(x => x.ScanSummaryJson).HasMaxLength(16384);
            e.HasIndex(x => x.DeviceKey).IsUnique();
        });

        b.Entity<TunerMux>(e =>
        {
            e.HasOne<TunerSource>().WithMany().HasForeignKey(x => x.TunerSourceId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.NetworkName).HasMaxLength(256);
            e.Ignore(x => x.Tuning);
            e.HasIndex(x => x.TunerSourceId);
        });

        b.Entity<EpgChannel>(e =>
        {
            e.HasKey(x => new { x.EpgSourceId, x.XmltvId });
            e.HasOne<EpgSource>().WithMany().HasForeignKey(x => x.EpgSourceId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.XmltvId).HasMaxLength(256);
            e.Property(x => x.DisplayName).HasMaxLength(256);
            e.Property(x => x.IconUrl).HasMaxLength(2048);
        });

        // Favourites per user; they go with the user, the channel or the station (database cascades: sources are
        // deleted with ExecuteDeleteAsync).
        b.Entity<UserChannelFavorite>(e =>
        {
            e.HasKey(x => new { x.UserId, x.ChannelId });
            e.HasOne<User>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<TvChannel>().WithMany().HasForeignKey(x => x.ChannelId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => x.ChannelId);
        });
        b.Entity<UserStationFavorite>(e =>
        {
            e.HasKey(x => new { x.UserId, x.StationId });
            e.HasOne<User>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<RadioStation>().WithMany().HasForeignKey(x => x.StationId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => x.StationId);
        });

        b.Entity<TvChannel>(e =>
        {
            e.ToTable("Channels", t => t.HasCheckConstraint("CK_Channel_Source", "(\"M3uSourceId\" IS NULL) <> (\"TunerSourceId\" IS NULL)"));
            e.HasOne<M3uSource>().WithMany().HasForeignKey(x => x.M3uSourceId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<TunerSource>().WithMany().HasForeignKey(x => x.TunerSourceId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<TunerMux>().WithMany().HasForeignKey(x => x.TunerMuxId).OnDelete(DeleteBehavior.SetNull);
            e.HasOne<EpgSource>().WithMany().HasForeignKey(x => x.EpgSourceId).OnDelete(DeleteBehavior.SetNull);
            e.HasOne<EpgSource>().WithMany().HasForeignKey(x => x.OverrideEpgSourceId).OnDelete(DeleteBehavior.SetNull);
            e.Property(x => x.TvgId).HasMaxLength(256);
            e.Property(x => x.TvgName).HasMaxLength(256);
            e.Property(x => x.Name).HasMaxLength(256);
            e.Property(x => x.SourceName).HasMaxLength(256);
            e.Property(x => x.Number).HasMaxLength(16);
            e.Property(x => x.SourceNumber).HasMaxLength(16);
            e.Property(x => x.ChosenNumber).HasMaxLength(16);
            e.Property(x => x.Group).HasMaxLength(256);
            e.Property(x => x.SourceGroup).HasMaxLength(256);
            e.Property(x => x.LogoUrl).HasMaxLength(2048);
            e.Property(x => x.LogoImageHash).HasMaxLength(16);
            e.Property(x => x.StreamUrl).HasMaxLength(4096);
            e.Property(x => x.UserAgent).HasMaxLength(512);
            e.Property(x => x.Referrer).HasMaxLength(2048);
            e.Property(x => x.OverrideXmltvId).HasMaxLength(256);
            e.Property(x => x.XmltvId).HasMaxLength(256);
            e.HasIndex(x => new { x.M3uSourceId, x.Position });
            e.HasIndex(x => x.TunerSourceId);
            e.HasIndex(x => x.TunerMuxId);
            e.HasIndex(x => x.EpgSourceId);
            e.HasIndex(x => x.OverrideEpgSourceId);
        });

        // Radio. Like Live TV, source deletes cascade in the database.
        b.Entity<RadioTunerSource>(e =>
        {
            e.Property(x => x.Name).HasMaxLength(128);
            e.Property(x => x.DeviceKey).HasMaxLength(256);
            e.Property(x => x.DeviceName).HasMaxLength(256);
            e.Property(x => x.LastError).HasMaxLength(1024);
            e.Property(x => x.ScanSummaryJson).HasMaxLength(65536);
            e.HasIndex(x => x.DeviceKey).IsUnique();
        });

        b.Entity<RadioStation>(e =>
        {
            e.ToTable(t => t.HasCheckConstraint("CK_RadioStation_Source", "(\"M3uSourceId\" IS NULL) <> (\"RadioTunerSourceId\" IS NULL)"));
            e.HasOne<M3uSource>().WithMany().HasForeignKey(x => x.M3uSourceId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<RadioTunerSource>().WithMany().HasForeignKey(x => x.RadioTunerSourceId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.Name).HasMaxLength(256);
            e.Property(x => x.SourceName).HasMaxLength(256);
            e.Property(x => x.Group).HasMaxLength(256);
            e.Property(x => x.SourceGroup).HasMaxLength(256);
            e.Property(x => x.StreamUrl).HasMaxLength(4096);
            e.Property(x => x.TvgId).HasMaxLength(256);
            e.Property(x => x.UserAgent).HasMaxLength(512);
            e.Property(x => x.Referrer).HasMaxLength(2048);
            e.Property(x => x.LogoUrl).HasMaxLength(2048);
            e.Property(x => x.LogoImageHash).HasMaxLength(16);
            e.HasIndex(x => new { x.M3uSourceId, x.Position });
            e.HasIndex(x => x.RadioTunerSourceId);
        });

        b.Entity<RadioReception>(e =>
        {
            e.HasOne<RadioStation>().WithMany().HasForeignKey(x => x.StationId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.Label).HasMaxLength(32);
            e.Property(x => x.EnsembleLabel).HasMaxLength(64);
            e.HasIndex(x => x.StationId);
        });

        b.Entity<Programme>(e =>
        {
            e.HasOne<EpgSource>().WithMany().HasForeignKey(x => x.EpgSourceId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.XmltvId).HasMaxLength(256);
            e.Property(x => x.Title).HasMaxLength(512);
            e.Property(x => x.SubTitle).HasMaxLength(512);
            e.Property(x => x.Description).HasMaxLength(4000);
            e.Property(x => x.CategoriesJson).HasMaxLength(1024);
            e.Property(x => x.IconUrl).HasMaxLength(2048);
            e.HasIndex(x => new { x.EpgSourceId, x.XmltvId, x.StartUtc });
        });

        b.Entity<RecordingRule>(e =>
        {
            e.HasOne<TvChannel>().WithMany().HasForeignKey(x => x.ChannelId).OnDelete(DeleteBehavior.SetNull);
            e.HasOne<User>().WithMany().HasForeignKey(x => x.CreatedByUserId).OnDelete(DeleteBehavior.SetNull);
            e.Property(x => x.Title).HasMaxLength(512);
            e.Property(x => x.TitleKey).HasMaxLength(512);
            e.Property(x => x.ChannelName).HasMaxLength(256);
            e.HasIndex(x => x.TitleKey);
            e.HasIndex(x => x.ChannelId);
        });

        // Rows are history: a deleted recording keeps its row, so nothing it points at is required.
        b.Entity<Recording>(e =>
        {
            e.HasOne<RecordingRule>().WithMany().HasForeignKey(x => x.RuleId).OnDelete(DeleteBehavior.SetNull);
            e.HasOne<TvChannel>().WithMany().HasForeignKey(x => x.ChannelId).OnDelete(DeleteBehavior.SetNull);
            e.HasOne<LibraryFolder>().WithMany().HasForeignKey(x => x.LibraryFolderId).OnDelete(DeleteBehavior.SetNull);
            e.HasOne<MediaItem>().WithMany().HasForeignKey(x => x.ItemId).OnDelete(DeleteBehavior.SetNull);
            e.HasOne<User>().WithMany().HasForeignKey(x => x.CreatedByUserId).OnDelete(DeleteBehavior.SetNull);
            e.Property(x => x.ChannelName).HasMaxLength(256);
            e.Property(x => x.Title).HasMaxLength(512);
            e.Property(x => x.TitleKey).HasMaxLength(512);
            e.Property(x => x.SubTitle).HasMaxLength(512);
            e.Property(x => x.Description).HasMaxLength(4000);
            e.Property(x => x.CategoriesJson).HasMaxLength(1024);
            e.Property(x => x.ImageUrl).HasMaxLength(2048);
            e.Property(x => x.EpisodeKey).HasMaxLength(512);
            e.Property(x => x.Problem).HasMaxLength(1024);
            e.Property(x => x.RelativePath).HasMaxLength(1024);
            e.HasIndex(x => new { x.Status, x.ProgrammeStartUtc });
            e.HasIndex(x => new { x.ChannelId, x.ProgrammeStartUtc });
            e.HasIndex(x => x.TitleKey);
            e.HasIndex(x => x.RuleId);
            e.HasIndex(x => x.ItemId);
            e.HasIndex(x => x.LibraryFolderId);
            e.HasIndex(x => x.CreatedByUserId);
        });

        AddAccessFilters(b);
    }

    /// <summary>
    /// <see cref="Access"/> as query filters, so a query that forgets about it still only finds what the person has.
    /// Recordings go with Live TV, not with a library or an age (they have no rating). What joins to an item (films in collections, credits, songs in
    /// playlists) goes with the item: counts are right, and editing a playlist leaves its hidden songs alone.
    /// Raw SQL and <see cref="MediaFiles"/> aren't filtered: check the item first.
    /// </summary>
    private void AddAccessFilters(ModelBuilder b)
    {
        b.Entity<Library>().HasQueryFilter(l => Unfiltered
            || (l.Type == LibraryType.Recordings ? HasLiveTv : EveryLibrary || OwnLibraries.Contains(l.Id)));
        b.Entity<MediaItem>().HasQueryFilter(i => Unfiltered
            || (i.Kind == ItemKind.Recording ? HasLiveTv
                : (EveryLibrary || OwnLibraries.Contains(i.LibraryId))
                  // Music has no ratings.
                  && (AnyAge || i.Kind == ItemKind.Artist || i.Kind == ItemKind.Album || i.Kind == ItemKind.Track
                      || (i.MinAge == null ? HasUnrated : i.MinAge <= MaxAge))));
        b.Entity<CollectionItem>().HasQueryFilter(m => Unfiltered || Items.Any(i => i.Id == m.ItemId));
        b.Entity<Credit>().HasQueryFilter(c => Unfiltered || Items.Any(i => i.Id == c.ItemId));
        b.Entity<PlaylistEntry>().HasQueryFilter(p => Unfiltered || Items.Any(i => i.Id == p.TrackId));

        b.Entity<TvChannel>().HasQueryFilter(_ => HasLiveTv);
        b.Entity<Programme>().HasQueryFilter(_ => HasLiveTv);
        b.Entity<Recording>().HasQueryFilter(_ => HasLiveTv);
        b.Entity<RecordingRule>().HasQueryFilter(_ => HasLiveTv);
        b.Entity<RadioStation>().HasQueryFilter(_ => HasRadio);
    }
}
