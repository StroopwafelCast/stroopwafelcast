# Music libraries

A Music library reads the tags of your songs (MP3, FLAC, M4A, Ogg, Opus, WAV, WMA, APE, …). It shows artists, albums and
songs, with covers, artist pictures and bios. To add one, go to Administration → Libraries → **Add** → **Music**, and
choose your music folder (`/media/music`).

## How songs are sorted

- **Tags first:** StroopwafelCast uses the title, artist, album, album artist, track number, disc number, year and genre.
  A song with several artists (`feat.`, `;`, `&` between two known artists) appears under each artist.
- **Without tags:** the name of a song comes from its file name (`Artist - Title.mp3`, `03 Title.mp3`) and its folders.
- A song without an album is a **single**, which is an album with one song.
- A folder of separate songs by different artists (a "Christmas" folder) becomes one album, by Various Artists.
- `CD1`/`Disc 2` folders are discs of one album.
- `.m3u` and `.m3u8` playlists in your music folder appear as playlists that everyone can play.

## Covers and artists

- The cover of an album comes from its songs, or from a `cover.jpg`/`folder.jpg` next to them. The picture of an artist
  is an `artist.jpg` or `folder.jpg` in the folder of the artist.
- If there are no such files, StroopwafelCast finds covers, artist pictures and bios online. To stop this, turn off
  **Fetch artist pictures and info** on the Metadata tab of the library. You do not need keys or accounts.

## Playing

- The player bar at the bottom continues to play while you browse. It has a queue with **Play next**, shuffle and repeat.
  On a phone, the player is also on the lock screen.
- Each person has their own hearts, play counts and **Played most**.
- **Playlists:** to make your own, use **Add to playlist** in the menu of a song, album or artist. You can also use
  **Save as playlist** in the queue. **Shared** lets everyone else play the playlist too.
- If a browser cannot play a song (WMA, or ALAC in Chrome), StroopwafelCast converts it when you play it.

**In the phone app,** open your music library in the sidebar. It shows albums, artists and songs. The app needs version
0.1.5 or later.

- The player bar is at the bottom. Tap it to open Now playing, which has the queue, shuffle and repeat.
- To add a song to the queue, tap the dots in its row. Then choose **Play next** or **Add to queue**.
- The music continues when the screen is off. The controls are on the lock screen.
- The app does not have playlists, lyrics or even loudness yet.

## Even loudness

StroopwafelCast plays songs from different albums at almost the same loudness. To choose how, use **Even out loudness**
(the wave button in the player bar, or in Now playing on a phone):

- **Automatic:** an album that you play in order keeps its own quiet and loud songs. For all other songs,
  StroopwafelCast adjusts each song separately.
- **Per song**, **Per album** or **Off**.

Each device remembers its choice. If a song has ReplayGain tags, StroopwafelCast uses them. The server measures the other
songs. To stop this, turn off **Measure loudness for auto-gain** on the Advanced tab of the library.

> [!NOTE]
> On an iPhone or iPad, a web page cannot change the volume. Thus, songs play there at their original loudness. A
> [music app](music-apps.md) can adjust the loudness instead.

## Lyrics

The **Lyrics** button in the player bar opens a panel on the right. The panel shows the current song and its lyrics, and
it stays open while you browse. On a phone, Lyrics is in Now playing. Synced lyrics follow the song. Click or tap a line
to play from there.

- StroopwafelCast first uses a `.lrc` file next to the song (`Song.mp3` and `Song.lrc`), then the lyrics in the tags.
- If a song has no lyrics, StroopwafelCast searches [LRCLIB](https://lrclib.net) when you play it. To stop this, turn off
  **Fetch lyrics** on the Metadata tab of the library.
- Administration → **Music** turns off the search for all libraries. To use your own
  [LRCLIB](https://github.com/tranxuanthang/lrclib), turn on **Use my own LRCLIB server** there and enter its address.
- If the lyrics are wrong, an administrator can choose other lyrics with the search button in the lyrics view. The
  administrator can also choose **No lyrics**. **Automatic** goes back to the automatic choice.

## ListenBrainz

[ListenBrainz](https://listenbrainz.org) is a free, open service that keeps a history of the songs you play.
StroopwafelCast can send your plays to your account there.

1. An administrator turns on **Let people connect ListenBrainz** in Administration → **Music**.
2. Go to your name in the top bar → **Account** → **ListenBrainz**.
3. Click **Get your token** and copy the user token from ListenBrainz.
4. Paste the token and click **Connect**.

StroopwafelCast sends a song after you play half of it, or 4 minutes. This includes songs that you play in a
[music app](music-apps.md). If ListenBrainz is not available, StroopwafelCast keeps your plays and sends them later. Turn
off ListenBrainz in the music app itself, or your account gets each play two times. **Disconnect** stops this. Your history
on ListenBrainz stays.

## Converted songs

StroopwafelCast converts a song if your browser or music app cannot play it, or if the app asks for a lower bitrate. It
keeps the converted songs, so they start immediately the next time. Administration → **Music** sets the maximum space for
them. **Clear** removes them.

To listen on your phone with downloads, CarPlay and Android Auto, use a [music app](music-apps.md).
