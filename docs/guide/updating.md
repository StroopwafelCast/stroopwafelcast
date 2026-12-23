# Updating

One command installs a new version. StroopwafelCast backs up the database before an update changes it, so you can
always go back. Run this command in the folder with `compose.yaml`:

```sh
docker compose pull && docker compose up -d
```

On [Windows](windows.md#updating-and-uninstalling) and with the package for
[Synology](synology.md#updating-and-uninstalling), download the new version and install it. On [TrueNAS](truenas.md#updating),
update the app in **Apps**.

The About page shows the version that you run (your name in the top bar → **About**). The
[releases](https://github.com/StroopwafelCast/stroopwafelcast/releases) show what is new in each version.

## Backups and going back

Before an update changes the database, StroopwafelCast copies it to `./config/backups/`. It keeps the last three
copies. To go back to your earlier version:

1. Run `docker compose down`.
2. In `./config`, move `stroopwafelcast.db` to another folder. Move `stroopwafelcast.db-wal` and `stroopwafelcast.db-shm`
   too, if they exist. They belong to the newer database and can damage the copy.
3. Put the copy back as `./config/stroopwafelcast.db`.
4. In `compose.yaml`, set the earlier version on the `image:` line, for example
   `image: ghcr.io/stroopwafelcast/stroopwafelcast:0.9.3`.
5. Run `docker compose up -d`.

The copy does not have what changed after the update, for example new users and what people watched.

If you install an earlier version and do not put a copy back, StroopwafelCast does not start and does not change the
database. The log (`docker compose logs`) then shows which copy you can use.

To get updates again, change the line back to `:latest`.
