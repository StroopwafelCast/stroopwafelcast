# Open-source parts

StroopwafelCast is free software under the
[GNU General Public License, version 3 or later](https://github.com/StroopwafelCast/stroopwafelcast/blob/main/LICENSE).
The source is on [GitHub](https://github.com/StroopwafelCast/stroopwafelcast).

Everything StroopwafelCast includes, with each license, is listed in the app under About → **Open-source licenses**.

Music tags are read with [ATL.NET](https://github.com/Zeugma440/atldotnet) (MIT), part of StroopwafelCast itself.

The Windows installer includes jellyfin-ffmpeg's portable Windows build, unchanged, with its notices in
`C:\Program Files\StroopwafelCast\third-party-programs`, and .NET, whose licenses are there too.

The image includes these programs, unchanged. Their licenses are in the container's `/usr/share/doc`
(`docker exec stroopwafelcast cat /usr/share/doc/jellyfin-ffmpeg/README`):

- [jellyfin-ffmpeg](https://github.com/jellyfin/jellyfin-ffmpeg) (GPL-3.0-or-later): the portable build; its version
  is in `scripts/get-ffmpeg.sh`, and its source, with every library built into it, is jellyfin-ffmpeg's tag for that
  version. One of those libraries is fdk-aac-stripped (AAC-LC only, under the Fraunhofer FDK AAC license), as in
  Fedora's own ffmpeg; StroopwafelCast doesn't use it.
- welle-cli from [welle.io](https://github.com/AlbrechtL/welle.io) 2.7 (GPL-2.0-or-later).
- [librtlsdr](https://gitea.osmocom.org/sdr/rtl-sdr) 2.0 (GPL-2.0-or-later).

The last two, and the system libraries, are Ubuntu 26.04 packages; their sources are in Ubuntu's archive
(`apt-get source welle.io rtl-sdr`).

## Online services

- Posters, descriptions and cast come from [TMDB](https://www.themoviedb.org/). StroopwafelCast has a TMDB key built
  in. If Administration ever says "TMDB rejected the API key", get your own free key at
  [themoviedb.org](https://www.themoviedb.org/settings/api) and set it in `compose.yaml` (see
  [Optional settings](install.md#optional-settings)).
  This product uses the TMDB API but is not endorsed or certified by TMDB.
- Artist pictures and info come from MusicBrainz, Wikidata, Wikipedia (CC BY-SA, linked from each bio), Deezer and the
  Cover Art Archive.
- Each library's **Fetch …** switch turns this off for that library.
