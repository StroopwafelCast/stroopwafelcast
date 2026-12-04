# Install

StroopwafelCast is a self-hosted media server: your films and series with posters and descriptions, your music, and
live TV and radio if you want them, played in the browser on a computer, a phone or a TV. It runs as one Docker
container, or as a service on [Windows](windows.md).

## What you need

- A computer that stays on (a PC, mini PC or x86 NAS) with **Docker** and **Docker Compose**. Linux works best;
  Docker Desktop on a Mac works too, without the TV and radio sticks. On Windows, use the [installer](windows.md).
- Your media in folders. StroopwafelCast only reads them: it never writes next to your files.
- An x86-64 (Intel/AMD) processor. ARM (Raspberry Pi, Apple Silicon) isn't supported yet.

On a TrueNAS SCALE system, follow [TrueNAS SCALE](truenas.md) instead; on Windows, [Windows](windows.md).

## Start

1. Make a folder and download [`compose.yaml`](../../compose.yaml) into it:
   ```sh
   mkdir ~/stroopwafelcast && cd ~/stroopwafelcast
   curl -O https://stroopwafelcast.org/compose.yaml
   ```
2. In `compose.yaml`, uncomment the media lines and point them at your folders:
   ```yaml
   - /home/you/Videos/Films:/media/films:ro
   - /home/you/Videos/Series:/media/series:ro
   - /home/you/Music:/media/music:ro
   ```
3. In that folder: `docker compose up -d`
4. Open `http://<that computer's address>:8097` and create your account: the first one is the administrator. (From
   outside your network, setup asks for a code from the log: see [On a server of its own](away-from-home.md#on-a-server-of-its-own).)
5. Add libraries with the folders as StroopwafelCast sees them: `/media/films` (Movies), `/media/series` (TV shows)
   and `/media/music` (Music). **Browse** next to the folder field shows what's there.

## The first scan

The first scan reads every file and fetches posters and descriptions from TMDB; a few hundred films take a few minutes.
You can start watching while it runs.

Films and episodes you copy in later show up by themselves. [Libraries and file names](libraries.md) has when, and how
to name things so they're found.

## Where things are kept

Everything StroopwafelCast keeps (database, settings, artwork, caches, logs) lives in `./config`, next to
`compose.yaml`. Back up that folder and you have everything; your media folders are never changed.

## Optional settings

Most people need none of these. They go in an `environment:` list in the service in `compose.yaml`:

```yaml
services:
  stroopwafelcast:
    image: ghcr.io/stroopwafelcast/stroopwafelcast:latest
    environment:
      - PUID=1001
      - PGID=1001
```

- `PUID` and `PGID`: the user and group StroopwafelCast runs as, 1000 (the first user on most Linux systems) unless
  you set them. `./config` belongs to that user, and your media must be readable by it. `id` shows your numbers.
- `TZ`: the time zone, such as `Europe/Amsterdam`, for recordings' file names and the logs. Without it,
  StroopwafelCast uses the time zone of the browser you created your account in.
- `StroopwafelCast__Tmdb__ApiKey`: your own TMDB key. StroopwafelCast has one built in; if Administration ever says
  "TMDB rejected the API key", get your own free key at [themoviedb.org](https://www.themoviedb.org/settings/api).
- `StroopwafelCast__KnownProxies`: see [Away from home](away-from-home.md#a-reverse-proxy-with-https).
- `StroopwafelCast__HomeNetworks`: what counts as your network; see [What works only at home](away-from-home.md#what-works-only-at-home).

Run `docker compose up -d` again after a change.

## Logs

- Administration → System → **Logs**: read them as they're written. **Download** gives a day, or every day zipped:
  handy to send along with a question.
- `docker compose logs -f` in the folder with `compose.yaml`.
- Daily files in `./config/logs`.

## Next

- [Updating](updating.md): how to get a new version, and how to go back.
- [Video conversion](video-conversion.md): an NVIDIA graphics card makes converting films fast and light.
- [Away from home](away-from-home.md): StroopwafelCast isn't on the internet by itself.
- [TV and radio sticks](tv-and-radio-sticks.md): antenna TV, FM and DAB+.
