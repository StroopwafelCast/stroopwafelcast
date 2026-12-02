# Radio

Radio plays internet stations, and FM and DAB+ from an RTL-SDR stick on the server. It appears in the sidebar once
there's a station.

## Adding stations

Administration → **Radio** → **Add**:

- **M3U playlist:** a link or a file on the server (M3U or PLS) with internet stations.
- **Radio tuner:** an RTL-SDR stick for FM and DAB+. **Scan** finds the stations you can receive, with their names and
  logos. See [TV and radio sticks](tv-and-radio-sticks.md) for the stick itself.

A station on both FM and DAB+ is one station: it plays DAB+ when that comes in well, else FM (or always FM, with
**Prefer FM**). Drag stations into the order everyone sees, and hide the ones nobody listens to.

## Listening

- Click a station: it plays in the player bar at the bottom while you browse, and on a phone's lock screen.
- The bar shows what's playing (the song, from the station or RDS) and a DAB+ station's pictures.
- Pause and rewind up to half an hour.
- Hearts make favourites; Home ends with a **Radio** row, favourites first.
- [Music apps](music-apps.md) play your stations too.

## One stick, one band

An RTL-SDR stick hears about 2 MHz at a time: one DAB+ multiplex, or FM stations close together. People listening to
stations in that window share it; someone wanting a station outside it gets "The radio tuner is busy" until the others
stop. A second stick adds a second window.
