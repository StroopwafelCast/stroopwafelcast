# Live TV

Live TV shows channels with a TV guide. The channels come from internet playlists, an IPTV subscription, a tvheadend
server or a TV tuner stick on the server. Live TV appears in the sidebar when there is a channel to watch.

## Adding channels

Go to Administration → **Live TV** → **Add** and choose a source:

- **M3U playlist:** a link or a file on the server (`.m3u`, `.m3u8`).
  - Many playlists contain the address of their own guide. The page then suggests that guide.
  - A playlist on the internet cannot use addresses in your home network, such as a tuner box. Save such a playlist as a
    file on the server and add that file.
  - For a large playlist (more than 1000 channels), the page asks which groups you want to add.
  - **Channels at once** is the number of streams that your provider allows at the same time.
- **Xtream Codes:** an IPTV subscription with a server, username and password. If you paste the `get.php?…` link of the
  provider, the page fills them in. The guide is included. The page shows the end date of the subscription.
- **tvheadend:** a [tvheadend](https://tvheadend.org) server that you already run.
  - Enter its address (like `http://192.0.2.10:9981`) and a tvheadend user with streaming rights. If tvheadend does not
    need a user, leave the username empty.
  - The TV channels keep their numbers and logos. The channel tags become groups. The guide is included.
  - Recording works as for all other channels. StroopwafelCast makes the recording, not tvheadend.
- **TV tuner:** a DVB-T/T2/C stick for antenna or cable TV. See [TV and radio sticks](tv-and-radio-sticks.md).

> [!TIP]
> By default, tvheadend uses a Digest login. Keep its digest hash type on MD5 or SHA-256 (Configuration → General →
> Base → HTTP server settings).

**Guides** are XMLTV files. Use a link or a file on the server, plain or gzipped. StroopwafelCast matches channels to the
guide by their id. If a channel has no match, choose the guide channel in the row of the channel. Tuner channels get
their guide from the broadcast.

## Channels

- In Administration → Live TV, drag the channels into the order that everyone sees.
- To change the name, number, group or logo of a channel, click the pencil in its row. The change stays when the playlist
  refreshes. To get the original back, make the field empty, or click **Reset logo**.
- To delete a channel, click the bin. It does not come back by itself.
  - A channel from a playlist: to get it back, click **Restore** below the table.
  - A channel from a TV tuner: to get it back, scan again and choose it.
  - A channel from tvheadend: change the channels in tvheadend.
- Each person can give channels a heart. **Favourites** is a separate group, and favourites come first in the **On now**
  row on Home.
- If a browser cannot play a channel (MPEG-TS links, HEVC or AC-3 sound), StroopwafelCast converts it, as it does for
  movies. See [Video conversion](video-conversion.md).

## Watching

- **Live TV → Guide** shows the current and next programmes, up to a week ahead. Click a programme to watch it, record it
  or record the series.
- The live player changes channels in the group from which you opened it. Use ↑/↓ (or PageUp/PageDown), press **G** for
  the guide, or type a channel number.
- You can pause and rewind converted channels, up to half an hour.
- **Subtitles:** if a channel sends subtitles with its teletext (page 888 in the Netherlands), the player gets a Subtitles
  menu. Press **C** to turn them on or off. They stay on for the next channel.
- All people who watch the same channel share one stream from the provider. Thus, they can all watch that channel, even
  if the provider allows only one connection.

**In the phone app,** channels are in the **Live TV** tab. Tap a channel to watch it, or the calendar in its row to see its
guide. You can pause, rewind and turn on subtitles, as in the browser. On mobile data, the app asks before it plays.

To record programmes and series, see [Recording TV](recording.md).
