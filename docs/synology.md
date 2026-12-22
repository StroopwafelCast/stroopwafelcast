# Synology package

- **What** (the user's choice, 2026-12-22): an `.spk` for Package Center that runs StroopwafelCast without Docker, next to the image. x86-64 and DSM 7.2 or later. People install it by hand from the release. A package source of our own, or SynoCommunity, can follow when it is stable.
- **It is built in Docker, not with Synology's toolkit** (`synology/Dockerfile`): an `.spk` is a tar with `INFO`, `package.tgz`, `scripts/`, `conf/` and icons. `synology/pack.sh` puts it together.
- **glibc is the limit.** DSM 7.2 has glibc 2.36 (7.1 has 2.26). Thus the package stage is Debian 12, which has the same version, and jellyfin-ffmpeg is its Debian 12 `.deb`. A library from a newer system does not load on DSM.
- **What is in it** (`/var/packages/stroopwafelcast/target`):
  - `app/`: the self-contained publish with the web app in `wwwroot`
  - `ffmpeg/`: jellyfin-ffmpeg's folder, with its Intel and AMD drivers and vainfo
  - `lib/`: every other library that these need, from `ldd`, without glibc's own. ICU and OpenSSL are added by name, because .NET loads them while it runs, and stops without them.
  - `ui/`: the shortcut in DSM's menu, its icons (from `synology/icon.png`, drawn by `scripts/render-logo.mjs`) and the ports for DSM's firewall list
- **Licenses:** `app/third-party-programs` has the notices of .NET, jellyfin-ffmpeg and each library in `lib/`, with Debian's common licenses and dpkg's status for the versions. `ThirdPartyNotices` lists every folder there (`EveryProgram`). See [open-source licenses](third-party-licenses.md).
- **The version** is `<number>-<build>`, because DSM takes only numbers: `0.1.0-dev.5` is `0.1.0-<run>`. The build is the workflow's run number, so it always goes up.
- **It runs as its own user** `stroopwafelcast` (`conf/privilege`). DSM 7 does not let a package from others run as root. This user cannot see any shared folder until an administrator gives it access (**System internal user**), which the installation wizard says.
- **`conf/resource`:** `video-driver` gives access to `/dev/dri`. Synology's guide does not name it, but SynoCommunity's packages use it. `port-config` adds the ports to the list in DSM's firewall. It does not open them.
- **`start-stop-status`** sets the folders and `LD_LIBRARY_PATH`, starts the app and keeps its PID. Stop waits up to 50 s, because the app can take 45 s to stop (`ShutdownTimeout`, for a recording). The data is in `/var/packages/stroopwafelcast/var/data`, which DSM keeps after an upgrade and after an uninstall. `var/output.log` has the reason when the app does not start.
- **TV and radio sticks are off:** a package cannot use USB devices without root.
- **Port 8097** is also the port of the Docker version, so only one of them can run.
- **CI** (`.github/workflows/synology.yml`): version tags, pull requests into `main` and manual runs. `synology/smoke.sh` unpacks the package in a bare Debian 12, runs DSM's scripts as a user that is not root, and checks the server, ffmpeg, the drivers' libraries, stop, and a start after a power cut. A tag adds the package to the release.
- **Not tested by CI:** DSM itself. Try these on a NAS: the installation, an upgrade, access to the media, the graphics and the firewall.
