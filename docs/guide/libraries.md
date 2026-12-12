# Libraries and file names

A library is one kind of media (**Movies**, **TV shows** or **Music**) from one or more folders. Add them in
Administration → Libraries → **Add library**, with the folders as StroopwafelCast sees them in the container
(`/media/films`, …); **Browse** shows what's there. StroopwafelCast only reads your folders: nothing is ever written
next to your files.

## Naming films

A folder per film, named after the film and its year, is the surest:

```
Films/
  Big Buck Bunny (2008)/
    Big Buck Bunny (2008).mkv
    Big Buck Bunny (2008).en.srt
  Sintel (2010)/
    Sintel.2010.1080p.BluRay.x264.mkv
```

- The **folder name** wins over the file name, since folders are usually named by a person and files often aren't.
  A loose file in the library folder is named after itself.
- Release-style names are cleaned up: `Night.of.the.Living.Dead.1968.1080p.x264.mkv` is "Night of the Living Dead"
  (1968).
- To pin a film to the right one, put its TMDB or IMDb id in the folder name: `Tears of Steel (2012) [tmdbid-133701]`
  or `[imdbid-tt2285752]`.
- An `.nfo` file next to the film (from Kodi, Jellyfin or a ripper) is read first, ids included.
- Two copies of a film in its folder (4K and 1080p, or a DVD and a rip) are versions of one film. The largest plays
  unless you pick another.

## Naming series

A folder per show, a folder per season inside it, and the season and episode in each file name:

```
Series/
  Example Show/
    Season 1/
      Example Show S01E01 - Pilot.mkv
      Example Show S01E02.mkv
    Season 2/
    Specials/
```

- Season folders can be called `Season 2`, `Seizoen 2`, `Staffel 2`, `S2` or just `2`; `Specials` is season 0.
- Episode numbers come from `S01E02` in the file name, or from `1x02`, `Episode 2` or a leading `02` (with the
  season from its folder).
- A file without an episode number still shows, in its folder's season, and is listed under Needs attention.
- Seasons and episodes get their titles from TMDB. If a show's seasons are numbered differently there (a DVD order,
  an anime's absolute order), pick the right one in the show's ⋯ menu → **Episode order**.

## Extras

Trailers, featurettes and the like show in Extras rows on their film, show or season page. They're found in folders
named `Extras`, `Featurettes`, `Trailers`, `Behind the Scenes`, `Deleted Scenes`, `Interviews`, `Scenes`, `Shorts` or
`Clips`, and from a suffix such as `Big Buck Bunny (2008)-trailer.mkv`.

## Subtitle files

Subtitle files next to a video, or in a `Subs` or `Subtitles` folder beside it, are offered in the player: SRT, ASS,
SSA, VTT, and Blu-ray (`.sup`) and DVD (`.idx`/`.sub`) picture subtitles. The language and kind come from the name:
`Film (2010).en.srt`, `Film (2010).nl.forced.srt`, `Film (2010).en.sdh.srt`.

## Leaving folders out

A folder with a file called `.ignore` or `.stroopwafelcastignore` in it is skipped, with everything below it. NAS
system folders (`@eaDir`, `#recycle`, …), hidden files and unfinished downloads are skipped by themselves.

## Needs attention

Nothing disappears quietly: a file that can't be placed, a film TMDB doesn't know, or a file that can't be read shows
under Administration → **Needs attention**. A film or show that got the wrong match: its ⋯ menu → **Identify…**, search
for the right one, done. **Refresh metadata** in the same menu fetches its details again.

## When new files show up

- Right after a library is added or its folders change.
- **On a local disk:** a few seconds after a copy into the folder has finished.
- **On a network share** (SMB, NFS): a share doesn't report what other computers copy onto it, so new files come in at
  the next scheduled scan, or with **Scan now** in Administration → Libraries.

## A library's settings

Administration → Libraries → Edit opens a library's settings, on three tabs.

**General:** the kind of content (it can't change once the library is added), the name and the folders.

**Metadata:**

- **Metadata language:** the language of titles and descriptions.
- **Fetch posters, descriptions and cast from TMDB** (films and shows). Off, nothing is fetched from the internet for
  that library; what's there stays.
- **Fetch artist pictures and info** and **Fetch lyrics** (music): the same, for artists' pictures, bios and album
  covers, and for [lyrics](music.md#lyrics).
- **Automatically add to collection** (films): puts each film in the collection TMDB says it belongs to (a film and its
  sequels). A collection shows once two of its films are here. Admins also make their own on a library's Collections
  page and add films by hand.
- **Prefer artwork stored with the media** (`folder.jpg`, `fanart.jpg`) over TMDB's.

**Advanced:**

- **Watch for library changes on supported filesystems:** the copy-in detection above.
- **Make seek bar thumbnails** (films and shows): the previews over the seek bar.
- **Find intros and credits** (shows): for **Skip intro**, and **Up next** at the end credits.
- **Measure loudness for auto-gain** (music): for [even loudness](music.md#even-loudness).

## Metadata fetching

Administration → **Metadata fetching** holds what goes for every library:

- **Default language for new libraries.**
- **TMDB:** switch it off and nothing is asked of TMDB. StroopwafelCast has an API key built in; if Administration
  ever says "TMDB rejected the API key", get your own free key at
  [themoviedb.org](https://www.themoviedb.org/settings/api), switch on **Use my own API key** and enter it. A key is
  tried before it's saved.
- **Lyrics:** switch lookups off, or switch on **Use my own LRCLIB server** and enter the address of your own
  [LRCLIB](https://github.com/tranxuanthang/lrclib) instead of lrclib.net.

Administration → System → **Tasks** shows the background work and lets you run it now.
