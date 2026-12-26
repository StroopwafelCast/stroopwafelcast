import { queryOptions } from "@tanstack/react-query"
import { $api, ApiError, fetchClient, unwrap } from "./client"

/**
 * Query options shared by route loaders (which prefetch on hover) and components, so both build the same cache key.
 */

export const SORTS = [
  "title",
  "year",
  "dateAdded",
  "runtime",
  "rating",
] as const
export type Sort = (typeof SORTS)[number]
export type Order = "asc" | "desc"

/** Newest/best first for dates, years and ratings; A–Z and shortest first otherwise. */
export function defaultOrder(sort: Sort): Order {
  return sort === "dateAdded" || sort === "year" || sort === "rating"
    ? "desc"
    : "asc"
}

/** A music library's sorts (its lists are sorted in the browser). */
export const MUSIC_SORTS = [
  "title",
  "artist",
  "year",
  "dateAdded",
  "plays",
] as const
export type MusicSort = (typeof MUSIC_SORTS)[number]

export function musicDefaultOrder(sort: MusicSort): Order {
  return sort === "dateAdded" || sort === "year" || sort === "plays"
    ? "desc"
    : "asc"
}

/** A music library's albums, artists or songs: whole lists, filtered and sorted in the browser. */
export function musicAlbumsQuery(libraryId: string) {
  return $api.queryOptions("get", "/api/music/{libraryId}/albums", {
    params: { path: { libraryId } },
  })
}

export function musicArtistsQuery(libraryId: string) {
  return $api.queryOptions("get", "/api/music/{libraryId}/artists", {
    params: { path: { libraryId } },
  })
}

export function musicTracksQuery(libraryId: string) {
  return $api.queryOptions("get", "/api/music/{libraryId}/tracks", {
    params: { path: { libraryId } },
  })
}

export function albumQuery(id: string) {
  return $api.queryOptions("get", "/api/music/albums/{id}", {
    params: { path: { id } },
  })
}

export function artistQuery(id: string) {
  return $api.queryOptions("get", "/api/music/artists/{id}", {
    params: { path: { id } },
  })
}

/**
 * A song's lyrics: asked when it plays (the server asks LRCLIB then, waiting a few seconds), and every 3 s while that's
 * still going. They don't change by themselves, so they stay fresh.
 */
export function lyricsQuery(trackId: string) {
  return $api.queryOptions(
    "get",
    "/api/music/tracks/{id}/lyrics",
    { params: { path: { id: trackId } } },
    {
      staleTime: 30 * 60_000,
      retry: false,
      refetchInterval: (query) => (query.state.data?.pending ? 3_000 : false),
    }
  )
}

/** The user's playlists, others' shared ones and the music folder's. */
export function playlistsQuery() {
  return $api.queryOptions("get", "/api/playlists")
}

export function playlistQuery(id: string) {
  return $api.queryOptions("get", "/api/playlists/{id}", {
    params: { path: { id } },
  })
}

/** Everything that shows a playlist, for invalidating after a change. */
export const PLAYLIST_PATHS = ["/api/playlists", "/api/playlists/{id}"] as const

/** Everything that shows a song's play count (refetched after the player counts a play). */
export const MUSIC_PATHS = [
  "/api/music/{libraryId}/albums",
  "/api/music/{libraryId}/artists",
  "/api/music/{libraryId}/tracks",
  "/api/music/albums/{id}",
  "/api/music/artists/{id}",
  "/api/playlists/{id}",
  "/api/home",
] as const

export function itemsQuery(libraryId: string, sort: Sort, order: Order) {
  return $api.queryOptions("get", "/api/items", {
    params: { query: { libraryId, sort, order } },
  })
}

export function itemQuery(id: string) {
  return $api.queryOptions("get", "/api/items/{id}", {
    params: { path: { id } },
  })
}

export function homeQuery() {
  return $api.queryOptions("get", "/api/home")
}

export function personQuery(id: string) {
  return $api.queryOptions("get", "/api/people/{id}", {
    params: { path: { id } },
  })
}

/** How to play an item: streams, codec strings, subtitles, what comes next. */
export function collectionQuery(id: string) {
  return $api.queryOptions("get", "/api/collections/{id}", {
    params: { path: { id } },
  })
}

export function libraryCollectionsQuery(id: string) {
  return $api.queryOptions("get", "/api/libraries/{id}/collections", {
    params: { path: { id } },
  })
}

/** `title`: a disc's title to play (a DVD's "1:1", a Blu-ray's "0:121"); its film when left out. */
export function playbackQuery(id: string, fileId?: string, title?: string) {
  return $api.queryOptions(
    "get",
    "/api/items/{id}/playback",
    {
      params: {
        path: { id },
        query: { ...(fileId ? { fileId } : {}), ...(title ? { title } : {}) },
      },
    },
    { staleTime: 0 }
  )
}

/**
 * A video's seek previews (a disc's `title`: "1:2"): asked again every 15 s while they're being made (asking moves the
 * video to the front of the server's pass). No content: it gets none.
 */
export function trickplayQuery(fileId: string, title?: string) {
  return $api.queryOptions(
    "get",
    "/api/files/{id}/trickplay",
    { params: { path: { id: fileId }, query: title ? { title } : {} } },
    {
      retry: false,
      refetchInterval: (query) => {
        const data = query.state.data
        if (!data) return false
        // The second round's come all at once, minutes later.
        return data.count < data.total ? 15_000 : data.finer ? 60_000 : false
      },
    }
  )
}

/**
 * An episode's intro and end credits: asked again every 15 s until the server's pass is done with it (asking moves its
 * season to the front).
 */
export function segmentsQuery(fileId: string) {
  return $api.queryOptions(
    "get",
    "/api/files/{id}/segments",
    { params: { path: { id: fileId } } },
    {
      retry: false,
      refetchInterval: (query) =>
        query.state.data && !query.state.data.complete ? 15_000 : false,
    }
  )
}

/** A DVD's program for the browser's DVD player (menus, program chains, titles); fixed for a disc copy. */
export function discQuery(fileId: string) {
  return $api.queryOptions(
    "get",
    "/api/discs/{fileId}",
    { params: { path: { fileId } } },
    { staleTime: Infinity, gcTime: 10 * 60_000 }
  )
}

/** A prepared menu cell: its picture, music and buttons (prepared on first request). */
export function discCellQuery(fileId: string, key: string) {
  return $api.queryOptions(
    "get",
    "/api/discs/{fileId}/cells/{key}",
    { params: { path: { fileId, key } } },
    { staleTime: Infinity, gcTime: 10 * 60_000, retry: 1 }
  )
}

/** Channels with what's on now and next; refreshed every minute so "now" moves on. */
export function liveChannelsQuery() {
  return $api.queryOptions(
    "get",
    "/api/livetv/channels",
    {},
    { refetchInterval: 60_000 }
  )
}

/** The guide between two instants (ISO, UTC), at most 26 hours. */
export function liveGuideQuery(from: string, to: string) {
  return $api.queryOptions("get", "/api/livetv/guide", {
    params: { query: { from, to } },
  })
}

export function programmeQuery(id: number) {
  return $api.queryOptions("get", "/api/livetv/programmes/{id}", {
    params: { path: { id } },
  })
}

/**
 * How to play a channel: fresh each time (the proxy URL carries an expiring token). `viewer` is the player's own id:
 * a tuner channel tells its viewers apart by it (who left, who zapped away).
 */
/** Play info for a channel; `convert`: this browser couldn't decode it as it is, so it plays converted from now on. */
export function livePlayQuery(id: string, viewer?: string, convert?: boolean) {
  return $api.queryOptions(
    "get",
    "/api/livetv/channels/{id}/play",
    {
      params: {
        path: { id },
        query: { viewer, convert: convert || undefined },
      },
    },
    { staleTime: 0, gcTime: 0 }
  )
}

/** The ad breaks of a playlist channel being watched (wall clock), every 5 s while the player wants them. */
export function liveBreaksQuery(id: string, enabled: boolean) {
  return $api.queryOptions(
    "get",
    "/api/livetv/channels/{id}/breaks",
    { params: { path: { id } } },
    { refetchInterval: 5000, enabled, staleTime: 0 }
  )
}

/**
 * What a channel sends while it plays, every 2 s: a TV stick's signal (the player's bars; null when it isn't playing),
 * and whether subtitles came by. `untilSubtitles`: only asked for those.
 */
export function liveSignalQuery(
  id: string,
  enabled: boolean,
  untilSubtitles: boolean
) {
  return $api.queryOptions(
    "get",
    "/api/livetv/channels/{id}/signal",
    { params: { path: { id } } },
    {
      refetchInterval: (query) =>
        untilSubtitles && query.state.data?.subtitles ? false : 2000,
      enabled,
      staleTime: 0,
    }
  )
}

export function liveSourcesQuery() {
  return $api.queryOptions("get", "/api/livetv/sources")
}

/** TV tuners on the server (admin), looked for again on every fetch: polled while the add dialog is open. */
export function tunerDevicesQuery() {
  return $api.queryOptions(
    "get",
    "/api/livetv/tuners/devices",
    {},
    { refetchInterval: 3000, staleTime: 0 }
  )
}

export function liveAdminChannelsQuery() {
  return $api.queryOptions("get", "/api/livetv/admin/channels")
}

/** Channels streaming now (admin), every 5 s. */
export function liveStreamsQuery() {
  return $api.queryOptions(
    "get",
    "/api/livetv/streams",
    {},
    { refetchInterval: 5000 }
  )
}

/** Which of Live TV and Radio the sidebar shows (only what has something to watch or listen to). */
export function navigationQuery() {
  return $api.queryOptions(
    "get",
    "/api/navigation",
    {},
    { refetchInterval: 60_000 }
  )
}

/** Radio stations, with now playing for the ones streaming; refreshed every 15 s. */
export function radioStationsQuery() {
  return $api.queryOptions(
    "get",
    "/api/radio/stations",
    {},
    { refetchInterval: 15_000 }
  )
}

/** How to play a station: fresh each time (an expiring proxy token); `viewer` is the player's own id. */
export function radioPlayQuery(id: string, viewer: string) {
  return $api.queryOptions(
    "get",
    "/api/radio/stations/{id}/play",
    { params: { path: { id }, query: { viewer } } },
    { staleTime: 0, gcTime: 0, retry: false }
  )
}

/** What the playing station says it plays (dated) and its slide, every 5 s. */
export function radioNowQuery(id: string, enabled: boolean) {
  return $api.queryOptions(
    "get",
    "/api/radio/stations/{id}/now",
    { params: { path: { id } } },
    { refetchInterval: 5000, enabled, staleTime: 0 }
  )
}

export function radioSourcesQuery() {
  return $api.queryOptions("get", "/api/radio/sources")
}

/** RTL-SDR sticks on the server (admin), looked for again on every fetch: polled while the add dialog is open. */
export function radioDevicesQuery() {
  return $api.queryOptions(
    "get",
    "/api/radio/tuners/devices",
    {},
    { refetchInterval: 3000, staleTime: 0 }
  )
}

/**
 * For what a tuner's scan found so far (admin), an error with status 404 when there is no list. The server forgets a list
 * that nobody asks for, so this goes on asking after the scan, also from a tab in the background.
 */
const scanPolling = {
  refetchInterval: (query: {
    state: { status: string; data?: { scanning: boolean } }
  }) =>
    query.state.status === "error"
      ? (false as const)
      : query.state.data?.scanning === false
        ? 60_000
        : 1000,
  refetchIntervalInBackground: true,
  staleTime: 0,
  gcTime: 0,
  retry: (failures: number, error: Error) =>
    !(error instanceof ApiError && error.status === 404) && failures < 5,
}

export function radioScanQuery(id: string) {
  return queryOptions({
    queryKey: ["radio-scan", id],
    queryFn: () =>
      unwrap(
        fetchClient.GET("/api/radio/tuners/{id}/scan", {
          params: { path: { id } },
        })
      ),
    ...scanPolling,
  })
}

export function tunerScanQuery(id: string) {
  return queryOptions({
    queryKey: ["tuner-scan", id],
    queryFn: () =>
      unwrap(
        fetchClient.GET("/api/livetv/tuners/{id}/scan", {
          params: { path: { id } },
        })
      ),
    ...scanPolling,
  })
}

/** A stick's signal while its antenna is placed. Asking keeps the server measuring, so it stops with the page. */
export function radioAntennaQuery(
  deviceKey: string,
  fm: boolean,
  dab: boolean
) {
  return queryOptions({
    queryKey: ["radio-antenna", deviceKey, fm, dab],
    queryFn: () =>
      unwrap(
        fetchClient.POST("/api/radio/tuners/antenna", {
          body: { deviceKey, fm, dab },
        })
      ),
    refetchInterval: 500,
    staleTime: 0,
    gcTime: 0,
  })
}

export function radioAdminStationsQuery() {
  return $api.queryOptions("get", "/api/radio/admin/stations")
}

/** Stations streaming now (admin), every 5 s. */
export function radioStreamsQuery() {
  return $api.queryOptions(
    "get",
    "/api/radio/streams",
    {},
    { refetchInterval: 5000 }
  )
}

/** Everything Radio shows, for invalidating after an admin change. */
export const RADIO_PATHS = [
  "/api/radio/stations",
  "/api/radio/sources",
  "/api/radio/admin/stations",
  "/api/navigation",
] as const

/** Everything Live TV shows, for invalidating after an admin change or a refresh. */
export const LIVE_TV_PATHS = [
  "/api/livetv/channels",
  "/api/livetv/guide",
  "/api/livetv/sources",
  "/api/livetv/admin/channels",
  "/api/navigation",
] as const

/** Recorded (done or failed, newest first) or scheduled (waiting or recording now); refreshed while the view is open. */
export function recordingsQuery(state: "Recorded" | "Scheduled") {
  return $api.queryOptions(
    "get",
    "/api/recordings",
    { params: { query: { state } } },
    { refetchInterval: 15_000 }
  )
}

/** The series rules (every user's: one household DVR). */
export function recordingRulesQuery() {
  return $api.queryOptions(
    "get",
    "/api/recordings/rules",
    {},
    { refetchInterval: 60_000 }
  )
}

/** The recorder's settings (admin). */
export function recorderSettingsQuery() {
  return $api.queryOptions("get", "/api/admin/recorder")
}

/** Everything that shows a recording, for invalidating after one is scheduled, stopped or deleted. */
export const RECORDING_PATHS = [
  "/api/recordings",
  "/api/recordings/rules",
  "/api/livetv/channels",
  "/api/livetv/guide",
  "/api/home",
  "/api/navigation",
] as const

export function searchQuery(q: string) {
  return $api.queryOptions("get", "/api/search", {
    params: { query: { q } },
  })
}

/** Every cached query that can hold an item's played/favourite state. */
export const USER_DATA_PATHS = [
  "/api/items",
  "/api/items/{id}",
  "/api/home",
  "/api/people/{id}",
  "/api/collections/{id}",
  "/api/libraries/{id}/collections",
  "/api/music/{libraryId}/albums",
  "/api/music/{libraryId}/artists",
  "/api/music/{libraryId}/tracks",
  "/api/music/albums/{id}",
  "/api/music/artists/{id}",
  "/api/playlists/{id}",
] as const

/** Status of a failed request: ApiError, or the problem body openapi-react-query throws. */
export function errorStatus(error: unknown): number | undefined {
  if (error && typeof error === "object" && "status" in error) {
    const status = (error as { status: unknown }).status
    return typeof status === "number" ? status : undefined
  }
  return undefined
}
