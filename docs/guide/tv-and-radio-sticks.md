# TV and radio sticks

For antenna or cable TV and FM/DAB+ radio, you need a USB stick on the server that runs StroopwafelCast. You do not need a
stick for internet TV and radio. See [Live TV](live-tv.md) and [Radio](radio.md). Sticks work on Linux. They do not work
with Docker Desktop on Windows or a Mac.

## A TV tuner stick (DVB-T/T2/C)

An example is a Hauppauge WinTV stick. StroopwafelCast supports only free-to-air channels. Encrypted channels need a
card, and StroopwafelCast does not support them.

1. Install the firmware of the stick on the host computer (`/lib/firmware`). Many sticks need firmware. The
   `linux-firmware` package of your distribution usually has it. If not, look on the website of the manufacturer.
2. In `compose.yaml`, remove the `#` in front of `devices:` and in front of the `/dev/dvb` line.
3. Run `docker compose up -d`.
4. Go to Administration → **Live TV** → **Add** → **TV tuner**, choose the stick, and select **Scan**.

The scan finds the available channels with their numbers. The guide comes from the broadcast. A stick with two tuners
can show two multiplexes at the same time. All people who watch channels of one multiplex share a tuner.

## An RTL-SDR stick (FM and DAB+)

These are the low-cost, generic radio sticks (RTL2832U).

1. Install the `rtl-sdr` package on the host for its udev rules (Debian/Ubuntu: `apt install rtl-sdr`).
2. In `compose.yaml`, remove the `#` in front of the `/dev/bus/usb` line under `volumes:`. Also remove it in front of the
   `device_cgroup_rules:` lines.
3. Run `docker compose up -d`. StroopwafelCast also finds a stick that you connect later.
4. Go to Administration → **Radio** → **Add** → **Radio tuner**, choose the stick, and select **Scan**.

While a channel or station of a stick plays, bars next to its name show the signal. Turn the antenna to get more bars.

StroopwafelCast opens a stick only while a person uses it. Other programs can use the stick at all other times.
StroopwafelCast never uses an RTL-SDR stick as a TV tuner.

> [!NOTE]
> In `compose.yaml`, use the normal (bridge) network, not `network_mode: host`. The DAB+ decoder has a small web server
> that must stay in the container.
