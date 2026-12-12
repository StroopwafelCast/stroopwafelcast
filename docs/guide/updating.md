# Updating

A new version is one command away, and the database is backed up before anything changes, so you can always go back.
In the folder with `compose.yaml`:

```sh
docker compose pull && docker compose up -d
```

The version you run is on the About page (your name in the top bar → **About**). What's new in each version is in the
[releases](https://github.com/StroopwafelCast/stroopwafelcast/releases).

## Backups and going back

Before an update changes the database, StroopwafelCast copies it to `./config/backups/` (the last three are kept).
To go back to the version you had:

1. `docker compose down`
2. Put the copy back as `./config/stroopwafelcast.db`.
3. In `compose.yaml`, set the version you had on the `image:` line, for example
   `image: ghcr.io/stroopwafelcast/stroopwafelcast:0.9.3`, and `docker compose up -d`.

Change the line back to `:latest` to get updates again.
