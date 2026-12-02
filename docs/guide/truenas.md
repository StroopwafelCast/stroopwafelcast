# TrueNAS SCALE

StroopwafelCast runs as a custom app on TrueNAS SCALE 24.10 or newer, where apps are Docker.

1. **Storage:** make a dataset for StroopwafelCast's own data, e.g. `/mnt/tank/apps/stroopwafelcast`. Your media
   datasets only need to be readable by the user StroopwafelCast runs as (TrueNAS apps use `apps`, 568).
2. **NVIDIA (optional):** Apps → Configuration → Settings → tick **Install NVIDIA Drivers** and save. Make sure the
   card isn't reserved for VMs (System → Advanced → Isolated GPU Devices). In the TrueNAS shell, `nvidia-smi -L` shows
   the card's UUID (`GPU-…`).
3. **Install:** Apps → Discover Apps → ⋮ → **Install via YAML**, name it `stroopwafelcast`, and paste
   [`compose.yaml`](../../compose.yaml) with these changes:
   - `PUID=568` and `PGID=568`;
   - `/mnt/tank/apps/stroopwafelcast:/config` instead of `./config`, and your media datasets, e.g.
     `/mnt/tank/media/Films:/media/films:ro`;
   - to record TV on another dataset (see [Recording TV](recording.md)), make one that `apps` may write in, e.g.
     `/mnt/tank/recordings`, and add `/mnt/tank/recordings:/recordings`;
   - for NVIDIA, the `deploy:` block with your card's UUID, plus the same UUID in the environment:
     ```yaml
     deploy:
       resources:
         reservations:
           devices:
             - driver: nvidia
               device_ids: ["GPU-xxxxxxxx-xxxx-xxxx-xxxx-xxxxxxxxxxxx"]
               capabilities: [gpu, video, compute, utility]
     ```
     and under `environment:` `- NVIDIA_VISIBLE_DEVICES=GPU-xxxxxxxx-xxxx-xxxx-xxxx-xxxxxxxxxxxx`.
4. Open `http://<truenas address>:8097` and create your account.

The app's log (Apps → stroopwafelcast → Logs) says right after starting whether the card works: "Transcodes use NVENC
on …", or "No NVIDIA encoder (…)". If it says the latter with the drivers installed, add `runtime: nvidia` to the
service.
