namespace StroopwafelCast.Core.Entities;

public sealed class User
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public required string Username { get; set; }

    /// <summary>Upper-invariant copy of <see cref="Username"/>, unique, used for lookups.</summary>
    public required string NormalizedUsername { get; set; }

    /// <summary>
    /// The name people see (the top bar, the Users table, who recorded or made what); <see cref="Username"/> is only for
    /// signing in. Starts as the username; a blank one becomes the username when saved (<c>StroopwafelCastDbContext</c>).
    /// </summary>
    public string DisplayName { get; set; } = "";

    /// <summary>Empty: they sign in through the sign-in provider only (docs/sign-in-provider.md).</summary>
    public string PasswordHash { get; set; } = "";

    public bool HasPassword => PasswordHash.Length > 0;

    /// <summary>
    /// Who they are at the sign-in provider: its issuer and their id there, which never changes. Null: not linked.
    /// </summary>
    public string? OidcIssuer { get; set; }
    public string? OidcSubject { get; set; }

    /// <summary>Their name there at the last sign-in, to show.</summary>
    public string? OidcName { get; set; }

    /// <summary>
    /// Changes with the password, so signing in elsewhere stops working once it's reset (the cookie carries the stamp
    /// it was made with). Role and name changes don't need it: the cookie check takes those from the database.
    /// </summary>
    public string SecurityStamp { get; set; } = NewStamp();

    public bool IsAdmin { get; set; }

    /// <summary>
    /// Has every library, also ones added later. Off: only their <see cref="UserLibrary"/> rows. Administrators always
    /// have everything, whatever this and the two below say.
    /// </summary>
    public bool AllLibraries { get; set; } = true;

    /// <summary>Has Live TV: channels, guide and recordings.</summary>
    public bool LiveTv { get; set; } = true;

    public bool Radio { get; set; } = true;

    /// <summary>Films and shows for older people than this are hidden (<see cref="MediaItem.MinAge"/>). Null: no limit.</summary>
    public int? MaxAge { get; set; }

    /// <summary>With a <see cref="MaxAge"/>: films and shows without a rating are shown.</summary>
    public bool ShowUnrated { get; set; }

    /// <summary>
    /// The password music apps sign in with (the Subsonic API), encrypted (<c>ISecretProtector</c>): apps send
    /// md5(password + salt), which needs it readable, so it's a password of its own, never the account's. Null: none.
    /// </summary>
    public string? ProtectedAppPassword { get; set; }

    /// <summary>The music app last used with that password, as it calls itself. Null: not used yet.</summary>
    public string? MusicApp { get; set; }
    public DateTime? MusicAppUsedAt { get; set; }

    /// <summary>Their ListenBrainz account (docs/listenbrainz.md). Null: their plays are not sent.</summary>
    public string? ListenBrainzName { get; set; }

    /// <summary>Its token, encrypted (<c>ISecretProtector</c>). Null with a name: ListenBrainz no longer accepts it.</summary>
    public string? ProtectedListenBrainzToken { get; set; }

    /// <summary>
    /// The secret of their authenticator app, encrypted (<c>ISecretProtector</c>): checking a code needs it readable.
    /// Null: no two-factor authentication (docs/two-factor.md).
    /// </summary>
    public string? ProtectedTwoFactorSecret { get; set; }

    /// <summary>The time step of the last code used, so a code works only once.</summary>
    public long TwoFactorStep { get; set; }

    public bool HasTwoFactor => ProtectedTwoFactorSecret is not null;

    /// <summary>Their picture (<c>data/images/users/{hash}.jpg</c>, see <c>UserImages</c>), or null.</summary>
    public string? ImageHash { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? LastLoginAt { get; set; }

    public static string Normalize(string username) => username.Trim().ToUpperInvariant();

    public static string NewStamp() => Guid.NewGuid().ToString("N");
}
