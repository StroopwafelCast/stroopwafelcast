# Installing StroopwafelCast

StroopwafelCast is a self-hosted media server: your films and series with posters and descriptions, played in the browser
(also on phones), plus live TV and radio if you want them. It runs as one Docker container, or as a service on Windows
(see [Windows](#windows)).

## What you need

- A computer that stays on (a PC, mini PC or x86 NAS) with **Docker** and **Docker Compose**. Linux works best;
  Docker Desktop on a Mac works too, without the hardware extras below. On Windows, use the [installer](#windows).
- Your media in folders. StroopwafelCast only reads them: it never writes next to your files.
- An x86-64 (Intel/AMD) processor. ARM (Raspberry Pi, Apple Silicon) isn't supported yet.

## Start

1. Make a folder, for example `~/stroopwafelcast`, and put `compose.yaml` in it.
2. In `compose.yaml`, uncomment the media lines and point them at your folders:
   ```yaml
   - /home/you/Videos/Films:/media/films:ro
   - /home/you/Videos/Series:/media/series:ro
   - /home/you/Music:/media/music:ro
   ```
   and set `PUID`/`PGID` to your user (`id` shows them, usually 1000).
3. In that folder: `docker compose up -d`
4. Open `http://<that computer's address>:8097`, create your account, and add libraries with the folders as
   StroopwafelCast sees them: `/media/films` (Movies), `/media/series` (TV shows) and `/media/music` (Music).

The first scan reads every file and fetches posters and descriptions from TMDB; a few hundred films take a few minutes.
After that, films and episodes you copy into those folders show up by themselves a few seconds after the copy has
finished (if the folders are a network share mounted on that computer, at the next scan: every 6 hours, or Scan now in
Administration).
Everything StroopwafelCast keeps (database, settings, artwork, caches) lives in `./config`.

## Windows

StroopwafelCast installs on Windows 10 or 11 (64-bit) or Windows Server 2019 and later, and runs there as a service:
it starts with the computer, before anyone signs in.

1. Download `StroopwafelCast-<version>-win-x64-setup.exe` from the
   [releases](https://github.com/StroopwafelCast/stroopwafelcast/releases) and run it. Windows may say "Windows protected
   your PC" because the installer isn't signed: choose **More info** → **Run anyway**.
2. When it's done it opens `http://localhost:8097`. Create your account and add libraries with your folders as Windows
   writes them, for example `D:\Films`, or use **Browse**.
3. From other devices: `http://<this computer's name or address>:8097`. The installer lets StroopwafelCast through
   the Windows firewall on private and domain networks. If Windows calls your network **Public**, other devices can't
   reach it: in Settings → Network & internet, set the network to **Private**.

- **Folders on a NAS:** use the share's address, `\\nas\films`, not a drive letter: letters you mapped belong to
  your own sign-in, and the service doesn't see them. The service runs as the computer's system account, so a share
  that wants a user name and password needs the service to run as you: in **Services** (Win+R, `services.msc`),
  StroopwafelCast → Properties → **Log On** → **This account**, your account and password, then restart the service.
  That account also needs the data folder: in an administrator's terminal,
  `icacls "C:\ProgramData\StroopwafelCast" /grant "%USERNAME%:(OI)(CI)F"`.
- **Its data** (database, artwork, logs, backups) is in `C:\ProgramData\StroopwafelCast`, which only administrators can
  open. The program is in `C:\Program Files\StroopwafelCast`.
- **Settings** are in `C:\ProgramData\StroopwafelCast\settings.json`, with the common ones as examples (another port,
  your own TMDB key, video conversion): remove the `//` in front of a line, save, and restart StroopwafelCast in
  Services. Other settings have the same names as in the Docker variables, nested: `StroopwafelCast__Tmdb__ApiKey` is
  `"StroopwafelCast": { "Tmdb": { "ApiKey": "…" } }`.
- **Video conversion** uses an NVIDIA card when there is one (only its usual driver is needed), else the processor, at
  most two at a time.
- **Updating:** download the new installer and run it. It stops StroopwafelCast, keeps your data and settings, and
  starts it again; the database is backed up to `C:\ProgramData\StroopwafelCast\backups` first, as on Docker.
- **Uninstalling** (Settings → Apps) asks whether to delete the data too. The answer is no unless you choose yes.
- **Not on Windows:** TV tuner sticks and RTL-SDR radio sticks. They need StroopwafelCast in Docker on Linux.
  Internet TV and radio work.
- **Logs:** Administration → System → Logs, or `C:\ProgramData\StroopwafelCast\logs`.
- A Docker install can't be moved to Windows as it is: its database names folders as the container sees them
  (`/media/films`).

## Coming from NetNietFlix (0.8 or older)

StroopwafelCast 0.9 is the new name of NetNietFlix. Your accounts, passwords, settings and history carry over.

1. Stop the old one first: `docker compose down` (TrueNAS: stop the app).
2. Keep `/config` where it is: the same `./config` folder or dataset.
3. Change the image to `ghcr.io/stroopwafelcast/stroopwafelcast:latest` (the new `compose.yaml` also renames the service; a
   TrueNAS app can keep its name) and start it.

Run 0.9 at least once before any 1.0 release: 1.0 no longer reads the old names. Rename any `.marqueeignore` file in
your media folders to `.stroopwafelcastignore`, and any `Marquee__` environment variable to `StroopwafelCast__`.

To go back to 0.8: stop it, copy `config/backups/pre-stroopwafelcast/database.db` to `config/marquee.db`, and run the old
image. Without that copy the old version starts empty and asks to set up again.

## Updating

```sh
docker compose pull && docker compose up -d
```

Before an update changes the database, StroopwafelCast copies it to `./config/backups/` (the last three are kept). To go
back: stop it, put the copy back as `./config/stroopwafelcast.db`, and run the previous version (for example `image: ghcr.io/stroopwafelcast/stroopwafelcast:0.9.4`).

The image used to be `ghcr.io/ljfloor/stroopwafelcast`. That name gets no more updates: change the `image:` line to
`ghcr.io/stroopwafelcast/stroopwafelcast:latest`, then update as above.

The version you run is on the About page (top right menu → About).

## Video conversion

Many films (HEVC, DTS/AC-3 sound, MKV) don't play in a browser as they are, so StroopwafelCast converts them while you
watch.
- **With an NVIDIA graphics card** that's fast and light: install the NVIDIA driver and the
  [NVIDIA Container Toolkit](https://docs.nvidia.com/datacenter/cloud-native/container-toolkit/latest/install-guide.html),
  then enable the `deploy:` block in `compose.yaml`.
- **Without one** the processor does it, at most two at a time. On a small NAS processor a 4K or HEVC film may not
  keep up. Intel and AMD graphics aren't used yet.

## TrueNAS SCALE

StroopwafelCast runs as a custom app (TrueNAS 24.10 or newer, where apps are Docker).

1. **Storage:** make a dataset for StroopwafelCast's own data, e.g. `/mnt/tank/apps/stroopwafelcast`. Your media datasets
   only need to be readable by the user StroopwafelCast runs as (TrueNAS apps use `apps`, 568).
2. **NVIDIA (optional):** Apps → Configuration → Settings → tick **Install NVIDIA Drivers** and save. Make sure the
   card isn't reserved for VMs (System → Advanced → Isolated GPU Devices). In the TrueNAS shell, `nvidia-smi -L` shows
   the card's UUID (`GPU-…`).
3. **Install:** Apps → Discover Apps → ⋮ → **Install via YAML**, name it `stroopwafelcast`, and paste `compose.yaml` with:
   - `PUID=568` and `PGID=568`;
   - `/mnt/tank/apps/stroopwafelcast:/config` instead of `./config`, and your media datasets, e.g.
     `/mnt/tank/media/Films:/media/films:ro`;
   - to record TV on another dataset (see Recording TV), make one that `apps` may write in, e.g.
     `/mnt/tank/recordings`, and add `/mnt/tank/recordings:/recordings`;
   - for NVIDIA, the `deploy:` block with your card's UUID, plus the same UUID in the environment:
     ```yaml
     deploy:
       resources:
         reservations:
           devices:
             - driver: nvidia
               device_ids: ["GPU-xxxxxxxx-xxxx-xxxx-xxxx-xxxxxxxxxxxx"]
               capabilities: [gpu, video, compute, utility]
     ```
     and under `environment:` `- NVIDIA_VISIBLE_DEVICES=GPU-xxxxxxxx-xxxx-xxxx-xxxx-xxxxxxxxxxxx`.
4. Open `http://<truenas address>:8097`.

The app's log (Apps → stroopwafelcast → Logs) says right after starting whether the card works: "Transcodes use NVENC on …",
or "No NVIDIA encoder (…)". If it says the latter with the drivers installed, add `runtime: nvidia` to the service.

## Live TV and radio (optional)

- **Internet TV and radio:** add an M3U playlist in Administration → Live TV or Radio. Nothing else is needed.
- **A TV tuner stick** (DVB-T/T2/C, such as a Hauppauge WinTV): its firmware must be installed on the host computer
  (`/lib/firmware`). Enable the `devices:` block in `compose.yaml`.
- **An RTL-SDR stick** for FM and DAB+: install the `rtl-sdr` package on the host (for its udev rules) and enable the
  RTL-SDR lines in `compose.yaml`.

Then add the stick in Administration → Live TV or Radio → Add → TV tuner / Radio tuner, and scan.

## Recording TV

Record a programme, or every episode of a show, from the guide (click a programme, or right-click it); Live TV →
Recordings lists what's recorded and what's coming, and recordings play like films. Administration → Recorder has the
settings.

Recordings go in `./config/recordings`, next to the database. An hour of TV takes 1–4 GB, so on a small
system disk give them a disk of their own:

1. Make the folder on the host, owned by your user (the `PUID`): `mkdir /mnt/big/recordings`. Docker would create a
   missing one itself, but owned by root, and StroopwafelCast couldn't write in it.
2. In `compose.yaml`, add a line under `volumes:` with that folder (no `:ro`):
   ```yaml
   - /mnt/big/recordings:/recordings
   ```
3. `docker compose up -d`, then Administration → Recorder → **Recordings folder**: `/recordings`.

Recordings made before the change stay where they are and keep playing. The folder can't be one of your library
folders or contain one. **Keep free** (10 GB) stops recordings before the disk is full.

## Music apps

Phone music apps that speak Subsonic play your Music library and your radio stations, with downloads for offline
listening, CarPlay and the lock screen: Amperfy (free), play:Sub or Substreamer on iPhone, Symfonium on Android.

1. In StroopwafelCast: your name in the top bar → **Music apps…** → **Make an app password**. It's a
   password of its own for apps; your account password never goes into one.
2. In the app, add a Subsonic server: the **Server** and **Username** shown there, and the app password.

Each person makes their own. **New password** stops the old one at once, **Turn off** stops apps signing in. An
administrator can turn music apps off for everyone under Administration → **Music**. An app's streaming quality
setting (for 4G) gets songs converted to that bitrate. Away from home the app needs the same address as the browser (a
reverse proxy passes `/rest` on like the rest; use HTTPS there). Radio stations play from links that name the address
the app used, so the proxy passes the `Host` header on, or sets `X-Forwarded-Host`.

## On an Xbox

Open the server's address in Microsoft Edge on the Xbox and sign in. To use the controller instead of the cursor,
hold the **≡** (Menu) button and choose **Use game controls** (hold it again to get the cursor back). The TV layout
fills the screen while game controls are on. StroopwafelCast
switches to its TV layout by itself: at once when the address is HTTPS, else at the first button you press with game
controls on (**TV layout** in your name's menu switches it too). The D-pad moves through what's on the page, **A**
selects, **B** goes back, **X** or a short press of **≡** opens an item's menu, **Y** searches (holding it skips an intro
while watching), clicking the **left stick** reaches the page's filters and sorting, **LB**/**RB** switch tabs
(chapters or channels while watching) and **LT**/**RT** jump a screenful. Clicking the left stick on Home (or pressing
↑ from a page's filters) reaches your name's menu. Pin the page to Home for next time. Another TV or box with a browser
gets the same layout through **TV layout** in your name's menu.

**No typing your password:** on the TV the sign-in page shows a code and a QR code. Scan it with your phone (or open
the address under it and type the code), sign in there if you aren't already, and choose **Sign in as …**: the TV is
signed in. On a computer or phone, **Sign in a TV…** in your name's menu does the same.

## Good to know

- **Not on the internet by itself.** To use StroopwafelCast away from home, put it behind a reverse proxy with HTTPS
  (Caddy, Nginx Proxy Manager, Traefik) or use a VPN such as Tailscale. Proxies on your own network are trusted for
  HTTPS and client addresses; `StroopwafelCast__KnownProxies` narrows that (a comma-separated list of addresses and networks).
- **TMDB:** StroopwafelCast has a TMDB key built in. If Administration ever says "TMDB rejected the API key", get your own
  free key at [themoviedb.org](https://www.themoviedb.org/settings/api) and set `StroopwafelCast__Tmdb__ApiKey` in
  `compose.yaml`. This product uses the TMDB API but is not endorsed or certified by TMDB.
- **Use the normal (bridge) network**, not `network_mode: host`: the DAB+ decoder inside has a small web server that
  should stay inside the container.
- **Logs:** Administration → System → Logs (Download gives a day or every day zipped, handy to send along with a
  question), `docker compose logs -f`, and daily files in `./config/logs`.
- **Music:** a Music library reads your songs' tags (MP3, FLAC, M4A, Ogg, Opus, WMA, …): artists, albums and
  songs, covers from the files themselves or a `cover.jpg`/`folder.jpg` next to them. Songs without tags are named from
  their file name (`Artist - Title.mp3`), and a folder of loose songs by different artists becomes an album of its own.
  Songs a browser can't play (WMA, or ALAC in Chrome) are converted once when first played.
- **DVDs with their menus:** put a DVD's `.iso` (or its `VIDEO_TS` folder) in the film's folder and Play opens the
  disc's own menu. The copy must be **decrypted** (made with `dvdbackup -M`, MakeMKV's backup or similar): an encrypted
  copy shows under Needs attention. Blu-rays aren't supported.

## Open-source parts

Music tags are read with [ATL.NET](https://github.com/Zeugma440/atldotnet) (MIT), part of StroopwafelCast itself.

Everything StroopwafelCast includes, with each license, is listed under About → Open-source licenses.

The Windows installer includes jellyfin-ffmpeg's portable Windows build, unchanged, with its notices in
`C:\Program Files\StroopwafelCast\third-party-programs`, and .NET, whose licenses are there too.

The image includes these programs, unchanged. Their licenses are in the container's `/usr/share/doc`
(`docker exec stroopwafelcast cat /usr/share/doc/jellyfin-ffmpeg/README`):
- [jellyfin-ffmpeg](https://github.com/jellyfin/jellyfin-ffmpeg) (GPL-3.0-or-later): the portable build; its version
  is in `scripts/get-ffmpeg.sh`, and its source, with every library built into it, is jellyfin-ffmpeg's tag for that
  version. One of those libraries is fdk-aac-stripped (AAC-LC only, under the Fraunhofer FDK AAC license), as in
  Fedora's own ffmpeg; StroopwafelCast doesn't use it.
- welle-cli from [welle.io](https://github.com/AlbrechtL/welle.io) 2.7 (GPL-2.0-or-later).
- [librtlsdr](https://gitea.osmocom.org/sdr/rtl-sdr) 2.0 (GPL-2.0-or-later).

The last two, and the system libraries, are Ubuntu 26.04 packages; their sources are in Ubuntu's archive
(`apt-get source welle.io rtl-sdr`).
