# Updating

One command installs a new version. StroopwafelCast backs up the database before an update changes it, so you can
always go back. Run this command in the folder with `compose.yaml`:

```sh
docker compose pull && docker compose up -d
```

On [Windows](windows.md#updating-and-uninstalling) and with the package for
[Synology](synology.md#updating-and-uninstalling), download the new version and install it.

The About page shows the version that you run (your name in the top bar → **About**). The
[releases](https://github.com/StroopwafelCast/stroopwafelcast/releases) show what is new in each version.

## Backups and going back

Before an update changes the database, StroopwafelCast copies it to `./config/backups/`. It keeps the last three
copies. To go back to your earlier version:

1. Run `docker compose down`.
2. Put the copy back as `./config/stroopwafelcast.db`.
3. In `compose.yaml`, set the earlier version on the `image:` line, for example
   `image: ghcr.io/stroopwafelcast/stroopwafelcast:0.9.3`.
4. Run `docker compose up -d`.

To get updates again, change the line back to `:latest`.
