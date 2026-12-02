# Recording TV

Record a programme from the guide: click it (or right-click it) → **Record**. **Record series** records every episode
of a show, each once. The live player's ● button records what's on. Recordings work for tuner channels and playlist
channels alike.

- **Live TV → Recordings** lists what's recording now, what's coming, the series you record, and what's recorded,
  grouped by title.
- Recordings play like films, with a resume point and played state per person.
- It's one recorder for the house: everyone sees every recording. Whoever scheduled one, or an administrator, cancels,
  stops or deletes it.
- When every tuner (or every connection a provider allows) is busy, a recording that starts takes one from someone
  watching. In Administration → **Recorder** you can have it wait for a free one instead.

## Settings

Administration → **Recorder**:

- **Recordings folder:** where recordings go. Without one, they go in `./config/recordings`, next to the database.
- **Start early / end late:** 1 and 5 minutes, so a programme that starts or runs late isn't cut off.
- **Keep free (GB):** stops recordings before the disk is full (10 GB).
- **Recording format:** **Encoded to H.264 (mp4)** plays everywhere, iPhones included. **Original broadcast** keeps
  every picture, sound and subtitle stream as it was sent, unconverted.

## A disk of its own

An hour of TV takes 1–4 GB, so on a small system disk give recordings a disk of their own:

1. Make the folder on the host, owned by your user (the `PUID`): `mkdir /mnt/big/recordings`. Docker would create a
   missing one itself, but owned by root, and StroopwafelCast couldn't write in it.
2. In `compose.yaml`, add a line under `volumes:` with that folder (no `:ro`):
   ```yaml
   - /mnt/big/recordings:/recordings
   ```
3. `docker compose up -d`, then Administration → Recorder → **Recordings folder**: `/recordings`.

Recordings made before the change stay where they are and keep playing. The folder can't be one of your library
folders or contain one. On TrueNAS, see [TrueNAS SCALE](truenas.md).
