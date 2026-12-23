# TrueNAS SCALE

StroopwafelCast is in the app catalog of TrueNAS SCALE 24.10 or newer.

1. **Storage:** make sure that the user `apps` (568) can read your media datasets. StroopwafelCast runs as this user.
2. **Graphics (optional):** prepare the graphics card that converts video.
   - For NVIDIA, go to Apps → Configuration → Settings, select **Install NVIDIA Drivers** and save.
   - For Intel and AMD graphics, you do not need to install drivers.
   - Make sure that the card is not reserved for VMs (System → Advanced → Isolated GPU Devices).
3. **Install:** go to Apps → Discover Apps, search for **StroopwafelCast** and select **Install**. Change these settings:
   - **Media Storage:** set the type to **Host Path** and choose the dataset with your media. StroopwafelCast only reads
     it, and shows it as `/media`.
   - **GPU Configuration:** select your graphics card.
   - **CPUs:** the limit is 2. Without a graphics card, a higher limit makes video conversion faster.
4. Open `http://<truenas address>:8097` and create your account.

If you do not find the app, select **Refresh Catalog** in Discover Apps.

> [!WARNING]
> Keep **Host Network** off. With it, a part of the DAB+ radio is open to your whole network without a password.

## More media datasets

Add each one under **Additional Storage**, with the type **Host Path** and **Read Only** on. Use a **Mount Path** outside
`/media`, e.g. `/shows`. A path in `/media` does not work, because the app cannot write there.

## Recording TV

To record TV on another dataset (see [Recording TV](recording.md)), make a dataset that `apps` can write to. Add it under
**Additional Storage** with the **Mount Path** `/recordings`, and keep **Read Only** off.

## Which graphics it uses

Immediately after the start, the log of the app shows what converts video (Apps → stroopwafelcast → Logs):

- "Transcodes use NVENC on …" for NVIDIA.
- "Transcodes use VAAPI on …" for Intel or AMD.
- "Transcodes use the CPU" for the processor.

## Updating

TrueNAS shows when there is an update (Apps → stroopwafelcast → **Update**). A new version of StroopwafelCast can come to
the catalog some days after its release.

## With YAML instead

An app that you installed with YAML continues to work. Use YAML to add options that the catalog does not have.

1. Make a dataset for the data of StroopwafelCast, e.g. `/mnt/tank/apps/stroopwafelcast`.
2. Go to Apps → Discover Apps → ⋮ → **Install via YAML**. Use the name `stroopwafelcast`, and paste
   [`compose.yaml`](../../compose.yaml) with these changes:
   - Under `restart:`, add `environment:` with `- PUID=568` and `- PGID=568` (see
     [Optional settings](install.md#optional-settings)).
   - Use `/mnt/tank/apps/stroopwafelcast:/config` instead of `./config`.
   - Add your media datasets, e.g. `/mnt/tank/media/Movies:/media/movies:ro`.
   - To record TV on another dataset, add e.g. `/mnt/tank/recordings:/recordings`.
   - For NVIDIA, remove the `#` in front of the `deploy:` block.
   - For Intel or AMD graphics, remove the `#` in front of `devices:` and in front of the `/dev/dri` line.

If the NVIDIA drivers are installed but the log says "No NVIDIA encoder (…)", add `runtime: nvidia` to the service.
