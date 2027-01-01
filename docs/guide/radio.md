# Radio

Radio plays internet stations. It also plays FM and DAB+ stations from an RTL-SDR stick on the server. Radio appears in
the sidebar when there is a station.

## Adding stations

Go to Administration → **Radio** → **Add** and choose a source:

- **M3U playlist:** a link or a file on the server (M3U or PLS) with internet stations.
- **RTL-SDR stick:** a USB stick for FM and DAB+. The steps help you to place the antenna. The scan then lists the
  stations that you can receive, and you choose which ones to add. For the stick itself, see
  [TV and radio sticks](tv-and-radio-sticks.md).
- **RTL-TCP server:** an RTL-SDR stick on another device in your network.
- **SpyServer** or **SoapySDR server:** another radio in your network, such as an Airspy or a HackRF. See
  [Other radios](tv-and-radio-sticks.md#other-radios-airspy-hackrf-and-more).

If a station is on FM and DAB+, it appears as one station. It plays DAB+ if the reception is good, and FM if not. With
**Prefer FM**, it always plays FM.

You can also change the list that everyone sees:

- Drag the stations into the order that you want.
- To change the name, genre or logo of a station, click the pencil in its row. The change stays after a refresh or a scan.
  To get the original back, make the field empty, or click **Reset logo**.
- To delete a station, click the bin. It does not come back by itself.
  - A station from a playlist: to get it back, click **Restore** below the table.
  - A station from a stick: to get it back, scan again and choose it.

## Listening

- Click a station to play it. It plays in the player bar at the bottom while you browse. On a phone, it is also on the
  lock screen.
- The bar shows the current song (from the station or RDS) and the pictures of a DAB+ station.
- You can pause and rewind up to half an hour.
- Hearts make favourites. The last row on Home is **Radio**, with your favourites first.
- [Music apps](music-apps.md) also play your stations.

**In the phone app,** open **Radio** in the sidebar. Tap a station to play it, and tap it again to pause. The radio
continues when the screen is off. The app needs version 0.1.5 or later.

## One stick, one band

An RTL-SDR stick receives approximately 2 MHz at a time. This is one DAB+ multiplex, or a group of FM stations that are
near each other. People who listen to stations in that range share the stick. A person who wants a station outside that
range gets "The radio tuner is busy" until the others stop. A second stick adds a second range.
