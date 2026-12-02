# Libraries and file names

A library is one kind of media (**Movies**, **TV shows** or **Music**) from one or more folders. Add them in
Administration → Libraries → **Add library**, with the folders as StroopwafelCast sees them in the container
(`/media/films`, …); **Browse** shows what's there. StroopwafelCast only reads your folders: nothing is ever written
next to your files.

## Naming films

A folder per film, named after the film and its year, is the surest:

```
Films/
  Blade Runner (1982)/
    Blade Runner (1982).mkv
    Blade Runner (1982).en.srt
  Sintel (2010)/
    Sintel.2010.1080p.BluRay.x264.mkv
```

- The **folder name** wins over the file name, since folders are usually named by a person and files often aren't.
  A loose file in the library folder is named after itself.
- Release-style names are cleaned up: `Night.of.the.Living.Dead.1968.1080p.x264.mkv` is "Night of the Living Dead"
  (1968).
- To pin a film to the right one, put its TMDB or IMDb id in the folder name: `Dune (2021) [tmdbid-438631]` or
  `[imdbid-tt1160419]`.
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
- In the file name, `S01E02` wins, then `1x02`, then `Episode 2` or a leading `02` with the folder's season.
- A file without an episode number still shows, in its folder's season, and is listed under Needs attention.
- Seasons and episodes get their titles from TMDB. If a show's seasons are numbered differently there (a DVD order,
  an anime's absolute order), pick the right one in the show's ⋯ menu → **Episode order**.

## Extras

Trailers, featurettes and the like show in Extras rows on their film, show or season page. They're found in folders
named `Extras`, `Featurettes`, `Trailers`, `Behind the Scenes`, `Deleted Scenes`, `Interviews`, `Scenes`, `Shorts` or
`Clips`, and from a suffix such as `Blade Runner (1982)-trailer.mkv`.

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
- **On a local disk:** a few seconds after a copy into the folder has finished (a season copied in is one scan after
  its last episode). Administration → Libraries says "Copying in…" meanwhile.
- **On a network share** (SMB, NFS) mounted on the computer: its server doesn't report what other computers copy onto
  it, so those libraries pick new files up at the scan every 6 hours, or with **Scan now** in Administration →
  Libraries.

## A library's settings

Each library has these switches, in Administration → Libraries → Edit:

- **Fetch posters, descriptions and cast from TMDB** (music: artist pictures and info). Off, nothing is fetched from
  the internet for that library; what's there stays.
- **Metadata language:** the language of titles and descriptions.
- **Watch for library changes on supported filesystems:** the copy-in detection above.
- **Automatically add to collection:** puts each film in the collection TMDB says it belongs to (Star Wars, John
  Wick…). A collection shows once two of its films are here. Admins also make their own on a library's Collections
  page and add films by hand.
- **Make seek bar thumbnails:** the previews over the seek bar. Made in the background after a scan.
- **Find intros and credits:** for **Skip intro** and Up next at the end credits. Found from the sound episodes of a
  season share, in the background after a scan.
- **Prefer artwork stored with the media** (`folder.jpg`, `fanart.jpg`) over TMDB's.

Administration → System → **Tasks** shows the background work and lets you run it now.
