# StroopwafelCast

A self-hosted media server (Jellyfin-like): ASP.NET Core 10 + EF Core (SQLite) backend and a React + shadcn/ui frontend. The plan and milestones are in `docs/plan.md`.

**Name:** the app is **StroopwafelCast** everywhere (2026-11-28): UI text, projects, namespaces, the `StroopwafelCast:` config section, `STROOPWAFELCAST_*` variables, `stroopwafelcast.*` storage keys, `X-StroopwafelCast-*` headers. Lowercase `stroopwafelcast` for the image, repo, files and keys. Logo: a stroopwafel with a play button and broadcast arcs, and the wordmark (`web/src/assets/stroopwafelcast.png`, `mark.png`, favicon and app icons), all drawn by `scripts/render-logo.mjs`: change the script, not the PNGs. The Xbox app draws its own pictures from a copy of `stroopwafelcast-mark.svg` (its `Art/`).

**The old name:** until 0.8.1 it was NetNietFlix (Marquee in code). 0.9.x carried old installs over; that code was removed on 2026-12-08, once everyone had upgraded (the user's call), so nothing reads the old names any more (`marquee.db`, `Marquee__*`, `MARQUEE_DATA_DIR`, `.marqueeignore`, the old cookie, CSRF header and storage keys). Don't add them back. The old images, `ljfloor/netnietflix` and `ljfloor/stroopwafelcast`, get no updates since 0.9.3.

## Rules that apply everywhere

- **Writing style:** write replies, docs, commit messages and pull requests in the style of Simplified Technical English (ASD-STE100). Use short sentences (20 words at most for an instruction, 25 for a description), one idea in each sentence, active voice and simple tenses. Write instructions as commands. Use one name for each thing. Do not use idioms, contractions or semicolons. Technical names (code, commands, product terms) stay as they are. Keep the reasons: say why when it matters. Do not rewrite existing text only for style. This is STE style, not checked compliance, so do not call it STE-compliant.
- Node isn't on PATH in non-interactive shells: `export PATH=$HOME/.nvm/versions/node/v26.13.0/bin:$PATH` (the nvm default is an alpha). `npm run dev` at the repo root starts the API (http://localhost:5180) and Vite (http://localhost:5173, open this one). Dev data is in `./data`.
- **Branches** (the user's call, 2026-12-03): `dev` is the default branch. Each feature or fix gets a branch off `dev` (`fix/…`, `feature/…`) and a pull request into `dev`; nothing is committed to `main` directly. **A release** (the user's call, 2026-12-07) is a pull request straight from `dev` into `main` (merge commit), then the tag `vX.Y.Z` on `main`: no release branch and no pull request back into `dev`. The tag sets the version of the image and the installer; `Directory.Build.props` only labels untagged builds (`X.Y.Z-dev.N`) and local runs, so bump it on `dev` in any pull request before the release (`main` is what's released; the website follows the latest release).
- **Tests run on GitHub Actions, not here** (the user's call). Locally: build, typecheck and lint, and at most the tests of what changed (`dotnet test --project tests/StroopwafelCast.Tests --filter-class …`); never the full suites or `scripts/e2e.sh` unless the user asks. After a push, follow the run with `gh run watch` and fix what fails. Push only when the user asks.
- **.NET tests** are in `tests/StroopwafelCast.Tests` (xUnit v3; [development.md](docs/development.md)). **Every fixture is made up**: no real titles, channels, stations or people, invented release groups, `*.test` hosts, arbitrary ids, nothing of the user's own. Tests that need ffmpeg, dvdauthor or a simulator carry `[Trait("Category", "Media")]`. The docs still name old test classes where they say how something was verified.
- **Other repos are cloned next to this one** in `~/Projects`, never inside it (the user's call, 2026-12-10): the Xbox app (`stroopwafelcast-xbox`), the phone app (`stroopwafelcast-app`) and the website (`stroopwafelcast.org`). Commit their changes in their own repos.
- Write dotnet output to a file rather than piping it into `tail` or `grep` (leftover MSBuild nodes hold the pipe open), or set `MSBUILDDISABLENODEREUSE=1`.
- Never open browsers or windows on the user's display. UI checks run headless (Playwright).
- Tests and the e2e never touch the real TV stick, the RTL-SDR or the real TMDB key: `scripts/e2e.sh` turns them off, and new tests must too.
- **Media folders are read-only.** Never write anything next to media; generated data goes in the data directory.
- **It runs on Windows too** ([windows.md](docs/windows.md)): compare and contain server paths through `LibraryPaths` (never `StartsWith(folder + "/")`), read files that something else replaces or deletes (our caches, live HLS) through `SharedFile`/`SharedFileResult`, start tools with `ToolProcess.Utf8()`, and name executables without assuming no `.exe`.
- **Scan fast, prepare later:** a scan only does what people need to see and browse; anything made ahead of time runs in the background after it, gives way to people watching, and nothing waits for it.
- **API:** after `dotnet build`, run `npm --prefix web run gen:api` and commit `web/openapi.json` and `schema.d.ts`. State-changing requests send `X-StroopwafelCast-Request: 1`. Every `DateTime` is UTC; no `DateTimeOffset`. The API only grows: apps meet older and newer servers ([api-conventions.md](docs/api-conventions.md), "Apps and older servers").
- **UI:** compact (Mira: 28px controls, 12px text) and snappy (nothing longer than 150 ms, `transition-colors` only; `npm --prefix web run lint` checks). Anything new on a watching or listening page must work by D-pad in TV mode.
- The user's phone is an iPhone (every browser there is WebKit): keep phone layouts and playback working there. When playback fails, ask for a screenshot of the failure screen rather than guessing.
- Keep the docs current: a change in behaviour goes into the file for its subject, and a new subject gets a file and a row below. `README.md` is the public front page: a new feature people would look for goes in its list.
- **The user guide** (`docs/guide/`, written for people, not for Claude) is published on **stroopwafelcast.org** from the latest release (the site, `StroopwafelCast/stroopwafelcast.org`, cloned in `~/Projects/stroopwafelcast.org`, checks this repo out at the release tag). A change people notice also updates its guide page, in the same commit. `docs/guide/README.md` is the site's sidebar (its `##` groups and links); the homepage's feature list is README's "What it does" (a bullet's bold start is its title). Links between guide pages are relative (`truenas.md#nvidia`), so they work on GitHub too; notes are GitHub alerts (`> [!TIP]`). No internals, test names or milestone tags there, and nothing of the user's own setup.

## Documentation index

The rest of this guidance lives in `docs/`, one file per subject. Read the "Start here" files before changing anything, then the files for what you're changing. The files link to each other; a name in the prose such as "Chapters in Playback" is a bullet in that file.

### Start here

| File | What is in it |
|---|---|
| [layout.md](docs/layout.md) | The projects and folders: the API host, Core's domain services by folder, the web app (no tests for now). |
| [development.md](docs/development.md) | Running the dev servers (`dev:lan`, `dotnet watch` quirks, polling, the orphaned-app guard), the ffmpeg and radio tools, the CI policy and keeping CI quick, every test command, the e2e walkthrough and its fakes, hardware tests. |
| [api-conventions.md](docs/api-conventions.md) | Generated API types, build-time side effects, JSON, status codes and validation, CSRF, UTC times, read-only media folders, the User-Agent of outgoing requests. |
| [outside-data.md](docs/outside-data.md) | Data from outside is never trusted: decoding pictures, names and links from other servers, limits on guides and playlists, slow patterns, and the guard on every outgoing request (never to the home network, `MayGoHome`, sources at home, ffmpeg's proxy). |
| [ui-rules.md](docs/ui-rules.md) | Density, motion, shadcn components, ScrollRow, the home-screen app, safe areas, text fields on touch screens, icons, data fetching. |
| [plan.md](docs/plan.md) | The plan: context, the stack and its versions, the data model, and every milestone (M0–M20) with the user's choices. |
| [guide/](docs/guide/README.md) | The user guide people get (not for Claude), published on stroopwafelcast.org: installing, Windows, updating, TrueNAS, Synology, video conversion, away from home, libraries and file names, watching, DVDs, music, music apps, live TV, recording, radio, the sticks, the TV, people, signing in with Authentik and others, name and logo, open-source parts. |

### Libraries

| File | What is in it |
|---|---|
| [scanning.md](docs/scanning.md) | Read-only scanning, the naming fallbacks for films, episodes, seasons and extras, Needs attention, scan fast prepare later, when scans run and folder watching. |
| [metadata.md](docs/metadata.md) | TMDB: the built-in key, per-library fetching, the scan phase, lookup order and matching, state rules, seasons and episode groups, images and the artwork prefetch. |
| [collections.md](docs/collections.md) | TMDB's and admins' collections: membership, editing, images, when one shows. |
| [browsing.md](docs/browsing.md) | User data, item lists, search, library order, the sidebar, filters, genres, person bios, the item context menu, item pages, the phone drawer, web query options. |
| [users.md](docs/users.md) | User management, display names, access to libraries, Live TV and Radio, the age limit, pictures, sessions that follow the database. |
| [watch-history-import.md](docs/watch-history-import.md) | Importing watch history from Jellyfin, Emby and Plex: the page, sign-ins, matching, pictures, merging, Plex's servers and people, live tests. |

### Playback

| File | What is in it |
|---|---|
| [playback.md](docs/playback.md) | Methods (direct, remux, audio, transcode), converted streams fed through MSE in parts, the iPhone, the failure screen, file-relative time, progress, what's next, carried-over user data, chapters, speed, the player route, clicks and taps. |
| [subtitles.md](docs/subtitles.md) | Subtitles drawn by the player: embedded text tracks, sidecars, picture subtitles burned in. |
| [transcoding.md](docs/transcoding.md) | NVENC and CPU paths, exact starts, sizes, burn-in, limits, measured speeds. |
| [auto-quality.md](docs/auto-quality.md) | Auto following the connection: speed measurement, stepping down and up, speeds per network, the speed test, dropped frames, switches spliced onto the buffer. |
| [downloads.md](docs/downloads.md) | Whole MP4s for the phone app to download: targets and ids, every audio track, one at a time beside people watching, the cache, the API. |
| [seek-previews.md](docs/seek-previews.md) | Trickplay thumbnails: made in the background, DVD titles, the video being played first, the per-library switch. |
| [black-bars.md](docs/black-bars.md) | Black bars inside a video: found from the seek previews, left out of view by the players, subtitles in a bar. |
| [skip-intro.md](docs/skip-intro.md) | Intros and credits from shared sound, dark credits, scene cuts, chapters first, the background pass, the per-library switch. |
| [dvd-discs.md](docs/dvd-discs.md) | DVD copies with their menus: reading discs, scanning, playing titles, angles, subtitles, prepared menus, the virtual machine in the browser, the intro, the disc's own Resume. |
| [blu-ray.md](docs/blu-ray.md) | Blu-ray images: our own reader (UDF 2.50, playlists, seek tables), choosing the main film, the stream for ffmpeg, subtitles read from where someone watches. |

### Live TV and radio

| File | What is in it |
|---|---|
| [live-tv.md](docs/live-tv.md) | Playlists and guides, parsing, mapping, channel identity and numbers, logos and programme pictures, playing, the shared proxy and its URLs, ad breaks, groups, slates, order and favourites, the guide page. |
| [live-tv-conversion.md](docs/live-tv-conversion.md) | Playlist channels converted to our own HLS (which, copy or transcode, inputs), connection limits, Xtream Codes accounts. |
| [live-tv-subtitles.md](docs/live-tv-subtitles.md) | Subtitles from teletext: which channels, the decoder, the clock, the HLS subtitle track, when the menu shows, tests. |
| [tvheadend.md](docs/tvheadend.md) | External tvheadend servers as a channel source: the API it reads, channels and groups from tags, playing, the Digest login, its guide and logos. |
| [tv-tuners.md](docs/tv-tuners.md) | The DVB stick: the Linux DVB API, driver quirks, scanning, the guide from the air, watching, viewers, the live player's window, the simulator. |
| [tv-recording.md](docs/tv-recording.md) | Recording programmes and series: converted and as broadcast, relayed channels, who wins a tuner, recordings as items, rows as history, series rules, conflicts. |
| [radio.md](docs/radio.md) | Radio playlists and the RTL-SDR: one station on FM and DAB+, playing, the stick, rtl_tcp and other SDR servers, the FM demodulator and RDS, our own DAB+ decoder, logos, frequency correction, scans, the player bar, the simulator. |

### Music

| File | What is in it |
|---|---|
| [music.md](docs/music.md) | Music libraries: items, tags, the naming rules (after Platenkast), scans, covers, the API, the player and queue, playlists, the UI, tests. |
| [music-online-info.md](docs/music-online-info.md) | Artists' pictures, bios and album covers from MusicBrainz, Wikidata, Wikipedia, Deezer and the Cover Art Archive: matching, what's stored, when, merged name variants. |
| [listenbrainz.md](docs/listenbrainz.md) | Sending plays to people's own ListenBrainz accounts: the switch, the token, what is sent and when, plays that wait, a refused token. |
| [subsonic.md](docs/subsonic.md) | The OpenSubsonic API for music apps: app passwords (the user menu's Account → Subsonic API), turning it off (Administration → Music), responses, ids, methods, streams and conversions, radio as endless AAC. |

### Across the app

| File | What is in it |
|---|---|
| [tv-layout.md](docs/tv-layout.md) | The 10-foot layout: telling an Xbox, controller input, spatial navigation, toolbars, sounds, layout scale, button glyphs, the players, the controller test page. |
| [sign-in-with-a-code.md](docs/sign-in-with-a-code.md) | Signing a TV in with a code a signed-in phone approves: the codes, their limits, the API, the sign-in page and `/link`, phishing. |
| [sign-in-security.md](docs/sign-in-security.md) | Servers on the internet: the home network (`HomeNetworks`, and when it fails open), what's kept for home (setup with a code from the log, codes, administrators, HTTPS), the per-account pause and known devices, common passwords, the sign-in log lines for fail2ban, Administration → Users → Security, the security headers. |
| [two-factor.md](docs/two-factor.md) | Two-factor authentication: authenticator codes and recovery codes, who must have it, the API, the pause after wrong codes, the command for a locked-out administrator. |
| [sign-in-provider.md](docs/sign-in-provider.md) | Signing in through OpenID Connect (Authentik, Authelia, Keycloak, Pocket ID): matching and linking accounts, accounts without a password, the flow and the ID token, what differs between providers, the tests. |
| [devices.md](docs/devices.md) | The devices people are signed in on: what is kept, signing one out, sessions from before, Sign out everywhere, the notice of a new sign-in for administrators. |
| [third-party-licenses.md](docs/third-party-licenses.md) | About → Open-source licenses: the web app's list from the build (Vite plugin), the server's from its deps.json and the notices the build copies, the programs in the image, the fallback texts and the fail-on-missing rule, the page and its TV scrolling. |
| [discovery.md](docs/discovery.md) | Finding the server on the network: why Docker's bridge needs a scan, the server's id, the UDP answer, the Xbox app's broadcast and scan. |
| [phone-app.md](docs/phone-app.md) | The phone app: the user's choices, its own repo, signing in with a token (`POST /api/auth/token`, the Bearer header, what ends it), its user agent, downloads. |
| [xbox-app.md](docs/xbox-app.md) | The Xbox app: its own repo (cloned next to this one, in `~/Projects/stroopwafelcast-xbox`, where its README has the app itself), what the web app does inside it, its pictures. |
| [administration.md](docs/administration.md) | Administration → System: the folder picker, logs, status and storage, activity, tasks; and watching work live (`MediaWorkGate`, live scans, the task spinner). |
| [branding.md](docs/branding.md) | The server's own name, icon and banner: where they are kept, the API and health, what shows them on the web and in the phone app. |
| [docker.md](docs/docker.md) | The image, the Dockerfile and entrypoint, health, proxies and backups, hardware in containers, the e2e against the image, what was verified. |
| [windows.md](docs/windows.md) | The Windows build: the user's choices, the package, hosting as a service (data folder, `settings.json`, port, the job object), paths and the folder picker, files replaced while open, what's off, the installer, its CI and smoke test, what's untried. |
| [synology.md](docs/synology.md) | The Synology package without Docker: how it is built, glibc, its libraries and licenses, DSM's user and permissions, graphics, start and stop, its CI and smoke test, what only a NAS can test. |
