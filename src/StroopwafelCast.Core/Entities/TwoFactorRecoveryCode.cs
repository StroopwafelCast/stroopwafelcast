namespace StroopwafelCast.Core.Entities;

/// <summary>
/// A recovery code that signs someone in once, without their authenticator app (docs/two-factor.md). Only its SHA-256 is
/// kept, and the row goes when the code is used.
/// </summary>
public sealed class TwoFactorRecoveryCode
{
    public Guid UserId { get; set; }
    public byte[] Hash { get; set; } = [];
}
