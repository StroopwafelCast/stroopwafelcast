<p align="center"><img src="web/src/assets/stroopwafelcast.png" alt="StroopwafelCast" width="420"></p>

A self-hosted media server for movies, TV shows, music, live TV and radio. It runs as one Docker container, or as a
service on Windows, and plays in the browser: on a computer, a phone or a TV. There are apps for
[iPhone](https://apps.apple.com/app/stroopwafelcast/id6849316679),
[Android](https://github.com/StroopwafelCast/stroopwafelcast-app/releases/latest) and
[Xbox](https://apps.microsoft.com/detail/9PP75K0WPTL7).

**[stroopwafelcast.org](https://stroopwafelcast.org)** has screenshots, the install guide and the rest of the guide.

## What it does

- **Works out of the box:** Install on Windows, Synology, TrueNAS, or use Docker. Transcoding is automatically detected.
- **Your movies and TV shows:** Select where you store your media, and get posters, descriptions and cast from
  [TMDB](https://www.themoviedb.org/).
- **Automatic transcoding:** Something doesn't play on your device? StroopwafelCast will transcode it for you, on
  NVIDIA, Intel or AMD.
- **Disc images:** Support for `.iso` files for both DVD and Blu-ray.
- **Live TV:** Add your IPTV, tvheadend or Xtream Codes account. Or use a DVB-T/T2/C tuner stick.
- **Radio:** You can add your internet radio stations. Do you have an
  [RTL-SDR](https://www.rtl-sdr.com/about-rtl-sdr/) stick? Then you can tune in to FM and DAB+.
- **Music:** For the audiophiles. StroopwafelCast extracts metadata, and can fill in with data from the internet.
  Automatic lyrics for most songs.
- **Import from Jellyfin, Emby or Plex:** An easy way to migrate your progress and favorites, or to run
  StroopwafelCast alongside them.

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
