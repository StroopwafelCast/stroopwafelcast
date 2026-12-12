# Downloads (for the phone app)

- **What** (the user's choices, 2026-12-12): the phone app downloads films, episodes, seasons and whole series to watch
  without a connection, at a quality picked each time (the original or a Quality menu size). The pick is a ceiling the
  app remembers: the next download starts on it when the item is bigger, and on its original when it isn't. Every audio
  track goes in, and every text subtitle beside it; picture subtitles don't. Downloads wait for Wi-Fi unless the app
  allows mobile data. The app's side: its `README.md` and the server's [phone-app.md](phone-app.md).
- **Why the server makes a file:** a stream (`/remux`) is fragmented MP4 piped as ffmpeg makes it: saved to a file, a
  player can't seek in it, and it comes at the speed of playback with pauses. A download is a **whole MP4 with its index
  in front** (`-movflags +faststart`), made once on the server, then fetched with range requests.
- **A file the phone plays as it is** (the original, a container and codecs its player takes) is downloaded from
  `/api/files/{id}/stream` as it is; no conversion.

## The conversion

- **`DownloadConversions`** (`Core/Playback`, like `AudioConversions`): a conversion is a file's state
  (`AudioConversions.Stem`: id, size, modification time) and a `DownloadTarget`: `Height` (1440, 1080, 720, 480: the video
  transcoded into that Quality box, `TranscodePlan.QualityBox`, at its fixed maxrate; null: copied) and `AacTracks` (the
  audio tracks the phone can't play). Its id is both (`{stem}-720-a1.3`, `{stem}-copy`), so asking again finds it, after
  a restart too (the file is on disk). Ids are checked against their pattern before they name a file.
- **ffmpeg's arguments** are the stream's (`Remuxer.Arguments`, `TranscodePlan.Arguments`) with `RemuxRequest.Whole`:
  every audio track mapped (`Remuxer.AudioMaps`), each copied or converted to AAC (stereo 192k, mono 128k): converted
  when asked or when MP4 can't hold it (`DownloadTarget.CanCopy`: AAC, MP3, Opus, FLAC, AC-3, E-AC-3; not DTS, TrueHD or
  PCM). The tracks' languages stay (`-map_metadata:g -1` drops only the file's own tags; `-map_metadata -1` took the
  languages too). Chapters don't: the MP4 muxer writes them as a text track, and Media3 doesn't seek in a file that has
  one (the app keeps them from the playback info). Subtitles don't either (the app fetches text ones as WebVTT). Written to a `.part` file, then renamed.
- **One at a time**, in the order asked, below normal priority. A transcode takes a `TranscodeSlots` slot only while
  another stays free for people watching (`TryTake(MaxTranscodes - 1)`; with one slot, only when it's free), looking
  again every 5 s; a copy needs none. A GPU that fails a conversion (other than being full) has it done on the CPU.
  ffmpeg reporting no progress (`-progress`) for 5 minutes is stopped.
- **Kept** in `data/cache/downloads` until the app removes it, at most 3 days after it was made, and at most 50 GB
  (oldest first). Parts left by a restart go on first use. Administration → Storage → "Downloads being made" → Clear
  removes the ready files.

## The API

- `POST /api/files/{id}/downloads` `{ height?, aacTracks? }` → `DownloadStatus` (`id`, `state`: Queued, Converting,
  Ready, Failed; `progress` 0–1; `bytes` when ready; `message` when failed). 400 for a disc, another height, or no ffmpeg.
- `GET /api/downloads/{id}` → `DownloadStatus`, 404 when there's none (removed, or queued before a restart: ask again).
- `GET /api/downloads/{id}/file` → the MP4 with range requests and an ETag (Android's DownloadManager resumes a broken
  download only with one). Not in OpenAPI, like `/stream`.
- `DELETE /api/downloads/{id}`: the app has the file, or doesn't want it: a queued or running conversion stops, the
  file goes.
- The server lists `downloads` in its health's features ([API conventions](api-conventions.md)).

## Verified (2026-12-12)

`DownloadArgumentsTests` (every track mapped, per-track codecs, faststart, no chapters, ADTS per track from MPEG-TS, the
transcode's maps and maxrate; ids and their pattern) and `DownloadConversionsTests` with the portable ffmpeg on a generated
1080p film with AC-3 and MP2 tracks: a 720 conversion is 720 high with AC-3 copied, MP2 converted and the languages kept,
`moov` in front; asked twice it's one conversion, found again by a new instance, removed by `RemoveAsync`; a copy converts
only the tracks asked for; a transcode waits while one of two slots is taken; ready files go after 3 days.
