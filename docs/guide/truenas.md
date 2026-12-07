# TrueNAS SCALE

StroopwafelCast runs as a custom app on TrueNAS SCALE 24.10 or newer, where apps are Docker.

1. **Storage:** make a dataset for StroopwafelCast's own data, e.g. `/mnt/tank/apps/stroopwafelcast`. Your media
   datasets only need to be readable by the user StroopwafelCast runs as (TrueNAS apps use `apps`, 568).
2. **Graphics (optional):** for NVIDIA, Apps → Configuration → Settings → tick **Install NVIDIA Drivers** and save. Make sure the
   card isn't reserved for VMs (System → Advanced → Isolated GPU Devices). Intel and AMD graphics need no drivers
   installed, but mustn't be reserved for VMs either.
3. **Install:** Apps → Discover Apps → ⋮ → **Install via YAML**, name it `stroopwafelcast`, and paste
   [`compose.yaml`](../../compose.yaml) with these changes:
   - under `restart:`, add `environment:` with `- PUID=568` and `- PGID=568` (see
     [Optional settings](install.md#optional-settings));
   - `/mnt/tank/apps/stroopwafelcast:/config` instead of `./config`, and your media datasets, e.g.
     `/mnt/tank/media/Films:/media/films:ro`;
   - to record TV on another dataset (see [Recording TV](recording.md)), make one that `apps` may write in, e.g.
     `/mnt/tank/recordings`, and add `/mnt/tank/recordings:/recordings`;
   - for NVIDIA, remove the `#` in front of the `deploy:` block; for Intel or AMD graphics, remove the `#` in front of
     `devices:` and in front of the `/dev/dri` line.
4. Open `http://<truenas address>:8097` and create your account.

The app's log (Apps → stroopwafelcast → Logs) says right after starting what converts video: "Transcodes use NVENC
on …" for NVIDIA, "Transcodes use VAAPI on …" for Intel or AMD, or "Transcodes use the CPU". If it says "No NVIDIA
encoder (…)" with the NVIDIA drivers installed, add `runtime: nvidia` to the service.
