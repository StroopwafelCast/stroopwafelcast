# Data from outside

The user's call (2026-12-26): every answer from another server is potentially hostile, also from TMDB, MusicBrainz or
Wikipedia, because any of them can be hacked. The same goes for what a signed-in person uploads. This file says what
the server checks, and where. New code that reads something from outside uses these parts.

## Pictures

`SafePicture.Decode` decodes every picture that the server did not make itself: uploads, TMDB, logos, guide pictures,
broadcasts, and files next to media. Do not call `SKBitmap.Decode` on such a picture.

- **Size:** a small file can hold a huge picture. A PNG of 10,000×10,000 in one colour is 400 KB, and 400 MB decoded.
  `SafePicture` reads the size from the header and refuses more than 64 megapixels. A phone's photo of 48 megapixels
  passes.
- **Scaled:** JPEG and WebP are decoded in the smallest step of 1/8 that is large enough for their use.
- **Turns:** pictures over 16 megapixels are decoded one at a time, and hold their turn until they are disposed.
  Uploads of people's own pictures are handled two at a time.

## Names and links

- **File names:** the name of a file never comes from outside. Remote pictures are named by the hash of their address.
  TMDB's names are kept only when they are one plain file name (`ImageStore.TmdbName`), else they are hashed too.
  Recordings are named after the programme, through `RecordingRules.SafeName`.
- **Links:** the address of an artist's Wikipedia page is used only when it is on that Wikipedia, because it becomes a
  link on the artist's page.

## Guides and playlists

1 MB of gzip can unpack to 1 GB, and `XmlReader` holds a whole text or attribute in memory. `XmltvReader.Limits` has the
limits, and a guide past one is refused. The reason shows on the guide in Administration, and the old programmes stay.

- **512 MB** as downloaded, **4 GB** unpacked, **4 MB** for one channel or programme, **200,000** channels.
- **Programmes in memory:** a quarter of the server's memory, between 256 MB and 1 GB. A programme outside the days that
  are imported costs only its times.
- **Playlists:** 32 MB and 300,000 channels (`M3uParser.MaxEntries`).

## Patterns

Some regular expressions take ages on a text that is made for it. `Program` gives every one of them a limit of 10
seconds (`REGEX_DEFAULT_MATCH_TIMEOUT`). Cut a text from outside to a sane length before you match it.
