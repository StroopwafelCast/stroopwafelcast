namespace StroopwafelCast.Api.Infrastructure;

/// <summary>
/// What this server can do, by name, in <c>GET /api/health</c> (<see cref="Endpoints.HealthResponse.Features"/>): apps
/// show a feature only when the server lists it, rather than comparing versions (docs/api-conventions.md, "Apps and
/// older servers"). A name is kebab-case, added with its feature, and never reused or renamed. A feature that depends
/// on this server (its platform, say) is decided in <see cref="All"/>.
/// </summary>
public static class ServerFeatures
{
    /// <summary>Signing another device in with its code (docs/sign-in-with-a-code.md).</summary>
    public const string SignInCodes = "sign-in-codes";

    /// <summary>Films and episodes converted into whole files for the app to download (docs/downloads.md).</summary>
    public const string Downloads = "downloads";

    /// <summary>A DVD's main title converted for the app to download, with every audio track (docs/downloads.md).</summary>
    public const string DvdDownloads = "dvd-downloads";

    /// <summary>A client's report that a disc's menu failed (and the film played instead), for the server's log (docs/dvd-discs.md).</summary>
    public const string DiscProblems = "disc-problems";

    /// <summary>
    /// Watch changes an app sends late (watched or marked offline) say how long ago they happened, and lose to a newer
    /// change (docs/playback.md, "Progress").
    /// </summary>
    public const string WatchSync = "watch-sync";

    /// <summary>
    /// Picture subtitles (PGS, DVD) the player draws itself, from <c>/api/files/{file}/subtitles/{key}/pictures</c>
    /// (<c>PlaybackSubtitle.Pictures</c>), instead of having them drawn into the video (docs/subtitles.md).
    /// </summary>
    public const string PictureSubtitles = "picture-subtitles";

    /// <summary>Converted films as HLS (<c>POST /api/files/{file}/hls</c>), which the iPhone needs (docs/playback.md).</summary>
    public const string HlsStreams = "hls-streams";

    /// <summary>Where a video's picture is inside black bars (<c>TrickplayInfo.Picture</c>, docs/black-bars.md).</summary>
    public const string PictureArea = "picture-area";

    /// <summary>The devices that show a sign-in code now (<c>GET /api/auth/codes</c>), and the kind and address of a code's device (docs/sign-in-with-a-code.md).</summary>
    public const string DeviceNotices = "device-notices";

    /// <summary>
    /// A disc's extras have a picture (<c>DiscExtraResponse.Picture</c>), and a Blu-ray lists them too: they play with
    /// <c>title</c> on every request of the file (<c>PlaybackInfo.BlurayTitle</c>, docs/blu-ray.md).
    /// </summary>
    public const string DiscExtras = "disc-extras";

    /// <summary>
    /// The app signs in through the server's sign-in provider (<c>POST /api/auth/provider/app</c>, and <c>provider</c>
    /// in <c>GET /api/setup/status</c>; docs/sign-in-provider.md, "The phone app").
    /// </summary>
    public const string ProviderSignIn = "provider-sign-in";

    /// <summary>
    /// Subtitles of live channels from teletext: <c>LivePlayInfo.Subtitles</c> and <c>LiveSignalResponse.Subtitles</c> say
    /// whether a converted channel has them (docs/live-tv-subtitles.md).
    /// </summary>
    public const string LiveSubtitles = "live-subtitles";

    /// <summary>Every feature this server has.</summary>
    public static IReadOnlyList<string> All { get; } = [SignInCodes, Downloads, DvdDownloads, DiscProblems, WatchSync, PictureSubtitles, HlsStreams, PictureArea, DeviceNotices, DiscExtras, ProviderSignIn, LiveSubtitles];
}
