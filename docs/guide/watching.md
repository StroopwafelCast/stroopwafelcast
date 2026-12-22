# Watching

Movies and episodes play in the browser on a computer, a phone or a TV. If the browser cannot play a file,
StroopwafelCast converts it. See [Video conversion](video-conversion.md).

## Where you left off

- When you stop a movie or episode, **Resume** continues from that point, on any device. **From start** is next to it.
- StroopwafelCast marks a movie as watched near its end. It marks an episode as watched when its end credits start.
- **Continue watching** on Home has the movies and episodes that you started. **Next up** has the next episode of the
  shows that you watch. The Play button of a show also plays that next episode.
- To mark a poster or episode played or unplayed, right-click it or hold your finger on it. You can also add it to your
  favourites there.
- If you watch a played movie or episode again, it stays played and gets its own resume point. **Mark played** removes
  that resume point, and removes the item from Continue watching.

Each person has their own history. [People](users.md) also tells you how to import your history from Jellyfin, Emby or
Plex.

## The player

| Key | |
|---|---|
| Space or K | Play or pause |
| ← / → | 10 seconds back or forward |
| ↑ / ↓ | Louder or softer |
| M | Sound off or on |
| F | Full screen |
| C | Subtitles on or off |
| S | Skip intro |
| PageUp / PageDown | Previous or next chapter |
| < / > | Slower or faster (0.5–2×) |

- **Subtitles:** the menu has the subtitles in the file and the subtitle files next to it (see
  [Libraries](libraries.md#subtitle-files)).
  - The player draws text subtitles and the picture subtitles of Blu-ray and DVD. Thus, the movie does not restart when
    you change subtitles.
  - In the full screen player of the iPhone, picture subtitles become part of the picture. This converts the movie.
  - In a TV show, the subtitles that you choose stay on for the next episodes of that show, on every device.
- **Audio:** choose another sound track. StroopwafelCast converts a track that the browser cannot play.
- **Chapters:** if the file has chapters, the player shows marks on the seek bar and a Chapters menu.
- **Seek previews:** point at the seek bar or drag it to see a thumbnail of that moment. The thumbnails appear after the
  library makes them: first one for each minute, and later one for each 10 seconds.
- **Black bars:** some files have black bars inside the picture. In a wide window, the player leaves them out and shows the
  movie larger. It does this after the library makes the seek previews of the movie.
- **Skip intro and Up next:** during the intro of an episode, the **Skip intro** button goes to the end of the intro. At
  the end credits, the next episode appears with a countdown.
- **Touch screens:** a tap shows or hides the controls. It never pauses the movie.

## Quality

The default in the **Quality** menu is **Auto**. Auto plays the original. If the connection is too slow, Auto uses a
smaller size until the connection is fast enough again.

You can also choose a size (1440p, 1080p, 720p or 480p). The menu shows only the sizes below the size of the movie.
StroopwafelCast then converts the movie to that size. This device remembers your choice.

## On a phone

All functions work on phones, also on iPhones. On an iPhone, full screen opens the player of the iPhone, which has its
own subtitle menu.

## When a movie won't play

If no method works, the player shows what it tried and what the browser supports. Make a screenshot of that screen. Then
[open an issue](https://github.com/StroopwafelCast/stroopwafelcast/issues) with the screenshot and the logs (see
[Install](install.md#logs)).
