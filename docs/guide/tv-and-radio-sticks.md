# TV and radio sticks

Antenna or cable TV and FM/DAB+ radio need a USB stick on the server running StroopwafelCast. Internet TV and radio
need nothing: see [Live TV](live-tv.md) and [Radio](radio.md). Sticks work on Linux, not with Docker Desktop on
Windows or a Mac.

## A TV tuner stick (DVB-T/T2/C)

For example a Hauppauge WinTV. Free-to-air channels only: encrypted channels need a card and aren't supported.

1. Install the stick's firmware on the host computer (`/lib/firmware`). Many need one; your distribution's
   `linux-firmware` package usually has it, or the maker's site.
2. In `compose.yaml`, remove the `#` in front of `devices:` and in front of the `/dev/dvb` line, and `docker compose up -d`.
3. Administration → **Live TV** → **Add** → **TV tuner**, pick the stick, and **Scan**.

The scan finds the channels on the air, with their numbers, and the guide comes from the broadcast itself. A stick with
two tuners shows two multiplexes at once; everyone watching channels of one multiplex shares a tuner.

## An RTL-SDR stick (FM and DAB+)

The cheap, generic radio sticks (RTL2832U).

1. Install the `rtl-sdr` package on the host (Debian/Ubuntu: `apt install rtl-sdr`) for its udev rules.
2. In `compose.yaml`, remove the `#` in front of the `/dev/bus/usb` line under `volumes:` and the
   `device_cgroup_rules:` lines, and `docker compose up -d`. A stick plugged in later is seen too.
3. Administration → **Radio** → **Add** → **Radio tuner**, pick the stick, and **Scan**.

While a stick's channel or station plays, bars next to its name show the signal: point the antenna for more bars.

StroopwafelCast only opens a stick while someone uses it, so other programs can use it the rest of the time. An
RTL-SDR stick is never used as a TV tuner.

> [!NOTE]
> Use the normal (bridge) network in `compose.yaml`, not `network_mode: host`: the DAB+ decoder inside has a small web
> server that should stay inside the container.
