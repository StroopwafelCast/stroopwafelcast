# Radio

Radio plays internet stations. It also plays FM and DAB+ stations from an RTL-SDR stick on the server. Radio appears in
the sidebar when there is a station.

## Adding stations

Go to Administration → **Radio** → **Add** and choose a source:

- **M3U playlist:** a link or a file on the server (M3U or PLS) with internet stations.
- **Radio tuner:** an RTL-SDR stick for FM and DAB+. **Scan** finds the stations that you can receive, with their names
  and logos. For the stick itself, see [TV and radio sticks](tv-and-radio-sticks.md).

If a station is on FM and DAB+, it appears as one station. It plays DAB+ if the reception is good, and FM if not. With
**Prefer FM**, it always plays FM. You can drag the stations into the order that everyone sees, and hide stations.

## Listening

- Click a station to play it. It plays in the player bar at the bottom while you browse. On a phone, it is also on the
  lock screen.
- The bar shows the current song (from the station or RDS) and the pictures of a DAB+ station.
- You can pause and rewind up to half an hour.
- Hearts make favourites. The last row on Home is **Radio**, with your favourites first.
- [Music apps](music-apps.md) also play your stations.

## One stick, one band

An RTL-SDR stick receives approximately 2 MHz at a time. This is one DAB+ multiplex, or a group of FM stations that are
near each other. People who listen to stations in that range share the stick. A person who wants a station outside that
range gets "The radio tuner is busy" until the others stop. A second stick adds a second range.
