# Install

StroopwafelCast is a self-hosted media server: your films and series with posters and descriptions, your music, and
live TV and radio if you want them, played in the browser on a computer, a phone or a TV. It runs as one Docker
container.

## What you need

- A computer that stays on (a PC, mini PC or x86 NAS) with **Docker** and **Docker Compose**. Linux works best;
  Docker Desktop on Windows or a Mac works too, without the TV and radio sticks.
- Your media in folders. StroopwafelCast only reads them: it never writes next to your files.
- An x86-64 (Intel/AMD) processor. ARM (Raspberry Pi, Apple Silicon) isn't supported yet.

On a TrueNAS SCALE system, follow [TrueNAS SCALE](truenas.md) instead.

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
   and set `PUID`/`PGID` to your user (`id` shows them, usually 1000). `TZ` is your time zone, for the TV guide and
   recordings.
3. In that folder: `docker compose up -d`
4. Open `http://<that computer's address>:8097` and create your account: the first one is the administrator.
5. Add libraries with the folders as StroopwafelCast sees them: `/media/films` (Movies), `/media/series` (TV shows)
   and `/media/music` (Music). **Browse** next to the folder field shows what's there.

## The first scan

The first scan reads every file and fetches posters and descriptions from TMDB; a few hundred films take a few minutes.
You can start watching while it runs. Seek bar thumbnails and intro detection are made afterwards, in the background,
and wait while someone is watching.

After that, films and episodes you copy into those folders show up by themselves a few seconds after the copy has
finished. If the folders are a network share mounted on that computer, they show up at the next scan instead: every
6 hours, or **Scan now** in Administration → Libraries. [Libraries and file names](libraries.md) has how to name
things so they're found.

## Where things are kept

Everything StroopwafelCast keeps (database, settings, artwork, caches, logs) lives in `./config`, next to
`compose.yaml`. Back up that folder and you have everything; your media folders are never changed.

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
