# Windows

StroopwafelCast runs on Windows 10 or 11 (64-bit) and on Windows Server 2019 and later. It runs as a service, so it
starts with the computer, before a person signs in.

## Install

1. Download `StroopwafelCast-<version>-win-x64-setup.exe` from the
   [latest release](https://github.com/StroopwafelCast/stroopwafelcast/releases/latest) and run it. The installer is not
   signed, so Windows can say "Windows protected your PC". If it does, choose **More info** → **Run anyway**.
2. After the installation, the installer opens `http://localhost:8097`. A wizard helps you to create your account
   and to add your media. Write your folders as Windows does, for example `D:\Movies`, or use **Browse**.
3. On other devices, open `http://<this computer's name or address>:8097`.

The installer opens the Windows firewall for StroopwafelCast on private and domain networks. If Windows calls your
network **Public**, other devices cannot connect. In Settings → Network & internet, set the network to **Private**.

## Folders on a NAS

Use the address of the share, `\\nas\movies`, not a drive letter. Mapped drive letters belong to your own sign-in, so the
service does not see them.

The service runs as the system account of the computer. If a share needs a user name and password, the service must run
as you:

1. In **Services** (Win+R, `services.msc`), go to StroopwafelCast → Properties → **Log On** → **This account**.
2. Enter your account and password.
3. Give that account access to the data folder. Run this command in a terminal as administrator:
   `icacls "C:\ProgramData\StroopwafelCast" /grant "%USERNAME%:(OI)(CI)F"`.
4. Restart the service.

## Where things are kept

- **Data:** the database, artwork, logs and backups are in `C:\ProgramData\StroopwafelCast`. Only administrators can
  open this folder.
- **Program:** the program is in `C:\Program Files\StroopwafelCast`.
- **Settings:** the settings are in `C:\ProgramData\StroopwafelCast\settings.json`. The file has examples of the common
  settings (another port, video conversion). To use one, remove the `//` in front of the line and save the file. Then
  restart StroopwafelCast in Services.
- **Other settings:** these have the same names as the [optional settings](install.md#optional-settings) of the Docker
  version, but nested. For example, `StroopwafelCast__Transcoding__Hardware` is
  `"StroopwafelCast": { "Transcoding": { "Hardware": "…" } }`.
- **Logs:** go to Administration → System → **Logs**, or open `C:\ProgramData\StroopwafelCast\logs`.

## Video conversion

If the computer has an NVIDIA card, StroopwafelCast uses it. The card needs only its usual driver. Without an NVIDIA
card, StroopwafelCast uses the processor. See [Video conversion](video-conversion.md).

## Updating and uninstalling

- **Updating:** download the new installer and run it. The installer stops StroopwafelCast and backs up the database to
  `C:\ProgramData\StroopwafelCast\backups`. It keeps your data and settings, and starts StroopwafelCast again.
- **Uninstalling:** go to Settings → Apps. The uninstaller asks if you also want to delete the data. The default answer
  is no.

## What Windows doesn't do

- **TV tuner sticks and RTL-SDR radio sticks** need StroopwafelCast in Docker on Linux. Internet TV and radio work on
  Windows.
- You cannot move a Docker installation to Windows. The Docker database contains the folder names of the container
  (`/media/movies`).
