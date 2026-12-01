// A tiny stand-in for a Jellyfin server, for the headless walkthrough's import (scripts/e2e.sh). Two users: "Admin"
// and "John". John played Big Buck and the Pilot (whose path doesn't exist here: matched by the show's TMDB id and
// the episode number), is halfway through Example Show S01E02, favourited Second Movie, and played a film that isn't
// here. Paths are Jellyfin's own mount (/media/…); sizes are the real files' in MEDIA, so the file pass matches. John
// has a profile picture (a poster from MEDIA), which becomes his here. Admin signs in with "e2e admin password"
// (POST /Users/AuthenticateByName, like Jellyfin's apps); the API key works too. GET /e2e/sessions says how many
// sign-ins are still active, so the walkthrough can see the import signed out.
//   PORT=5194 MEDIA=/path/to/media node e2e/fake-jellyfin.mjs
import { readFileSync, statSync } from "node:fs"
import { createServer } from "node:http"
import { join } from "node:path"

const port = Number(process.env.PORT ?? 5194)
const media = process.env.MEDIA ?? ""
const KEY = "e2e-jellyfin-key"
const ADMIN_PASSWORD = "e2e admin password"
const PLAYED_AT = "2026-05-16T19:03:16.496Z"
// Tokens handed out by sign-ins and not signed out yet.
const tokens = new Set()
let issued = 0
// What a sign-in must say about the app: Jellyfin refuses one without its client and device.
const CLIENT =
  /^MediaBrowser Client="[^"]+", Device="[^"]+", DeviceId="[^"]+", Version="[^"]+"(?:, Token="([^"]+)")?$/

const size = (relative) => {
  try {
    return statSync(join(media, relative)).size
  } catch {
    return 0
  }
}

const item = (id, type, name, userData, relative, extra = {}) => ({
  Id: id,
  Type: type,
  Name: name,
  Path: relative ? `/media/${relative}` : null,
  ProviderIds: {},
  MediaSources:
    relative && type !== "Series"
      ? [{ Path: `/media/${relative}`, Size: size(relative) }]
      : null,
  UserData: {
    Played: false,
    PlayCount: 0,
    PlaybackPositionTicks: 0,
    IsFavorite: false,
    ...userData,
  },
  ...extra,
})
const played = { Played: true, PlayCount: 1, LastPlayedDate: PLAYED_AT }
const episode = (season, number) => ({
  SeriesId: "show",
  SeriesName: "Example Show",
  ParentIndexNumber: season,
  IndexNumber: number,
})

const show = item("show", "Series", "Example Show", {}, "Series/Example Show", {
  ProviderIds: { Tmdb: "9001" },
})
const data = {
  u1: {
    IsPlayed: [
      item("bb", "Movie", "Big Buck", played, "Films/Big Buck (2008)/Big Buck (2008).mkv", { ProductionYear: 2008 }),
    ],
    Series: [show],
  },
  u2: {
    IsPlayed: [
      item("bb", "Movie", "Big Buck", { ...played, PlayCount: 2 }, "Films/Big Buck (2008)/Big Buck (2008).mkv", { ProductionYear: 2008 }),
      item("pilot", "Episode", "Pilot", played, "Series/Example Show/S1/pilot.mkv", episode(1, 1)),
      item("gone", "Movie", "Gone Film", played, "Films/Gone Film (1999)/Gone Film.mkv", { ProductionYear: 1999 }),
    ],
    IsResumable: [
      item(
        "second-one",
        "Episode",
        "The Second One",
        { PlaybackPositionTicks: 100_000_000, PlayCount: 1, LastPlayedDate: PLAYED_AT },
        "Series/Example Show/Season 1/Example Show S01E02 - The Second One.mkv",
        episode(1, 2)
      ),
    ],
    IsFavorite: [
      item(
        "second-movie",
        "Movie",
        "Second Movie",
        { IsFavorite: true },
        "Films/Second Movie (2010)/Second.Movie.2010.1080p.BluRay.x264.mp4",
        { ProductionYear: 2010 }
      ),
    ],
    Series: [show],
  },
}

const users = [
  { Id: "u1", Name: "Admin", Policy: { IsAdministrator: true }, LastActivityDate: PLAYED_AT },
  { Id: "u2", Name: "John", Policy: { IsAdministrator: false }, LastActivityDate: PLAYED_AT, PrimaryImageTag: "e2e" },
]

function route(req, body) {
  const url = new URL(req.url, "http://localhost")
  const path = url.pathname
  if (path === "/System/Info/Public")
    return {
      ServerName: "E2E Jellyfin",
      Version: "10.11.8",
      ProductName: "Jellyfin Server",
      Id: "e2e",
    }
  if (path === "/e2e/sessions") return { active: tokens.size }
  const auth = req.headers.authorization ?? ""
  const client = CLIENT.exec(auth)
  if (req.method === "POST" && path === "/Users/AuthenticateByName") {
    if (!client || client[1]) return 400
    let credentials
    try {
      credentials = JSON.parse(body)
    } catch {
      return 400
    }
    if (credentials.Username !== "Admin" || credentials.Pw !== ADMIN_PASSWORD) return 401
    const token = `e2e-token-${++issued}`
    tokens.add(token)
    return { User: users[0], AccessToken: token, ServerId: "e2e" }
  }
  const token = client?.[1]
  if (auth !== `MediaBrowser Token="${KEY}"` && !tokens.has(token)) return 401
  if (req.method === "POST" && path === "/Sessions/Logout") {
    tokens.delete(token)
    return 204
  }
  if (path === "/System/Info") return {}
  if (path === "/Users") return users
  if (path === "/Users/u2/Images/Primary") {
    try {
      return { image: readFileSync(join(media, "Films/Big Buck (2008)/folder.jpg")) }
    } catch {
      return 404
    }
  }
  if (path === "/Library/VirtualFolders")
    return [
      { Name: "Movies", CollectionType: "movies", Locations: ["/media/Films"] },
      { Name: "Shows", CollectionType: "tvshows", Locations: ["/media/Series"] },
    ]
  if (path === "/Items") {
    const user = data[url.searchParams.get("userId")]
    if (!user) return 404
    const list =
      url.searchParams.get("IncludeItemTypes") === "Series"
        ? user.Series
        : (user[url.searchParams.get("Filters")] ?? [])
    const start = Number(url.searchParams.get("StartIndex") ?? 0)
    const limit = Number(url.searchParams.get("Limit") ?? 500)
    return { Items: list.slice(start, start + limit), TotalRecordCount: list.length }
  }
  return 404
}

createServer(async (req, res) => {
  let body = ""
  for await (const chunk of req) body += chunk
  const result = route(req, body)
  if (typeof result === "number") {
    res.writeHead(result).end()
    return
  }
  if (result.image) {
    res.writeHead(200, { "Content-Type": "image/jpeg" }).end(result.image)
    return
  }
  res.writeHead(200, { "Content-Type": "application/json" }).end(JSON.stringify(result))
}).listen(port, () => console.log(`fake Jellyfin on ${port}`))
