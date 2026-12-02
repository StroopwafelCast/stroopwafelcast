# Music libraries

A Music library reads your songs' tags (MP3, FLAC, M4A, Ogg, Opus, WAV, WMA, APE, …) and shows artists, albums and
songs, with covers, artist pictures and bios. Add it in Administration → Libraries → **Add library** → Music, with your
music folder (`/media/music`).

## How songs are sorted

- **Tags first:** title, artist, album, album artist, track and disc number, year, genre. Songs with several artists
  (`feat.`, `;`, `&` between two known artists) appear under each of them.
- **Without tags** a song is named from its file name (`Artist - Title.mp3`, `03 Title.mp3`) and its folders.
- A song without an album is a **single**, an album of its own.
- A folder of loose songs by different artists (a "Christmas" folder) becomes an album of its own, by Various Artists.
- `CD1`/`Disc 2` folders are discs of one album.
- `.m3u` and `.m3u8` playlists in your music folder show as playlists everyone can play.

## Covers and artists

- An album's cover comes from the songs themselves, or a `cover.jpg`/`folder.jpg` next to them. An album without one
  gets its cover from the Cover Art Archive.
- An artist's picture is an `artist.jpg` or `folder.jpg` in their folder, else one from Deezer or Wikidata. Their bio
  is the first paragraph of their Wikipedia page, in the library's language when there is one.
- That looking up is the library's **Fetch artist pictures and info** switch; it needs no keys or accounts.

## Playing

- The player bar at the bottom keeps playing while you browse, with a queue: **Play next**, shuffle and repeat. It's
  on the lock screen of a phone too.
- Hearts, play counts and **Played most** per person.
- **Playlists:** your own, from any song's, album's or artist's menu → **Add to playlist**, or **Save as playlist**
  from the queue. **Shared** lets everyone else play one too.
- Songs a browser can't play (WMA, or ALAC in Chrome) are converted when they're played.

For listening on your phone with downloads, CarPlay and Android Auto, use a [music app](music-apps.md).
