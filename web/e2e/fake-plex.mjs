// A tiny stand-in for plex.tv and a Plex server at once, for the headless walkthrough's import (scripts/e2e.sh).
// plex.tv: a PIN sign-in (its /auth page approves the PIN and goes on to forwardUrl, like app.plex.tv), the account
// "Admin", one owned server whose first connection is dead (the next one is this fake), a friend "John" with his own
// token (shared_servers) and a Plex Home member "Kid" with a PIN. The server answers by token: Admin played a film
// that isn't here; John is halfway through Example Show S02E01 and rated Big Buck 5 stars.
//   PORT=5195 MEDIA=/path/to/media node e2e/fake-plex.mjs
import { statSync } from "node:fs"
import { createServer } from "node:http"
import { join } from "node:path"

const port = Number(process.env.PORT ?? 5195)
const media = process.env.MEDIA ?? ""
const OWNER = "e2e-plex-owner"
const JOHN = "e2e-plex-john"
const MACHINE = "e2e-plex-server"
const PLAYED_AT = 1778958196 // 2026-05-16 19:03:16 UTC
let approved = false

const size = (relative) => {
  try {
    return statSync(join(media, relative)).size
  } catch {
    return 0
  }
}

const item = (key, type, title, relative, state = {}, extra = {}) => ({
  ratingKey: key,
  type,
  title,
  guid: `plex://${type}/${key}`,
  Guid: [],
  lastViewedAt: state.viewCount || state.viewOffset ? PLAYED_AT : undefined,
  Media: relative ? [{ Part: [{ file: `/data/${relative}`, size: size(relative) }] }] : undefined,
  ...state,
  ...extra,
})

const show = item("show", "show", "Example Show", null, {}, { Location: [{ path: "/data/Series/Example Show" }] })
const data = {
  [OWNER]: {
    "1/1": [item("gone", "movie", "Gone Film", "Films/Gone Film (1999)/Gone Film.mkv", { viewCount: 1 }, { year: 1999 })],
    "2/2": [show],
  },
  [JOHN]: {
    "1/1": [item("bb", "movie", "Big Buck", "Films/Big Buck (2008)/Big Buck (2008).mkv", { userRating: 10 }, { year: 2008 })],
    "2/2": [show],
    "2/4": [
      item("s2e1", "episode", "Season Two", "Series/Example Show/Season 2/Example.Show.S02E01.720p.WEB-DL.x264.mkv",
        { viewOffset: 8000 }, { grandparentRatingKey: "show", grandparentTitle: "Example Show", parentIndex: 2, index: 1 }),
    ],
  },
}

const AUTH_PAGE = `<!doctype html><meta charset="utf-8"><title>Fake Plex sign-in</title><p>Signing in…</p><script>
const q = new URLSearchParams(location.hash.slice(2))
fetch("/approve?code=" + encodeURIComponent(q.get("code"))).then(() => location.replace(q.get("forwardUrl")))
</script>`

function plexTv(req, url, token) {
  const path = url.pathname
  if (req.method === "POST" && path === "/api/v2/pins") {
    approved = false
    return { id: 1, code: "e2ecode", expiresIn: 900, authToken: null }
  }
  if (path === "/api/v2/pins/1") return { id: 1, code: "e2ecode", authToken: approved ? OWNER : null }
  if (path === "/approve") {
    approved = url.searchParams.get("code") === "e2ecode"
    return {}
  }
  if (req.method === "DELETE" && path === "/api/v2/users/signout") return 204
  if (token !== OWNER) return 401
  if (path === "/api/v2/user") return { id: 1, uuid: "u1", username: "admin", title: "Admin" }
  if (path === "/api/v2/resources")
    return [
      {
        name: "E2E Plex",
        product: "Plex Media Server",
        productVersion: "1.43.5.11079-b3b13e506",
        clientIdentifier: MACHINE,
        provides: "server",
        accessToken: OWNER,
        owned: true,
        presence: true,
        connections: [
          { protocol: "http", address: "127.0.0.1", port: 9, uri: "http://127.0.0.1:9", local: true, relay: false, IPv6: false },
          { protocol: "http", address: "localhost", port, uri: `http://localhost:${port}`, local: true, relay: false, IPv6: false },
        ],
      },
    ]
  if (path === `/api/servers/${MACHINE}/shared_servers`)
    return { xml: `<MediaContainer size="1"><SharedServer id="11" username="John" userID="2" accessToken="${JOHN}"/></MediaContainer>` }
  if (path === "/api/v2/home/users")
    return {
      users: [
        { id: 1, uuid: "u1", title: "Admin", admin: true, protected: false },
        { id: 3, uuid: "u3", title: "Kid", admin: false, protected: true },
      ],
    }
  return 404
}

function server(url, token) {
  const path = url.pathname
  if (path === "/identity") return { MediaContainer: { size: 0, machineIdentifier: MACHINE, version: "1.43.5.11079-b3b13e506" } }
  const own = data[token]
  if (!own) return 401
  if (path === "/") return { MediaContainer: { friendlyName: "E2E Plex", version: "1.43.5.11079-b3b13e506", machineIdentifier: MACHINE } }
  if (path === "/library/sections")
    return {
      MediaContainer: {
        Directory: [
          { key: "1", type: "movie", title: "Movies", Location: [{ path: "/data/Films" }] },
          { key: "2", type: "show", title: "TV Shows", Location: [{ path: "/data/Series" }] },
        ],
      },
    }
  const all = path.match(/^\/library\/sections\/(\d+)\/all$/)
  if (all) {
    const list = own[`${all[1]}/${url.searchParams.get("type")}`] ?? []
    const start = Number(url.searchParams.get("X-Plex-Container-Start") ?? 0)
    const count = Number(url.searchParams.get("X-Plex-Container-Size") ?? 50)
    const page = list.slice(start, start + count)
    return { MediaContainer: { size: page.length, totalSize: list.length, Metadata: page } }
  }
  return 404
}

createServer((req, res) => {
  const url = new URL(req.url, "http://localhost")
  if (url.pathname === "/auth") {
    res.writeHead(200, { "Content-Type": "text/html" }).end(AUTH_PAGE)
    return
  }
  const token = req.headers["x-plex-token"]
  const plexTvPath = url.pathname.startsWith("/api/") || url.pathname === "/approve"
  const result = plexTvPath ? plexTv(req, url, token) : server(url, token)
  if (typeof result === "number") {
    res.writeHead(result).end()
    return
  }
  if (result.xml) {
    res.writeHead(200, { "Content-Type": "application/xml" }).end(result.xml)
    return
  }
  res.writeHead(200, { "Content-Type": "application/json" }).end(JSON.stringify(result))
}).listen(port, () => console.log(`fake Plex on ${port}`))
