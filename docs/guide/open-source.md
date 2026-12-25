# Open-source parts

StroopwafelCast is free software under the
[GNU General Public License, version 3 or later](https://github.com/StroopwafelCast/stroopwafelcast/blob/main/LICENSE).
The source is on [GitHub](https://github.com/StroopwafelCast/stroopwafelcast).

In the app, About → **Open-source licenses** shows everything that StroopwafelCast includes, with each license.

StroopwafelCast reads music tags with [ATL.NET](https://github.com/Zeugma440/atldotnet) (MIT), which is part of
StroopwafelCast itself.

The Windows installer includes the portable Windows build of jellyfin-ffmpeg, unchanged. Its notices are in
`C:\Program Files\StroopwafelCast\third-party-programs`. The installer also includes .NET, and its licenses are in the
same folder.

The image includes these programs, unchanged. Their licenses are in `/usr/share/doc` in the container
(`docker exec stroopwafelcast cat /usr/share/doc/jellyfin-ffmpeg/README`):

- [jellyfin-ffmpeg](https://github.com/jellyfin/jellyfin-ffmpeg) (GPL-3.0-or-later): the portable build.
  - Its version is in `scripts/get-ffmpeg.sh`. Its source, with every library built into it, is the jellyfin-ffmpeg tag
    for that version.
  - One of those libraries is fdk-aac-stripped (AAC-LC only, under the Fraunhofer FDK AAC license), as in the ffmpeg of
    Fedora. StroopwafelCast converts radio with it.
- [libfaad2](https://github.com/knik0/faad2) 2.11 (GPL-2.0-or-later), for the sound of DAB+.
- [librtlsdr](https://gitea.osmocom.org/sdr/rtl-sdr) 2.0 (GPL-2.0-or-later).

The last two programs, and the system libraries, are Ubuntu 26.04 packages. Their sources are in the archive of Ubuntu
(`apt-get source faad2 rtl-sdr`).

## Online services

- Posters, descriptions and cast come from [TMDB](https://www.themoviedb.org/). StroopwafelCast has a built-in TMDB key.
  If Administration says "TMDB rejected the API key", get your own free key at
  [themoviedb.org](https://www.themoviedb.org/settings/api) and set it in `compose.yaml` (see
  [Optional settings](install.md#optional-settings)).
  This product uses the TMDB API but is not endorsed or certified by TMDB.
- Artist pictures and info come from MusicBrainz, Wikidata, Wikipedia (CC BY-SA, linked from each bio), Deezer and the
  Cover Art Archive.
- The **Fetch …** switch of each library turns this off for that library.
