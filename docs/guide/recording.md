# Recording TV

To record a programme from the guide, click it (or right-click it) → **Record**. **Record series** records every episode
of a show one time. The ● button in the live player records the current programme. You can record tuner channels and
playlist channels.

- **Live TV → Recordings** shows the current recordings, the planned recordings, the series that you record, and the
  completed recordings. The page groups them by title.
- Recordings play like movies. Each person has their own resume point and played state.
- All people share one recorder, so everyone sees every recording. Only the person who planned a recording, or an
  administrator, can cancel, stop or delete it.
- Sometimes all tuners, or all connections that a provider allows, are in use. A recording that starts then takes one
  from a person who watches. In Administration → **Live TV** → **Recording**, you can make the recording wait for a free one instead.

## Settings

Administration → **Live TV** → **Recording** has these settings:

- **Recordings folder:** the folder for the recordings. The default is `./config/recordings`, next to the database.
- **Start early / end late:** extra time, so that the recording is complete if a programme starts or ends late.
- **Keep free (GB):** stops recordings before the disk is full.
- **Recording format:** **Encoded to H.264 (mp4)** plays on all devices, also on iPhones. **Original broadcast** keeps all
  picture, sound and subtitle streams of the broadcast, without conversion.

## A disk of its own

One hour of TV uses 1–4 GB. If the system disk is small, use a separate disk for the recordings:

1. Make the folder on the host: `mkdir /mnt/big/recordings`. Make sure that your user (the `PUID`) owns it. If the folder
   does not exist, Docker creates it as root, and StroopwafelCast cannot write to it.
2. In `compose.yaml`, add a line under `volumes:` with that folder. Do not add `:ro`:
   ```yaml
   - /mnt/big/recordings:/recordings
   ```
3. Run `docker compose up -d`.
4. In Administration → Live TV → Recording, set **Recordings folder** to `/recordings`.

Recordings from before the change stay in the old folder, and you can still play them. The recordings folder must not be a
library folder or contain one. On TrueNAS, see [TrueNAS SCALE](truenas.md).
