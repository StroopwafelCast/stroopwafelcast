# Install

StroopwafelCast is a self-hosted media server. It shows your movies and TV shows with posters and descriptions. It also
plays your music, live TV and radio. You use it in the browser on a computer, a phone or a TV. It runs as one Docker
container, as a service on [Windows](windows.md), or as a package on a [Synology](synology.md) NAS.

## What you need

- A computer that stays on (a PC, mini PC, NAS or Raspberry Pi) with **Docker** and **Docker Compose**. Linux works best.
  Docker Desktop on a Mac also works, but without the TV and radio sticks. On Windows, use the [installer](windows.md). On a
  Synology NAS, use the [package](synology.md).
- Your media in folders. StroopwafelCast only reads them. It never writes next to your files.
- An Intel or AMD processor (x86-64), or a [Raspberry Pi 4](#raspberry-pi).

On a TrueNAS SCALE system, follow [TrueNAS SCALE](truenas.md) instead. On a Synology NAS, follow [Synology](synology.md). On Windows, follow [Windows](windows.md).

## Start

1. Make a folder and download [`compose.yaml`](../../compose.yaml) into it:
   ```sh
   mkdir ~/stroopwafelcast && cd ~/stroopwafelcast
   curl -O https://stroopwafelcast.org/compose.yaml
   ```
2. In `compose.yaml`, uncomment the media lines. Change the paths to your folders:
   ```yaml
   - /home/you/Videos/Movies:/media/movies:ro
   - /home/you/Videos/Shows:/media/shows:ro
   - /home/you/Music:/media/music:ro
   ```
3. Run this command in that folder: `docker compose up -d`
4. Open `http://<that computer's address>:8097`. A wizard helps you to create your account and to add your media. The
   first account is the administrator. (From outside your network, setup asks for a code from the log. See
   [On a server of its own](away-from-home.md#on-a-server-of-its-own).)
5. In the wizard, choose the folders of your media. The wizard fills in a folder in `/media` with a usual name, such as
   `movies`, `Films`, `TV Shows` or `Music`. Use the folders as StroopwafelCast sees them: `/media/movies`
   (Movies), `/media/shows` (TV shows) and `/media/music` (Music). **Browse** next to the folder field shows the
   available folders.
   To keep StroopwafelCast from getting posters and descriptions online, open **Options** there and switch that off.

## Raspberry Pi

StroopwafelCast runs on a Raspberry Pi 4 with a 64-bit system. The command `uname -m` must show `aarch64`. Follow the same
steps as on another computer. The first start can take more than a minute.

- **Works well:** music, internet radio, and videos that your device can play without picture conversion. Most H.264
  movies are in this group. Sound conversion also works.
- **Radio sticks:** an [RTL-SDR stick](tv-and-radio-sticks.md#an-rtl-sdr-stick-fm-and-dab) works well for FM and DAB+.
  Connect it to a black USB port. The blue ports weaken the signal.
- **Too slow:** picture conversion. The Pi can do this at 480p. At 720p and 1080p, the video stops to buffer. HEVC movies on
  a browser that cannot play HEVC need this conversion. [Video conversion](video-conversion.md) tells you which videos need
  it.

> [!NOTE]
> Nobody has tested TV sticks in a Raspberry Pi with StroopwafelCast yet. Other ARM computers, such as a Mac with Apple
> Silicon, are not tested either.

## The first scan

The first scan reads every file and gets posters and descriptions from TMDB. For a few hundred movies, this takes a few
minutes. You can start to watch during the scan.

Movies and episodes that you copy into the folders later appear automatically. [Libraries and file names](libraries.md)
tells you when they appear, and how to name files so that StroopwafelCast finds them.

## Where things are kept

StroopwafelCast keeps all its data (database, settings, artwork, caches, logs) in `./config`, next to `compose.yaml`.
To back up all this data, back up that folder. StroopwafelCast never changes your media folders.

## Optional settings

Most people do not need these settings. Put them in an `environment:` list in the service in `compose.yaml`:

```yaml
services:
  stroopwafelcast:
    image: ghcr.io/stroopwafelcast/stroopwafelcast:latest
    environment:
      - PUID=1001
      - PGID=1001
```

- `PUID` and `PGID`: the user and group that StroopwafelCast runs as. The default is 1000, the first user on most Linux
  systems. `./config` belongs to that user, and that user must be able to read your media. The command `id` shows your
  numbers. If the log says that the user cannot write to `/config`, give this user read and write access to that folder.
- `TZ`: the time zone, such as `Europe/Amsterdam`, for the logs and the file names of recordings. Without it,
  StroopwafelCast uses the time zone of the browser in which you created your account.
- `StroopwafelCast__KnownProxies`: see [Away from home](away-from-home.md#a-reverse-proxy-with-https).
- `StroopwafelCast__HomeNetworks`: the networks that are your home network. See
  [What works only at home](away-from-home.md#what-works-only-at-home).

After a change, run `docker compose up -d` again.

## Logs

- Administration → System → **Logs** shows the logs live. **Download** gives you the log of one day, or a zip file with
  all days. You can send this file with a question.
- `docker compose logs -f` shows the logs in a terminal. Run it in the folder with `compose.yaml`.
- `./config/logs` contains one log file for each day.

## Next

- [Updating](updating.md): how to get a new version, and how to go back.
- [Video conversion](video-conversion.md): how to use NVIDIA, Intel or AMD graphics to convert movies quickly.
- [Away from home](away-from-home.md): how to use StroopwafelCast from the internet. This is not possible by default.
- [TV and radio sticks](tv-and-radio-sticks.md): antenna TV, FM and DAB+.
