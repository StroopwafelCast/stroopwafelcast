<p align="center"><img src="web/src/assets/stroopwafelcast.png" alt="StroopwafelCast" width="420"></p>

A self-hosted media server for films, series, music, live TV and radio. It runs as one Docker container and plays in
the browser: on a computer, a phone (iPhone included) or a TV.

**[stroopwafelcast.org](https://stroopwafelcast.org)** has screenshots, the install guide and the rest of the guide.

## What it does

- **Films and series** from your own folders, with posters, descriptions and cast from TMDB. Your media folders are
  only read: nothing is ever written next to your files.
- **Plays what a browser can't:** HEVC, DTS and MKV are converted while you watch, on an NVIDIA card or the processor.
  Auto quality follows the connection. Subtitles (text and picture), chapters, skip intro and credits, and seek previews.
- **DVD copies with their menus:** an unencrypted `.iso` or `VIDEO_TS` plays with the disc's own menu.
- **Live TV:** M3U playlists with XMLTV guides, Xtream Codes accounts, or a DVB-T/T2/C tuner stick. Record a programme
  or a whole series from the guide.
- **Radio:** internet stations, and FM and DAB+ with an RTL-SDR stick.
- **Music:** artists, albums and songs from your files' tags, artist pictures and bios, playlists, and the
  OpenSubsonic API for phone music apps (Amperfy, Symfonium, …).
- **On the TV:** a 10-foot layout you use with a D-pad or controller (Edge on an Xbox), and signing in by scanning a code
  with your phone.
- **Several people,** each with their own watch history. Bring yours along from Jellyfin, Emby or Plex.

## Start

You need Docker with Docker Compose, on an x86-64 computer that stays on (a PC, mini PC or NAS).

1. Make a folder and put [`compose.yaml`](compose.yaml) in it (`curl -O https://stroopwafelcast.org/compose.yaml`).
2. Uncomment its media lines and point them at your folders, and set `PUID`/`PGID` to your user (`id` shows them).
3. `docker compose up -d`
4. Open `http://<that computer>:8097`, create your account and add your libraries.

The [guide](docs/guide/README.md) has the rest: [installing](docs/guide/install.md), updating, video conversion,
TrueNAS, naming your files, TV and radio sticks, recording, music apps, the Xbox, and moving over from NetNietFlix
(StroopwafelCast's old name). It's also on [stroopwafelcast.org](https://stroopwafelcast.org/docs/install/).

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
