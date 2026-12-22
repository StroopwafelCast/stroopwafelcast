# Libraries and file names

A library contains one type of media (**Movies**, **TV shows** or **Music**) from one or more folders. To add a library,
go to Administration → Libraries → **Add** and choose the type. Use the folders as StroopwafelCast sees them in the container
(`/media/movies`, …). **Browse** shows the available folders. StroopwafelCast only reads your folders. It never writes
next to your files.

## Naming movies

The safest method is one folder for each movie. Give the folder the name and the year of the movie:

```
Movies/
  Big Buck Bunny (2008)/
    Big Buck Bunny (2008).mkv
    Big Buck Bunny (2008).en.srt
  Sintel (2010)/
    Sintel.2010.1080p.BluRay.x264.mkv
```

- StroopwafelCast uses the **folder name** before the file name, because a person usually writes the folder name. For a
  file directly in the library folder, it uses the file name.
- StroopwafelCast cleans up release names. `Night.of.the.Living.Dead.1968.1080p.x264.mkv` becomes "Night of the Living
  Dead" (1968).
- To set the exact movie, put its TMDB or IMDb id in the folder name: `Tears of Steel (2012) [tmdbid-133701]` or
  `[imdbid-tt2285752]`.
- StroopwafelCast first reads an `.nfo` file next to the movie (from Kodi, Jellyfin or a ripper), with its ids.
- Two copies of a movie in its folder (4K and 1080p, or a DVD and a rip) are versions of one movie. The largest version
  plays, unless you choose another one.

## Naming TV shows

Make one folder for each show, with one folder for each season in it. Put the season and the episode in each file name:

```
Shows/
  Example Show/
    Season 1/
      Example Show S01E01 - Pilot.mkv
      Example Show S01E02.mkv
    Season 2/
    Specials/
```

- A season folder can have the name `Season 2`, `Seizoen 2`, `Staffel 2`, `S2` or only `2`. `Specials` is season 0.
- The episode number comes from `S01E02` in the file name, or from `1x02`, `Episode 2` or `02` at the start. In the
  last two cases, the season comes from the folder.
- A file without an episode number still appears in the season of its folder. It also appears under Needs attention.
- Seasons and episodes get their titles from TMDB. Sometimes TMDB uses different season numbers for a show (a DVD order,
  or the absolute order of an anime). Choose the correct order in the ⋯ menu of the show → **Episode order**.

## Extras

Trailers, featurettes and other extras appear in Extras rows on the page of their movie, show or season, each with a
picture from the video.
StroopwafelCast finds them in folders with these names: `Extras`, `Featurettes`, `Trailers`, `Behind the Scenes`,
`Deleted Scenes`, `Interviews`, `Scenes`, `Shorts` or `Clips`. It also finds them by a suffix, such as
`Big Buck Bunny (2008)-trailer.mkv`.

## Subtitle files

The player offers the subtitle files next to a video, or in a `Subs` or `Subtitles` folder next to it. It supports SRT,
ASS, SSA and VTT, and the picture subtitles of Blu-ray (`.sup`) and DVD (`.idx`/`.sub`). The language and type come from
the file name: `Movie (2010).en.srt`, `Movie (2010).nl.forced.srt`, `Movie (2010).en.sdh.srt`.

## Leaving folders out

To skip a folder and all folders in it, put a file with the name `.ignore` or `.stroopwafelcastignore` in it.
StroopwafelCast automatically skips NAS system folders (`@eaDir`, `#recycle`, …), hidden files and incomplete downloads.

## Needs attention

StroopwafelCast does not hide problems. Administration → **Needs attention** shows:

- A file that StroopwafelCast cannot match to a movie, show or episode.
- A movie that TMDB does not know.
- A file that StroopwafelCast cannot read.

If a movie or show has the wrong match, open its ⋯ menu → **Identify…**. Then search for the correct one and select it.
**Refresh metadata** in the same menu gets the details again.

## When new files show up

- **After a library change:** immediately after you add a library or change its folders.
- **On a local disk:** a few seconds after the copy into the folder is complete.
- **On a network share** (SMB, NFS): at the next scheduled scan. A share does not report the files that other computers
  copy to it. To scan immediately, use **Scan now** in Administration → Libraries.

## A library's settings

Administration → Libraries → Edit opens the settings of a library. The settings have three tabs.

**General:** the type of content, the name and the folders. You cannot change the type after you add the library.

**Metadata:**

- **Metadata language:** the language of titles and descriptions.
- **Fetch posters, descriptions and cast from TMDB** (movies and TV shows): turn this off to get nothing from the internet
  for that library. The information that is already there stays.
- **Fetch artist pictures and info** and **Fetch lyrics** (music): the same, for the pictures and bios of artists, album
  covers, and [lyrics](music.md#lyrics).
- **Automatically add to collection** (movies): puts each movie in its TMDB collection (a movie and its sequels). A
  collection appears when the library has two of its movies. Administrators can also make their own collections on the
  Collections page of a library, and add movies to them.
- **Prefer artwork stored with the media** (`folder.jpg`, `fanart.jpg`): uses this artwork before the artwork of TMDB.

**Advanced:**

- **Watch for library changes in the filesystem:** finds new files on a local disk, as described above. This switch is
  off and grey when all folders are on a network share.
- **Make seek bar thumbnails** (movies and TV shows): makes the previews above the seek bar.
- **Find intros and credits** (shows): for **Skip intro**, and for **Up next** at the end credits.
- **Measure loudness for auto-gain** (music): for [even loudness](music.md#even-loudness).

## Metadata fetching

Administration → **Metadata fetching** has the settings for all libraries:

- **Default language for new libraries.**
- **TMDB:** turn this off to send no requests to TMDB. StroopwafelCast has a built-in API key. If Administration says
  "TMDB rejected the API key", get your own free key at [themoviedb.org](https://www.themoviedb.org/settings/api). Then
  turn on **Use my own API key** and enter the key. StroopwafelCast does a test of the key before it saves it.
- **Lyrics:** turn this off to stop the search for lyrics. To use your own
  [LRCLIB](https://github.com/tranxuanthang/lrclib) instead of lrclib.net, turn on **Use my own LRCLIB server** and enter
  its address.

Administration → System → **Tasks** shows the background tasks. You can also start a task there.
