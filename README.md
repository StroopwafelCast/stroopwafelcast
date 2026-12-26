<p align="center"><img src="web/src/assets/stroopwafelcast.png" alt="StroopwafelCast" width="420"></p>

A self-hosted media server for movies, TV shows, music, live TV and radio. It runs as one Docker container, or as a
service on Windows, and plays in the browser: on a computer, a phone or a TV.

**[stroopwafelcast.org](https://stroopwafelcast.org)** has screenshots, the install guide and the rest of the guide.

## What it does

- **Works out of the box:** one container, or an installer on Windows. A short setup adds your media, and the posters
  come by themselves.
- **Movies and TV shows** from your own folders, with posters, descriptions and cast from TMDB.
- **Plays what a browser can't:** transcodes on your GPU. HDR and Dolby Vision look right on a normal screen too.
  Subtitles, chapters, seek previews and Skip intro come from your own files.
- **Disc images:** plays Blu-ray and DVD `.iso` files, with the menus of DVDs.
- **Live TV:** bring your own channels if you want them: M3U playlists with XMLTV guides, Xtream Codes accounts, a
  tvheadend server, or a DVB-T/T2/C tuner stick. With the subtitles that channels send as teletext.
- **Recording:** a programme or a whole series, straight from the TV guide.
- **Radio:** internet stations, and FM and DAB+ with an RTL-SDR stick, in the server or on
  another device in your network. SpyServer and SoapySDR servers work too.
- **Music:** artists, albums and songs from your files' tags, artist pictures and bios, synced lyrics, playlists, even
  loudness between songs, play history to ListenBrainz, and the OpenSubsonic API for phone music apps (Amperfy,
  Symfonium, …).
- **On your phone:** an [iPhone app](https://apps.apple.com/app/stroopwafelcast/id6849316679) in the App Store, and an
  [Android app](https://github.com/StroopwafelCast/stroopwafelcast-app/releases/latest) to install as an APK. Watch live
  TV, and download movies and episodes to watch offline; where you got to and what you marked played is synced when the
  server's back.
- **On the TV:** an [Xbox app](https://apps.microsoft.com/detail/9PP75K0WPTL7) in the Microsoft Store, and a TV layout for a controller or remote on any TV's browser.
- **Several people,** each with their own watch history, favourites and playlists, an age limit, and access to the
  libraries, live TV and radio you choose. Two-factor authentication for whoever wants it, or for everyone, and a list
  of the devices each person is signed in on. People can also sign in through Authentik, Authelia, Keycloak or
  Pocket ID.
- **Import from Jellyfin, Emby or Plex:** bring along what everyone watched, where they were, and their favourites.

## Start

**On Windows** (10 or 11, 64-bit): download `StroopwafelCast-…-win-x64-setup.exe` from the
[latest release](https://github.com/StroopwafelCast/stroopwafelcast/releases/latest), run it, and open
`http://localhost:8097`. It runs as a service, so it starts with the computer. TV and radio sticks need the Docker
version on Linux.

**On a Synology NAS** (DSM 7.2 or newer, Intel or AMD): download `StroopwafelCast-…-synology-x86_64.spk` from the
[latest release](https://github.com/StroopwafelCast/stroopwafelcast/releases/latest) and choose **Manual Install** in
Package Center. The [guide](docs/guide/synology.md) has the steps.

**With Docker** you need Docker Compose, on a computer that stays on: a PC, mini PC or NAS with an Intel or AMD processor,
or a [Raspberry Pi 4](docs/guide/install.md#raspberry-pi).

1. Make a folder and put [`compose.yaml`](compose.yaml) in it (`curl -O https://stroopwafelcast.org/compose.yaml`).
2. Uncomment its media lines and point them at your folders.
3. `docker compose up -d`
4. Open `http://<that computer>:8097`, create your account and add your libraries.

The [guide](docs/guide/README.md) has the rest: [installing](docs/guide/install.md), [Windows](docs/guide/windows.md), updating, video conversion,
TrueNAS, Synology, naming your files, TV and radio sticks, recording, music apps, and the Xbox. It's also on [stroopwafelcast.org](https://stroopwafelcast.org/docs/install/).

## Hardware encoding

A graphics card, or the graphics built into the processor, converts video many times faster than the processor alone.
What it takes depends on the brand:

- **[NVIDIA](https://stroopwafelcast.org/docs/video-conversion/#nvidia):** the NVIDIA driver and the NVIDIA Container
  Toolkit on the computer, and the `deploy:` block in `compose.yaml`.
- **[Intel](https://stroopwafelcast.org/docs/video-conversion/#intel):** `/dev/dri` in `compose.yaml`.
- **[AMD](https://stroopwafelcast.org/docs/video-conversion/#amd):** `/dev/dri` in `compose.yaml` (untested so far).

Without one, the processor does it.

## Building it yourself

The server is ASP.NET Core 10 with EF Core and SQLite; the web app is React with shadcn/ui. You need the .NET 10 SDK
and Node.js.

```sh
npm install && npm --prefix web install
npm run get-ffmpeg   # a portable ffmpeg in .tools/, for playback and scanning
npm run dev          # the API on :5180 and the web app on http://localhost:5173
```

[docs/](docs/) explains how everything works, one subject per file; [CLAUDE.md](CLAUDE.md) indexes them. The website is
[StroopwafelCast/stroopwafelcast.org](https://github.com/StroopwafelCast/stroopwafelcast.org).

## License

StroopwafelCast is free software under the [GNU General Public License, version 3 or later](LICENSE). The parts it
includes, with their licenses, are listed in the app under About → Open-source licenses.

This product uses the TMDB API but is not endorsed or certified by TMDB.
