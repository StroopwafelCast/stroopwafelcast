using StroopwafelCast.Core.LiveTv;

namespace StroopwafelCast.Core.Images;

/// <summary>The login a remote image's server asks for (a tvheadend server's logos), or null for none.</summary>
public interface IRemoteImageLogins
{
    ValueTask<HttpLogin?> FindAsync(Uri url, CancellationToken ct);
}
