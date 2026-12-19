# The phone app (M26)

- **What** (the user's choices, 2026-12-10): a native app for Android and iPhone, not a browser around the web app. React Native with Expo (no Mac here: iPhone builds come from CI later), Android first (an emulator here, then the user's phone). Films and series only for now; music stays with the music apps ([Subsonic](subsonic.md)). On the iPhone, Apple's own player (AVPlayer) with HLS from the server, later.
- **Where:** its own repo, `StroopwafelCast/stroopwafelcast-app`, cloned next to this one (`../stroopwafelcast-app`).

## Signing in: a token

- **The user's call:** the account's own username and password, for which the server hands the app a token. No separate app password as music apps have.
- **`POST /api/auth/token`** (`TokenRequest`: username, password, `deviceName` such as "Pixel 8") → `TokenResponse` (`token`, `me`). The password checks are the web's (`CheckPasswordAsync` in `AuthEndpoints`, shared with `/login`), so the answers are the same: 403 away from home over HTTP, 429 while the account is paused, 401 for a wrong password or an administrator away from home, the `login` rate limit, and the same log lines ([Sign-in security](sign-in-security.md)). On success: `Signed {Username} in on {Device} from {Address} ({Where}) in the app`. It also sets the known-device cookie; the app's HTTP client keeps cookies, so the pause leaves the app alone as it does a browser that signed in before.
- **The token** (`Auth/AppTokens.cs`): `swc_` and 32 random bytes in base64url. Only its SHA-256 is stored, in `AppSessions` (with the user, the device name, the user's security stamp when it was made, created and last used), so a copy of the database signs nobody in.
- **Using it:** every request carries `Authorization: Bearer swc_…`: the API, images and streams. The default scheme (`CookieOrToken` in `Program.cs`) hands requests with a Bearer header to `AppTokenHandler`, the rest to the cookie, so every `RequireAuthorization()` and the admin policy apply as they are. State-changing requests still send `X-StroopwafelCast-Request: 1` ([API conventions](api-conventions.md)).
- **It follows the database** like a cookie ([Users](users.md)): through `UserSessions`, a removed user or a new password (another stamp) ends it at once, and a role or name change shows at once. A password changed in the app keeps that app's token (it takes the new stamp) and ends every other session, as the web does for its cookie.
- **It ends** when the app signs out (`POST /api/auth/logout` with the token revokes it), and after **30 days unused** (the user's call, like the web's cookie). Tokens are cached: last use is written at most once an hour, and the 30 days count from that.
- **Not yet** (the user's call): a list of the signed-in phones in the web app, each with Sign out. Until then, changing the password signs every phone out.

## Older and newer servers

- **The floor** (the user's call, 2026-12-11): every server whose `/api/health` lists `features` (0.9.9 on). The app reads health when connecting, when it starts and when it comes back to the front; without `features` it says the server is too old, and a `minAppVersion` above its own version asks for a newer app.
- **Each server feature the app uses** has a name in `ServerFeatures`, and the app shows it only when listed: `sign-in-codes` for Sign in another device, `downloads` for downloading, `watch-sync` for watch changes sent late. The rules: [API conventions](api-conventions.md), "Apps and older servers".

## Downloads

- **In the app** (the user's choices, 2026-12-12): a film, an episode, a season or a whole series, at a quality picked each time; the pick is a ceiling for the next download (1080p picked: a 4K film is 1080p, a 720p one its original). Every audio track and every subtitle the app draws (text, and pictures with `picture-subtitles`). On mobile data the app asks each time (the user's call, 2026-12-13): download now, or wait for Wi-Fi; on Wi-Fi it doesn't ask, and a download waits if the phone leaves it. The server converts what the phone can't take as it is: [Downloads](downloads.md) (feature `downloads`).
- **While it converts** (the user's choice, 2026-12-12): the app downloads the conversion as ffmpeg writes it, with its own downloader (not Android's DownloadManager), and shows one progress bar: minutes of the film on the phone ÷ its duration, with the time left. It writes the seek index into the file at the end.
- **Versions** (the user's idea, 2026-12-12): each download keeps its file's version. A download whose version matches the server's is played instead of streaming, online too (Up next and seek previews still come from the server); an outdated one says "Newer version on the server" and offers Update, and the player streams the newer file while the server can be reached. Without a connection the download always plays.

## Quality

- **Converted streams play as HLS** (feature `hls-streams`, [Playback](playback.md), "Converted streams as HLS"), on the iPhone since 2026-12-18 and on Android since 2026-12-19. A seek to a part that the player already loaded (up to 100 s before its end) is a jump in the player, because the server still has those segments. Any other seek is a new stream. The app ends its stream when the player closes. From a server without the feature, Android plays the one MP4 of `/remux`, where each seek is a new stream.
- **On the iPhone:** AVPlayer plays only MP4 as it is, so MKV is always a copy. HEVC tagged `hev1` is a copy too (`PlaybackVideo.codecTag`), because AVPlayer plays its sound without a picture. With a server without the feature, the app plays only what needs no conversion and asks for an update of the server.
- **Auto follows the connection** (2026-12-13), with the web's rules ([Auto quality](auto-quality.md)): the speed test (`/api/playback/speedtest`) before a film unless the speed remembered for this network (`PlaybackInfo.network`) already says the top fits, down on a stall or a buffer running low, up after a speed test once the buffer stays full. Two differences: expo-video doesn't show the app the bytes, so it judges from the player's buffer (`bufferedPosition`); and a switch restarts the stream at the playhead, as a seek does.
- **On mobile data** (the user's choices, 2026-12-13): Auto keeps to a limit set in the app's Account (No limit, 1080p, 720p or 480p; 720p unless changed), at once when the phone leaves Wi-Fi. A film no larger than the limit plays as it is. A size picked in the Quality menu plays as picked, on mobile data too. Downloads and DVD titles are left alone.
- No server change: the speed test and `network` were there before the app's floor.

## Watching offline

- **Watch state kept on the phone** (the user's idea, 2026-12-13): progress the app couldn't send (a download watched offline, a stream whose connection dropped) and played or unplayed marked on a download in the Downloads tab without the server are queued on the phone, and sent when the server answers again. Each says how long ago it happened, and a change made elsewhere since wins: [Playback](playback.md), "Watched offline". Behind `watch-sync`; an older server gets them without an age, and they overwrite as before.

## Its user agent

- `StroopwafelCastApp/<version>` with `Android` or `iPhone` (and the device): Administration's activity names it "StroopwafelCast app on Android" (`DeviceName`), as it does the Xbox app.

## Signing another device in

- **In the app** (2026-12-11): Account → Sign in another device scans the QR of a TV or computer on its sign-in page, or takes its code typed, then approves or denies it through the same endpoints as the web's `/link` ([Sign in with a code](sign-in-with-a-code.md)); the token is enough for them. `stroopwafelcast://link?code=…` opens that screen. The last character looks a typed code up, and a wrong one stays in the field. "A device wants to connect" shows over any page but the player while the app is open (`device-notices`, `src/components/device-notices.tsx`) and opens that screen.
- **From the phone's camera** the QR opens the browser, not the app: Android opens an app for an `https://` link only for a fixed domain the app was built with and that domain vouches for (App Links), and every server has its own address, often a home IP over HTTP. So the web offers **Open in the app** on Android instead, one tap, only while someone uses the app with this server: `phoneApp` in `GET /api/setup/status` is `AppTokens.AnyInUseAsync`, a token used within the 30 days. The app isn't for everyone yet, so other servers don't show it.

## Verified (2026-12-10)

`AppTokensTests` (a token signs its user in and only its hash is stored; unknown and altered tokens fail; 30 days unused end it, use keeps it going, also after a restart; a new stamp ends it; a password changed in the app keeps that token and ends the others; signing out; a removed user; a role and name change; device names cleaned) and `DeviceNameTests`. Against the API on a scratch data folder with curl: a token from `/api/auth/token`, `/api/auth/me` and the libraries with it, 401 without it or with a wrong one, 403 for an administrator's endpoint, the CSRF header still needed; away from home (`X-Forwarded-For` from loopback) 403 over HTTP and the administrator's 401; five wrong passwords from five addresses paused the account (429), while the app's cookie jar and home still signed in; a password changed with one token kept it and ended another token and a web cookie; sign-out and a removed user ended theirs; no token in the log.
