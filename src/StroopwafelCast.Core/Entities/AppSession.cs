namespace StroopwafelCast.Core.Entities;

/// <summary>
/// A phone app signed in as someone (docs/phone-app.md): the app sends its token as <c>Authorization: Bearer</c>.
/// Only the token's SHA-256 is kept, so a copy of the database signs nobody in. It ends when the app signs out, when
/// the user's <see cref="User.SecurityStamp"/> changes (a new password) or the user is removed, and after
/// 30 days unused.
/// </summary>
public sealed class AppSession
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid UserId { get; set; }
    public byte[] TokenHash { get; set; } = [];

    /// <summary>What the app calls the device ("Pixel 8"), for the log and, later, a list of signed-in devices.</summary>
    public string DeviceName { get; set; } = "";

    /// <summary>The user's <see cref="User.SecurityStamp"/> when it was made.</summary>
    public string Stamp { get; set; } = "";
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime LastUsedAt { get; set; } = DateTime.UtcNow;
}
