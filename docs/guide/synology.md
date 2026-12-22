# Synology

StroopwafelCast runs in Container Manager on a Synology NAS with DSM 7.2 or newer. The NAS must have an Intel or AMD
processor.

1. **Container Manager:** install it from Package Center.
2. **Folders:** in File Station, open the shared folder `docker`. Make the folder `stroopwafelcast`, and make the folder
   `config` in it. Container Manager does not make them, and the container does not start without them.
3. **Project:** in Container Manager, go to Project → **Create**. Use the name `stroopwafelcast`, choose the folder
   `docker/stroopwafelcast`, and paste this with your own media folders:

   ```yaml
   services:
     stroopwafelcast:
       image: ghcr.io/stroopwafelcast/stroopwafelcast:latest
       container_name: stroopwafelcast
       restart: unless-stopped
       ports:
         - "8097:8097"
       environment:
         - PUID=1026
         - PGID=101
       volumes:
         - ./config:/config
         - /volume1/video/Movies:/media/movies:ro
         - /volume1/video/Shows:/media/shows:ro
   ```

   You do not need a web portal.
4. Open `http://<address of the NAS>:8097` and create your account.

## User and group

StroopwafelCast runs as the user `PUID` and the group `PGID`. On most Synology systems, 1026 is the first user and 101
is the group `administrators`. This group can usually write to the `docker` folder. The group `users` (100) often cannot.

To see your numbers, turn on SSH in Control Panel → Terminal & SNMP, sign in and run `id`. Then turn SSH off again.

If the container stops and starts again and again, look at its log. If the log says that access to `/config` is denied,
the user or the group cannot write to the `config` folder:

1. Go to Control Panel → Shared Folder → `docker` → Edit → **Permissions**.
2. Look at **Local users** and **Local groups**. Find who has Read/Write access.
3. Use the numbers of that user or group in the project, and build it again (Action → **Build**).

## Intel graphics

Many models with an Intel processor have graphics that convert video. Add these lines to the service, and build the
project again:

```yaml
    devices:
      - /dev/dri:/dev/dri
```

Immediately after the start, the log shows "Transcodes use VAAPI on Intel graphics (…)".

If the container does not start, remove these lines. Some models have no graphics driver, and then the processor converts
the video.
