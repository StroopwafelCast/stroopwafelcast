# TrueNAS SCALE

StroopwafelCast runs as a custom app on TrueNAS SCALE 24.10 or newer. Apps on these versions use Docker.

1. **Storage:** make a dataset for the data of StroopwafelCast, e.g. `/mnt/tank/apps/stroopwafelcast`. The user that
   StroopwafelCast runs as must be able to read your media datasets. TrueNAS apps use the user `apps` (568).
2. **Graphics (optional):** prepare the graphics card that converts video.
   - For NVIDIA, go to Apps → Configuration → Settings, select **Install NVIDIA Drivers** and save.
   - For Intel and AMD graphics, you do not need to install drivers.
   - Make sure that the card is not reserved for VMs (System → Advanced → Isolated GPU Devices).
3. **Install:** go to Apps → Discover Apps → ⋮ → **Install via YAML**. Use the name `stroopwafelcast`, and paste
   [`compose.yaml`](../../compose.yaml) with these changes:
   - Under `restart:`, add `environment:` with `- PUID=568` and `- PGID=568` (see
     [Optional settings](install.md#optional-settings)).
   - Use `/mnt/tank/apps/stroopwafelcast:/config` instead of `./config`.
   - Add your media datasets, e.g. `/mnt/tank/media/Movies:/media/movies:ro`.
   - To record TV on another dataset (see [Recording TV](recording.md)), make a dataset that `apps` can write to, e.g.
     `/mnt/tank/recordings`. Then add `/mnt/tank/recordings:/recordings`.
   - For NVIDIA, remove the `#` in front of the `deploy:` block.
   - For Intel or AMD graphics, remove the `#` in front of `devices:` and in front of the `/dev/dri` line.
4. Open `http://<truenas address>:8097` and create your account.

Immediately after the start, the log of the app shows what converts video (Apps → stroopwafelcast → Logs):

- "Transcodes use NVENC on …" for NVIDIA.
- "Transcodes use VAAPI on …" for Intel or AMD.
- "Transcodes use the CPU" for the processor.

If the NVIDIA drivers are installed but the log says "No NVIDIA encoder (…)", add `runtime: nvidia` to the service.
