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
4. Go to Administration → **Live TV** → **Add** → **TV tuner**, choose the stick, and select **Add and scan**. The
   channels appear in a list while the scan runs. Keep the window open.
5. Select the channels that you want, or **Select all**. Then select **Add**.

To look for new channels later, select the round arrow next to the tuner. A new scan keeps the channels that you have.

The guide comes from the broadcast. A stick with two tuners
can show two multiplexes at the same time. All people who watch channels of one multiplex share a tuner.

## An RTL-SDR stick (FM and DAB+)

These are the low-cost, generic radio sticks (RTL2832U).

1. Install the `rtl-sdr` package on the host for its udev rules (Debian/Ubuntu: `apt install rtl-sdr`). If the stick is
   already connected, disconnect it and connect it again. The rules only apply to a stick that you connect after this.
2. In `compose.yaml`, remove the `#` in front of the `/dev/bus/usb` line under `volumes:`. Also remove it in front of the
   `device_cgroup_rules:` lines.
3. Run `docker compose up -d`. StroopwafelCast also finds a stick that you connect later.
4. Go to Administration → **Radio** → **Add** → **RTL-SDR stick**. Choose the stick, the bands and your antenna.
5. Place the antenna as the drawing shows. Move it until the signal is as strong as possible.
6. Select **Scan for stations**. The stations appear in a list while the scan runs. Keep the window open.
7. Select the stations that you want, or **Select all**. Then select **Add**.

The list has only the stations that come in well. A line under it says how many stations are too weak. To get them, select
**Adjust antenna**, move the antenna and scan again.

> [!TIP]
> Connect the stick to a USB 2 port, which is usually black. A USB 3 port, which is often blue, can weaken the signal a lot,
> most of all for FM. If your computer only has USB 3 ports, try a USB extension cable.

> [!TIP]
> Look at the cable too. Let it leave the antenna sideways, and only then go down. A cable that hangs next to an upright
> antenna can weaken the signal so much that DAB+ stops.

If you move the antenna later, select the antenna icon next to the tuner. You see the signal again, and a new scan
finds the stations. Nobody can listen to the stick during this time. A new scan keeps the stations that you have.

While a channel or station of a stick plays, bars next to its name show the signal. Turn the antenna to get more bars.

### A stick on another device

The best place for the antenna is often not near the server. You can connect the stick to another device, for example a
Raspberry Pi near a window. That device then sends the signal through your network.

1. Install the `rtl-sdr` package on that device (Debian/Ubuntu: `apt install rtl-sdr`).
2. Connect the stick to that device, and run `rtl_tcp -a 0.0.0.0`. Keep it running.
3. Go to Administration → **Radio** → **Add** → **RTL-TCP server**, and enter the IP address of that device.

Use a network cable. The device sends approximately 33 Mbit/s while a person listens, and Wi-Fi is often not stable
enough. A scan takes longer than with a stick in the server.

> [!WARNING]
> `rtl_tcp` has no password. Use it only in your home network, and do not open its port to the internet.

### Sharing the stick

StroopwafelCast opens a stick only while a person uses it. Other programs can use the stick at all other times.
StroopwafelCast never uses an RTL-SDR stick as a TV tuner.

A radio stick can also stay on, so that the first station starts sooner. Go to **Administration → Radio**, edit the tuner
and turn on **Always on**. Other programs cannot use the stick then. A stick on another device sends approximately
33 Mbit/s all the time.
