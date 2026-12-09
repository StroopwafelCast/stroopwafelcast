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

- An album's cover comes from the songs themselves, or a `cover.jpg`/`folder.jpg` next to them. An artist's picture
  is an `artist.jpg` or `folder.jpg` in their folder.
- Without those, covers, artist pictures and bios are looked up online, unless the library's **Fetch artist pictures
  and info** switch (on its Metadata tab) is off. It needs no keys or accounts.

## Playing

- The player bar at the bottom keeps playing while you browse, with a queue: **Play next**, shuffle and repeat. It's
  on the lock screen of a phone too.
- Hearts, play counts and **Played most** per person.
- **Playlists:** your own, from any song's, album's or artist's menu → **Add to playlist**, or **Save as playlist**
  from the queue. **Shared** lets everyone else play one too.
- Songs a browser can't play (WMA, or ALAC in Chrome) are converted when they're played.

## Even loudness

Songs from different albums play about as loud. **Even out loudness** (the wave button in the player bar, or in Now
playing on a phone) chooses how:

- **Automatic:** an album played in order keeps its own quieter and louder songs; anything else is evened out song by
  song.
- **Per song**, **Per album** or **Off**.

Each device remembers its choice. Songs with ReplayGain tags use those; the others are measured by the server, unless
the library's **Measure loudness for auto-gain** switch (on its Advanced tab) is off.

> [!NOTE]
> On an iPhone or iPad a web page can't change the volume, so songs play as they are there. A
> [music app](music-apps.md) evens them out instead.

## Lyrics

The **Lyrics** button in the player bar opens a panel on the right with the playing song and its lyrics; it stays open
while you browse. On a phone, Lyrics is in Now playing. Synced lyrics
follow the song; click or tap a line to play from there.

- A `.lrc` file next to a song (`Song.mp3` and `Song.lrc`) is used first, then lyrics in the song's tags.
- Without those, lyrics are looked up on [LRCLIB](https://lrclib.net) when a song is played, unless the library's
  **Fetch lyrics** switch (on its Metadata tab) is off. Administration → **Metadata fetching** turns lookups off for
  every library, or points them at an LRCLIB server of your own.
- Wrong lyrics? An administrator can pick others with the search button in the lyrics view, or choose **No lyrics**.
  **Automatic** goes back to finding them by themselves.

For listening on your phone with downloads, CarPlay and Android Auto, use a [music app](music-apps.md).
