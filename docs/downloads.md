# Downloads (for the phone app)

- **What** (the user's choices, 2026-12-12): the phone app downloads films, episodes, seasons and whole series to watch
  without a connection, at a quality picked each time (the original or a Quality menu size). The pick is a ceiling the
  app remembers: the next download starts on it when the item is bigger, and on its original when it isn't. Every audio
  track goes in, and every text subtitle beside it; picture subtitles (PGS, DVD) the app saves as their pages from
  `/subtitles/{key}/pictures` (feature `picture-subtitles`) and draws itself. Downloads wait for Wi-Fi unless the app
  allows mobile data. The app's side: its `README.md` and the server's [phone-app.md](phone-app.md).
- **Why the server makes a file:** a stream (`/remux`) comes at the speed of playback with pauses, and its parts start
  wherever the player seeks. A download is a **fragmented MP4 of the whole file**, made once on the server, and the app
  **downloads it while ffmpeg writes it**: one progress bar (minutes of the film on the phone), and the download doesn't
  wait for the conversion to end (the user's choice, 2026-12-12, replacing whole MP4s fetched once ready).
- **Seeking:** Media3 seeks in a fragmented MP4 only with a segment index (`sidx`) in front, which only exists once the
  file is complete. So the app leaves a 256 KB gap (`free`) after the header as the bytes arrive, and at the end writes
  the index into it in place (version 1 `sidx`, one entry per fragment, the rest of the gap a `free` box). Every fragment
  starts on a video keyframe (`frag_keyframe`, no `-frag_duration`), so every entry starts on one. Tested on the emulator
  offline with two audio tracks: seeks both ways and to the end, the audio switches; without the index it can't seek.
  The iPhone app makes a normal MP4 of the file instead ([phone-app.md](phone-app.md), "Downloads").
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
  one (the app keeps them from the playback info). Subtitles don't either (the app fetches text ones as WebVTT). The output is
  `-movflags frag_keyframe+empty_moov+default_base_moof+delay_moov`: the header waits for the first fragment, because
  copied AC-3 (and ADTS audio from MPEG-TS) only says its settings in its first packets.
- **A DVD** (`PlaybackSource.Disc`): its main title at angle 1, always transcoded (a request without a height is
  refused: its MPEG-2 is interlaced, and the disc image isn't a download). `DvdTitleStream` feeds ffmpeg's stdin as for
  a stream (`Remuxer.PipeDiscAsync`), but with **every audio stream** of the title (`DiscTitle.OpenAll`), which ffmpeg
  then has to find: it reads further (`-probesize 50M`), and each track is mapped by its MPEG id (`0:i:0x80`,
  `DvdTitleStream.FfmpegId`) so the file's tracks come in the playback info's order. The pipe carries no languages, so
  each track gets the disc's (`-metadata:s:a:N language=`, three letters). The disc's subtitles aren't in the file: the
  app saves their pages (`GET /api/discs/{file}/subtitles`) beside it and draws them, and the disc's menus (program,
  cells, assets) for its disc page offline ([dvd-discs.md](dvd-discs.md)).
- **Attempts:** each run of a conversion writes `{id}.{attempt}.part` (`attempt`: 12 random hex digits) and renames it
  to `{id}.{attempt}.mp4` when done. A conversion that runs again (after a restart: its part is gone) is another attempt
  with other bytes, so the app drops what it had and starts over. Whole MP4s from before (`{id}.mp4`) go on first use.
- **One at a time**, in the order asked, below normal priority. A transcode takes a `TranscodeSlots` slot only while
  another stays free for people watching (`TryTake(MaxTranscodes - 1)`; with one slot, only when it's free), looking
  again every 5 s; a copy needs none. A GPU that fails a conversion (other than being full) has it done on the CPU.
  ffmpeg reporting no progress (`-progress`) for 5 minutes is stopped.
  A run that ends short of the film (ffmpeg stopped by a signal closes the file and can exit 0) fails rather than
  passing for the whole film.
- **Kept** in `data/cache/downloads` until the app removes it, at most 3 days after it was made, and at most 50 GB
  (oldest first). Parts left by a restart go on first use. Administration → Storage → "Downloads being made" → Clear
  removes the ready files.

## The API

- `POST /api/files/{id}/downloads` `{ height?, aacTracks? }` → `DownloadStatus` (`id`, `state`: Queued, Converting,
  Ready, Failed; `progress` 0–1; `bytes` so far, the size when ready; `message` when failed; `attempt`, none while
  queued; `version`, the source file's). 400 for a disc without a height, another height, or no ffmpeg.
- `GET /api/downloads/{id}` → `DownloadStatus`, 404 when there's none (removed, or queued before a restart: ask again).
- `GET /api/downloads/{id}/file?from=N` → the bytes from N (`GrowingFile`). Not in OpenAPI, like `/stream`.
  - **Ready:** to the end, with `Content-Length` and the file's length in `X-StroopwafelCast-Download-Length`.
  - **Converting:** what ffmpeg has written, then what it writes next, until nothing new came for 20 s or it's done; the
    app asks again from where it got to. A short answer suits proxies that cut idle responses.
  - **Queued** (or ffmpeg starting): waits up to 20 s for its first bytes, then 204 (nothing yet).
  - Every answer says `X-StroopwafelCast-Download-State` and `X-StroopwafelCast-Download-Attempt`. 404: no such
    conversion (the app asks for it again: the same attempt goes on, another starts over); 409: it failed (the message);
    416: N past the end of a ready file.
- `DELETE /api/downloads/{id}`: the app has the file, or doesn't want it: a queued or running conversion stops, the
  file goes.
- **Who may** ask for, read or remove a conversion: a person who has the file's item. Others get 404, also when they
  still know the id. `RequireDownloadAccess` reads the file's id from the conversion's id.
- `POST /api/files/versions` `{ ids }` → `[{ id, version }]`: the files' versions (`FileVersion`: the id, size and
  modification time every cache uses as the file's identity; nothing is hashed); null for a file that's gone (removed
  or missing on disk), an offline folder's files keep theirs. `PlaybackInfo.version` is the same. The app marks a
  download whose version differs as outdated, and plays a download whose version matches instead of streaming
  ([phone-app.md](phone-app.md)).
- `POST /api/downloads/sizes` `{ itemIds, playableAudio }` → `[{ itemId, fileId, original, width, height, copy, sizes: [{ height,
  bytes }] }]`: how big each item's download would come out (see "Sizes"), with the audio codecs the phone can't play
  (ffprobe names not in `playableAudio`) converted. Up to 1000 items, 4 at a time.
- The server lists `downloads` in its health's features ([API conventions](api-conventions.md)), and `dvd-downloads`
  since a DVD's main title can be downloaded (older servers refused discs).
- A DVD's sizes: `original` and `copy` are null (only its main title, transcoded), `sizes` are predicted from the
  disc image's size over the main title's length, held to what CQ 23 usually takes.

## Sizes

The quality sheet shows a prediction per file, not a cap (`DownloadSizes`, `Core/Playback`): a lean source often comes out
smaller as it is than converted, and the app then doesn't offer the smaller sizes.

- **Audio:** a copied track keeps its bitrate (an MP4's own, a Matroska file's `BPS` tag, read once per file version with
  ffprobe; else what such a track usually has), a converted one is 192k (128k mono).
- **Video copied:** the source's bitrate (its own, else what the file's size leaves after the audio).
- **Video transcoded:** the source's bitrate × how much more H.264 needs than its codec (HEVC 1.6, AV1 1.9, MPEG-2 0.5…)
  × (the share of the pixels left)^0.75, at most what CQ 23 usually takes at that size (4 Mbit/s at 1080p and 24
  frames, scaled the same way), then × the correction below and held to the size's maxrate. Plus 1% for the boxes.
- **Learning:** after each download transcode the server keeps how its video came out against the uncorrected
  prediction (the file less the predicted audio), per encoder and source codec, the last 20 in `data/download-sizes.json`.
  The median corrects later predictions once there are 3; a codec without 3 borrows the encoder's.

## Verified (2026-12-12)

`DownloadArgumentsTests` (every track mapped, per-track codecs, fragments on keyframes with the header delayed, no
chapters, ADTS per track from MPEG-TS, the transcode's maps and maxrate; ids, their pattern and versions),
`GrowingFileTests` (what comes while it grows, the rest once finished, the wait, a stopped writer, a reader ahead of the
writer) and `DownloadConversionsTests` with the portable ffmpeg on a generated 1080p film with AC-3 and MP2 tracks: a 720
conversion is 720 high with AC-3 copied, MP2 converted and the languages kept, `ftyp`, `moov`, then fragments; asked
twice it's one conversion, found again by a new instance with its attempt, removed by `RemoveAsync`, and made again it's
another attempt; a copy converts only the tracks asked for; a transcode waits (no attempt yet) while one of two slots is
taken; ready files go after 3 days; whole MP4s from before go on first use.
