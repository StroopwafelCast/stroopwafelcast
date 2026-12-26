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

## Outgoing requests

A server on the internet can send us on to another address: with a redirect, a link in a playlist, or a name that it
points at our network. So a hacked TV provider could reach the router or a camera at home through this server.
`OutgoingGuard` stops that for every client of `IHttpClientFactory`, also one that is added later.

- **What counts** is the address that is connected to, after the name is looked up. A name that changes after a check
  does not help. `HomeAddresses` says what is at home: private, loopback, link-local and CGNAT addresses, and the /64 of
  the server's own public IPv6 addresses. In a container with a bridge network that last part is not known.
- **Exceptions:** `request.MayGoHome()` marks a request for an address that an administrator chose. Never use it for an
  address that another server gave. These have it:
  - the sign-in provider, because it already decides who signs in,
  - Jellyfin, Emby and Plex servers during an import, and an LRCLIB at an address of one's own,
  - a service that points elsewhere in the settings, such as `MusicInfo:MusicBrainzUrl` (no mark: the guard reads the settings),
  - the sources at home, see below.
- **Connections** for the two kinds of requests are kept apart, so a request never gets the open connection of another.
- **A client with settings of its own** passes them through `Guarded` in `Program`. Do not register a bare
  `SocketsHttpHandler`.
- **Size:** an answer over 64 MB is cut off. The `livetv`, `livetv-stream` and `radio-stream` clients have no limit here,
  because their callers have their own.
- **A proxy** that the system is set to (`https_proxy`) decides itself where a request goes. The guard does not see it.

### Sources at home

A playlist, account, tvheadend server or guide at home may lead to other addresses at home: its channels, logos and
guide. One on the internet never may.

- `SourceHome` looks at the address when an administrator saves the source, and `AtHome` on the row keeps the answer. A
  provider that points its name at our network later stays on the internet. The source then shows the error, and an
  administrator can save it again when it did move home.
- A file on the server counts as at home, because an administrator put it there. That is also the way for a playlist from
  the internet that names devices at home.
- Sources from before this was kept have no answer yet. `LiveTvRefreshService` looks them up at startup, and every
  minute until each name is found.
- A logo or a programme's picture at home is fetched only when a source at home names it (`IRemoteImageLogins`).
- A guide that a playlist on the internet names is not suggested when its address is at home.

### ffmpeg

ffmpeg opens its own connections for an HLS stream, and a playlist can name segments and keys anywhere. `OutgoingProxy`
is a small HTTP proxy on 127.0.0.1 that ffmpeg gets as `-http_proxy`. It connects through the same guard, and answers
403 for an address at home. Sources at home do without it. Give its `Arguments` to every ffmpeg and ffprobe that opens
an address itself.
