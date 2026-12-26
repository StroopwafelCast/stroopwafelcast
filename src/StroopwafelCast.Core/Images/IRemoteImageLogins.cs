using StroopwafelCast.Core.LiveTv;

namespace StroopwafelCast.Core.Images;

/// <summary>What a remote image (a channel's logo, a programme's picture) may do, by the source that named it.</summary>
public interface IRemoteImageLogins
{
    /// <summary>The login the image's server asks for (a tvheadend server's logos), or null for none.</summary>
    ValueTask<HttpLogin?> FindAsync(Uri url, CancellationToken ct);

    /// <summary>Whether a playlist or guide at home names this image: then it may be at home too (<see cref="SourceHome"/>).</summary>
    Task<bool> IsFromHomeAsync(string url, CancellationToken ct);
}
