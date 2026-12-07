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

## Settings that moved

- **Your own TMDB key** is set in Administration → **Metadata fetching** now. `StroopwafelCast__Tmdb__ApiKey` is no
  longer read: enter the key there and remove the line from `compose.yaml` (the log warns while it's still there).

## The old image name

The image used to be `ghcr.io/ljfloor/stroopwafelcast`. That name gets no more updates: change the `image:` line to
`ghcr.io/stroopwafelcast/stroopwafelcast:latest`, then update as above.

## Coming from NetNietFlix (0.8 or older)

StroopwafelCast 0.9 is the new name of NetNietFlix. Your accounts, passwords, settings and history carry over.

1. Stop the old one first: `docker compose down` (TrueNAS: stop the app).
2. Keep `/config` where it is: the same `./config` folder or dataset.
3. Change the image to `ghcr.io/stroopwafelcast/stroopwafelcast:latest` (the new `compose.yaml` also renames the
   service; a TrueNAS app can keep its name) and start it.

> [!IMPORTANT]
> Run 0.9 at least once before any 1.0 release: 1.0 no longer reads the old names. Rename any `.marqueeignore` file in
> your media folders to `.stroopwafelcastignore`, and any `Marquee__` environment variable to `StroopwafelCast__`.

To go back to 0.8: stop it, copy `config/backups/pre-stroopwafelcast/database.db` to `config/marquee.db`, and run the
old image. Without that copy the old version starts empty and asks to set up again.
