namespace StroopwafelCast.Core.Entities;

/// <summary>How a device signed in.</summary>
public enum SignInMethod
{
    /// <summary>It was signed in before devices were kept.</summary>
    Unknown,
    Password,
    Code,
    Setup,
}

/// <summary>
/// A browser or phone app someone signed in on (docs/devices.md). The cookie names its row, and a phone app's row has
/// the id of its <see cref="AppSession"/>. The row stays after signing out, with <see cref="EndedAt"/>.
/// </summary>
public sealed class Device
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid UserId { get; set; }

    /// <summary>What a phone app calls it ("Pixel 8"); empty for a browser, which is named from <see cref="UserAgent"/>.</summary>
    public string Name { get; set; } = "";
    public string UserAgent { get; set; } = "";

    /// <summary>The address it was last used from.</summary>
    public string Address { get; set; } = "";
    public SignInMethod Method { get; set; }

    /// <summary>The device whose user approved the code this one signed in with.</summary>
    public Guid? ApprovedBy { get; set; }

    /// <summary>This person had not signed in on it before: administrators get a notice.</summary>
    public bool IsNew { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime LastUsedAt { get; set; } = DateTime.UtcNow;
    public DateTime? EndedAt { get; set; }
}

/// <summary>An administrator closed the notice of this device's sign-in.</summary>
public sealed class SeenSignIn
{
    public Guid UserId { get; set; }
    public Guid DeviceId { get; set; }
}
