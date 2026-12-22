# Synology

StroopwafelCast runs on a Synology NAS with DSM 7.2 or newer. The NAS must have an Intel or AMD processor. Install the
package. It is easier than [Docker](#docker), and it uses the Intel graphics of the NAS without extra steps.

## Install

1. Download `StroopwafelCast-<version>-synology-x86_64.spk` from the
   [latest release](https://github.com/StroopwafelCast/stroopwafelcast/releases/latest).
2. In Package Center, choose **Manual Install** and select the file. DSM warns you, because the package does not come
   from Synology.
3. Choose the shared folder with your media. StroopwafelCast gets read-only access to it. If you do not have such a
   folder, keep `video (new)`. DSM then makes the shared folder `video`.
4. If the firewall of the NAS is on, DSM can ask you to allow the ports of StroopwafelCast. Allow them, or your other
   devices cannot connect.
5. Open StroopwafelCast from the menu of DSM, or go to `http://<address of the NAS>:8097`. A wizard helps you to create
   your account and to add your media.

> [!NOTE]
> The StroopwafelCast container also uses port 8097. If you have one, delete its project in Container Manager first. A
> stopped project keeps the port. The package starts empty: it does not take over the data of the container.

## More shared folders

StroopwafelCast sees only the shared folders that you give it. To add one:

1. Go to Control Panel → Shared Folder. Select the folder, then choose **Edit** → **Permissions**.
2. Change **Local users** to **System internal user**.
3. Select **Read only** for `stroopwafelcast`, and save.

> [!TIP]
> Use a shared folder with only media. `homes` also works, but it has the private files of every user.

## Updating and uninstalling

- **Updating:** download the new package and install it with **Manual Install**. Your data and settings stay.
- **Uninstalling:** use Package Center. DSM keeps the data, so a new installation continues where you stopped.
- **Data:** the database, artwork, logs and backups are in `/var/packages/stroopwafelcast/var/data`. File Station does
  not show this folder.

## What the package doesn't do

- **TV tuner sticks and RTL-SDR radio sticks** do not work with the package. Internet TV and radio do.

## Docker

You can also run StroopwafelCast in Container Manager.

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
4. If the firewall of the NAS is on, add the [firewall rules](#firewall-for-docker).
5. Open `http://<address of the NAS>:8097` and create your account.

### User and group

StroopwafelCast runs as the user `PUID` and the group `PGID`. On most Synology systems, 1026 is the first user and 101
is the group `administrators`. This group can usually write to the `docker` folder. The group `users` (100) often cannot.

To see your numbers, turn on SSH in Control Panel → Terminal & SNMP, sign in and run `id`. Then turn SSH off again.

If the container stops and starts again and again, look at its log. If the log says that access to `/config` is denied,
the user or the group cannot write to the `config` folder:

1. Go to Control Panel → Shared Folder → `docker` → Edit → **Permissions**.
2. Look at **Local users** and **Local groups**. Find who has Read/Write access.
3. Use the numbers of that user or group in the project, and build it again (Action → **Build**).

### Firewall for Docker

Do this only if the firewall of the NAS is on (Control Panel → Security → **Firewall**). Go to **Edit Rules** and add
two rules that allow access. Put them above a rule that denies everything, because the first rule that matches counts.

| Ports | Source IP | Why |
|---|---|---|
| 8097, TCP and UDP | Your home network, e.g. `192.168.1.0` with mask `255.255.255.0` | Your devices can open StroopwafelCast |
| All | `172.16.0.0` with mask `255.240.0.0` | StroopwafelCast can get movie information from the internet |

The second rule is for the network of Container Manager inside the NAS. It lets all your containers use the services of
the NAS. Without it, Administration → System → Status can show "TMDB unavailable".

Then restart the project.

### Intel graphics

Many models with an Intel processor have graphics that convert video. Add these lines to the service, and build the
project again:

```yaml
    devices:
      - /dev/dri:/dev/dri
```

Immediately after the start, the log shows "Transcodes use VAAPI on Intel graphics (…)".

If the container does not start, remove these lines. Some models have no graphics driver, and then the processor converts
the video.
