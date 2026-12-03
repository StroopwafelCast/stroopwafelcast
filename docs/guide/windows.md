# Windows

StroopwafelCast installs on Windows 10 or 11 (64-bit) or Windows Server 2019 and later, and runs there as a service:
it starts with the computer, before anyone signs in.

## Install

1. Download `StroopwafelCast-<version>-win-x64-setup.exe` from the
   [latest release](https://github.com/StroopwafelCast/stroopwafelcast/releases/latest) and run it. Windows may say
   "Windows protected your PC" because the installer isn't signed: choose **More info** → **Run anyway**.
2. When it's done it opens `http://localhost:8097`. Create your account and add libraries with your folders as Windows
   writes them, for example `D:\Films`, or use **Browse**.
3. From other devices: `http://<this computer's name or address>:8097`. The installer lets StroopwafelCast through
   the Windows firewall on private and domain networks. If Windows calls your network **Public**, other devices can't
   reach it: in Settings → Network & internet, set the network to **Private**.

## Folders on a NAS

Use the share's address, `\\nas\films`, not a drive letter: letters you mapped belong to your own sign-in, and the
service doesn't see them.

The service runs as the computer's system account, so a share that wants a user name and password needs the service
to run as you: in **Services** (Win+R, `services.msc`), StroopwafelCast → Properties → **Log On** → **This account**,
your account and password, then restart the service. That account also needs the data folder: in an administrator's
terminal, `icacls "C:\ProgramData\StroopwafelCast" /grant "%USERNAME%:(OI)(CI)F"`.

## Where things are kept

- **Its data** (database, artwork, logs, backups) is in `C:\ProgramData\StroopwafelCast`, which only administrators can
  open. The program is in `C:\Program Files\StroopwafelCast`.
- **Settings** are in `C:\ProgramData\StroopwafelCast\settings.json`, with the common ones as examples (another port,
  your own TMDB key, video conversion): remove the `//` in front of a line, save, and restart StroopwafelCast in
  Services. Other settings have the same names as in the Docker version's [optional settings](install.md#optional-settings),
  nested: `StroopwafelCast__Tmdb__ApiKey` is `"StroopwafelCast": { "Tmdb": { "ApiKey": "…" } }`.
- **Logs:** Administration → System → **Logs**, or `C:\ProgramData\StroopwafelCast\logs`.

## Video conversion

StroopwafelCast uses an NVIDIA card when there is one (only its usual driver is needed), else the processor. See
[Video conversion](video-conversion.md).

## Updating and uninstalling

- **Updating:** download the new installer and run it. It stops StroopwafelCast, keeps your data and settings, and
  starts it again; the database is backed up to `C:\ProgramData\StroopwafelCast\backups` first.
- **Uninstalling** (Settings → Apps) asks whether to delete the data too. The answer is no unless you choose yes.

## What Windows doesn't do

- **TV tuner sticks and RTL-SDR radio sticks** need StroopwafelCast in Docker on Linux. Internet TV and radio work.
- A Docker install can't be moved to Windows as it is: its database names folders as the container sees them
  (`/media/films`).
