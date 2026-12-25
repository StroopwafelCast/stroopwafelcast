# Live TV subtitles

Channels can send subtitles as teletext (in the Netherlands page 888). StroopwafelCast reads them on the server and gives them to players as an HLS subtitle track. DVB subtitles (pictures) are not read.

- **Which channels:** converted channels whose MPEG-TS the server reads itself (a TV stick, and playlist or tvheadend channels that send MPEG-TS). When ffmpeg reads the input by URL (HLS), there is no teletext. A channel that StroopwafelCast relays without conversion shows the subtitle tracks of its own HLS.
- **From the broadcast to text:**
  - ffmpeg copies the teletext to its stdout as MPEG-TS, next to the HLS output (`LiveTranscode.TeletextOutput`). Both outputs start at 10 s, so ffmpeg does not move only one of them, and the text is on the clock of the segments.
  - `TeletextDecoder` (`LiveTv/Teletext/`) reads the pages. The subtitle flag of a page (C6) decides, not its number, because some channels have an ordinary page 888. If more pages have the flag, 888 wins. Only boxed text counts. The colours of the speakers stay (`<c.yellow>`), white has no tag.
- **The clock:**
  - When the clock of the broadcast jumps more than 10 s, ffmpeg corrects all times, but only from the next picture or sound on. The teletext packets before that still have the new clock and would push all later times forward. The `setts` filter holds them back.
  - A pause in the teletext looks the same as a jump. So the filter accepts the times again when they go on normally for a second.
  - ffmpeg replaces teletext times that are more than 140 ms ahead of the clock. That is wrong for a stream that another program muxed again. `LiveSubtitles.HasGoodTimes` looks at the first second and turns this off when the times are plausible.
- **What players get** (`LiveSubtitles`): a channel with teletext plays from `master.m3u8`, which names the track (off by default). `subtitles.m3u8` is the playlist of the segments with a `.vtt` name for each one. The server makes a WebVTT file when a player asks for it.
  - `X-TIMESTAMP-MAP` has the time of the first picture in the segment.
  - A subtitle that goes on is cut at the end of the segment and continues in the next file. `addCues` in the web player joins the parts.
  - For the newest segment, the server waits until the teletext is past its end (at most 5 s). A copied channel can send its text up to a second after its picture, so directly after a cold start a subtitle can come late there.
- **The menu:** many channels have teletext without subtitles, so the track alone does not say that there are any. `subtitles` in the play info and in `GET /api/livetv/channels/{id}/signal` is true after the first subtitle page (feature `live-subtitles` for apps). The web player shows its Subtitles menu then, and remembers on or off for all channels (`stroopwafelcast.live.subtitles`). **C** turns them on and off.
- **iPhone:** its own HLS player gets the same track and draws it itself.
- **hls.js** sets its own choice (off) directly after `SUBTITLE_TRACKS_UPDATED`. So the engine applies the choice of the viewer again after that event.
- **Recordings** have no text subtitles yet. As broadcast keeps the teletext stream ([recording](tv-recording.md)).
- **Tests:** `TeletextDecoderTests` and `LiveSubtitlesTests` (made-up pages from `TeletextWriter`). `LiveSubtitlesStreamTests` converts a made-up channel whose picture is white while a subtitle shows, and compares the two: also after a lost signal and after a jump of the clock. Vitest covers colours and joined parts. In the e2e, Een has subtitles and Twee has only an ordinary page 888 (`web/e2e/teletext.mjs`).
