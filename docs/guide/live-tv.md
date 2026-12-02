# Live TV

Live TV shows channels with a TV guide, from internet playlists, an IPTV subscription or a TV tuner stick on the
server. It appears in the sidebar once there's something to watch.

## Adding channels

Administration → **Live TV** → **Add**:

- **M3U playlist:** a link or a file on the server (`.m3u`, `.m3u8`). Many playlists name their own guide; the page
  suggests it. Big playlists (over 1000 channels) ask which groups to bring in, and **Channels at once** is how many
  streams your provider allows at the same time.
- **Xtream Codes:** an IPTV subscription by its server, username and password (pasting the provider's `get.php?…`
  link fills them in). Its guide comes with it, and the page shows until when the subscription runs.
- **TV tuner:** a DVB-T/T2/C stick for antenna or cable TV. See [TV and radio sticks](tv-and-radio-sticks.md).

**Guides** are XMLTV files, a link or a file on the server, plain or gzipped. Channels are matched to the guide by
their id; for others, pick the guide channel in the channel's row. Tuner channels get their guide from the broadcast
itself.

Playlists refresh daily and guides twice a day; a failed refresh keeps what was there and says why.

## Channels

- In Administration → Live TV, drag channels into the order everyone sees, or hide the ones nobody watches.
- Everyone gives their own channels a heart: **Favourites** is a group of its own, and favourites come first on
  Home's **On now** row.
- Channels a browser can't play as they are (MPEG-TS links, HEVC or AC-3 sound) are converted, like films. See
  [Video conversion](video-conversion.md).

## Watching

- **Live TV → Guide:** what's on now and next, a week ahead. Click a programme to watch it, record it or record the
  series.
- The live player zaps through the group it was opened from: ↑/↓ (or PageUp/PageDown), **G** for the guide, or type a
  channel number.
- Channels that are converted can be paused and rewound, up to half an hour.
- Everyone watching a channel shares one stream from the provider, so a provider that allows one connection still
  lets the whole house watch the same channel.

To record programmes and series, see [Recording TV](recording.md).
