import { type ReactNode, useEffect, useRef, useState } from "react"
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query"
import { Link } from "@tanstack/react-router"
import { toast } from "sonner"
import { ApiError, fetchClient, unwrap, type TrackSummary } from "@/api/client"
import { lyricsQuery } from "@/api/queries"
import { Icon } from "@/components/icon"
import { ArtistLinks } from "@/components/music/artist-links"
import { Cover } from "@/components/music/cover"
import { useMusic } from "@/components/music/music-player"
import { activeLine, type LyricLine } from "@/components/music/lyrics-lines"
import { Badge } from "@/components/ui/badge"
import { Button } from "@/components/ui/button"
import {
  Dialog,
  DialogContent,
  DialogHeader,
  DialogTitle,
} from "@/components/ui/dialog"
import { Input } from "@/components/ui/input"
import { Spinner } from "@/components/ui/spinner"
import { formatClock } from "@/lib/format"
import { CloseIcon, SearchIcon } from "@/lib/icons"
import { imageUrl } from "@/lib/images"
import { useMe } from "@/lib/use-me"
import { useTv } from "@/lib/tv/tv-mode"
import { cn } from "@/lib/utils"

/** After scrolling by hand, the lyrics stop following the song for this long. */
const FOLLOW_PAUSE_MS = 4000

/**
 * The playing song's lyrics: timed lines follow the song (the current one bright and in the middle; a click jumps
 * there), plain lyrics are text to scroll. `panel`: the desktop and TV side panel's size.
 */
export function LyricsBody({
  track,
  panel,
  className,
}: {
  track: TrackSummary
  panel?: boolean
  className?: string
}) {
  const lyrics = useQuery(lyricsQuery(track.id))
  const data = lyrics.data
  const status = (label: string, spinner?: boolean) => (
    <div
      className={cn(
        "flex flex-1 items-center justify-center gap-2 text-muted-foreground",
        "text-sm",
        className
      )}
      data-testid="lyrics-status"
    >
      {spinner && <Spinner />}
      {label}
    </div>
  )
  if (lyrics.isPending || data?.pending)
    return status("Looking for lyrics", true)
  if (lyrics.isError) return status("Lyrics couldn't be loaded")
  if (data?.instrumental) return status("Instrumental")
  if (data?.lines?.length)
    return (
      <SyncedLyrics lines={data.lines} panel={panel} className={className} />
    )
  if (data?.text)
    return (
      <div
        tabIndex={0}
        data-tv-scroll
        data-testid="lyrics-text"
        className={cn(
          "no-scrollbar min-h-0 flex-1 overflow-y-auto px-6 py-8 whitespace-pre-line outline-none",
          panel
            ? "text-base leading-relaxed font-semibold tv:text-lg"
            : "text-lg leading-relaxed font-semibold",
          className
        )}
      >
        {data.text}
      </div>
    )
  return status("No lyrics")
}

function SyncedLyrics({
  lines,
  panel,
  className,
}: {
  lines: LyricLine[]
  panel?: boolean
  className?: string
}) {
  const music = useMusic()
  const tv = useTv()
  const [active, setActive] = useState(-1)
  const listRef = useRef<HTMLDivElement>(null)
  const manualAt = useRef(0)

  // Read every frame from the element (its timeupdate comes only four times a second); a render only when the line changes.
  useEffect(() => {
    let frame = 0
    let last = -2
    const tick = () => {
      const now = activeLine(lines, music.currentTime() * 1000)
      if (now !== last) {
        last = now
        setActive(now)
      }
      frame = requestAnimationFrame(tick)
    }
    frame = requestAnimationFrame(tick)
    return () => cancelAnimationFrame(frame)
  }, [lines, music])

  // The current line a third of the way down (the lyrics start at the top until it gets there), unless someone is
  // reading elsewhere.
  useEffect(() => {
    if (Date.now() - manualAt.current < FOLLOW_PAUSE_MS) return
    const list = listRef.current
    const line = list?.querySelector<HTMLElement>(`[data-line="${active}"]`)
    if (!list) return
    list.scrollTo({
      top: line ? Math.max(0, line.offsetTop - list.clientHeight / 3) : 0,
      behavior: "instant",
    })
  }, [active])

  // TV: the D-pad starts on the current line.
  useEffect(() => {
    if (!tv) return
    const line = listRef.current?.querySelector<HTMLElement>(
      `[data-line="${Math.max(0, activeLine(lines, music.currentTime() * 1000))}"]`
    )
    line?.focus({ preventScroll: true })
    // eslint-disable-next-line react-hooks/exhaustive-deps -- once, when the lyrics show
  }, [tv, lines])

  const byHand = () => {
    manualAt.current = Date.now()
  }
  return (
    <div
      ref={listRef}
      className={cn(
        "relative no-scrollbar min-h-0 flex-1 overflow-y-auto outline-none",
        // Room below the last line, so it too can come up to the current line's place.
        "pt-6 pb-[60svh]",
        panel ? "px-6" : "px-5",
        className
      )}
      onWheel={byHand}
      onTouchMove={byHand}
      onKeyDown={byHand}
      data-tv-row
      data-testid="lyrics-lines"
    >
      {lines.map((line, i) => (
        <button
          key={i}
          type="button"
          data-line={i}
          data-tv-current={i === active || undefined}
          aria-current={i === active || undefined}
          onClick={() => {
            manualAt.current = 0
            music.seek(line.startMs / 1000)
          }}
          className={cn(
            "block w-full rounded-md py-1.5 font-semibold transition-colors outline-none hover:text-muted-foreground focus-visible:bg-accent",
            "text-left leading-snug",
            panel ? "text-xl tv:text-2xl" : "text-2xl",
            // Sung so far and now: bright (Spotify's); still to come: dim.
            i <= active ? "text-foreground" : "text-muted-foreground/60"
          )}
        >
          {line.text || "♪"}
        </button>
      ))}
    </div>
  )
}

/** The side panel's width, kept in `--lyrics-panel-w` while it's open so the page makes room for it. */
const PANEL_WIDTH = "clamp(20rem, 28vw, 28rem)"

/**
 * Desktop and TV: the song (cover, title, artists) and its lyrics in a panel on the right, between the top bar and the
 * player bar (Spotify's; on a TV only the lyrics, for room), the cover blurred behind. The page makes room for it and
 * stays usable, and it stays open while browsing. ✕, or Escape (B on a controller) from inside it, closes it.
 */
export function LyricsPanel({
  onClose,
  children,
}: {
  onClose: () => void
  /** Next to the song's title (the bar's heart). */
  children?: ReactNode
}) {
  const music = useMusic()
  const me = useMe()
  const track = music.current
  const [finding, setFinding] = useState(false)
  const panelRef = useRef<HTMLElement>(null)

  useEffect(() => {
    if (!track) onClose()
  }, [track, onClose])

  useEffect(() => {
    const root = document.documentElement
    root.style.setProperty("--lyrics-panel-w", PANEL_WIDTH)
    return () => {
      root.style.removeProperty("--lyrics-panel-w")
    }
  }, [])

  useEffect(() => {
    const onKey = (e: KeyboardEvent) => {
      if (e.key !== "Escape" || finding || e.defaultPrevented) return
      if (!panelRef.current?.contains(document.activeElement)) return
      e.preventDefault()
      onClose()
    }
    document.addEventListener("keydown", onKey)
    return () => document.removeEventListener("keydown", onKey)
  }, [onClose, finding])

  if (!track) return null
  return (
    <aside
      ref={panelRef}
      className="fixed top-10 right-0 z-20 hidden flex-col overflow-hidden border-l bg-background md:flex"
      style={{
        width: "var(--lyrics-panel-w)",
        bottom: "calc(var(--player-bar-h, 0px) + env(safe-area-inset-bottom))",
      }}
      aria-label="Lyrics"
      data-testid="lyrics-panel"
    >
      {track.cover && (
        <img
          src={imageUrl(track.cover, 300)}
          alt=""
          aria-hidden
          className="pointer-events-none absolute inset-0 size-full scale-125 object-cover opacity-25 blur-3xl"
        />
      )}
      <div className="relative flex h-12 shrink-0 items-center gap-1 pr-3 pl-6">
        <p className="min-w-0 flex-1 truncate text-xs font-medium">Lyrics</p>
        {me.isAdmin && (
          <Button
            variant="ghost"
            size="icon"
            aria-label="Find other lyrics"
            title="Find other lyrics…"
            onClick={() => setFinding(true)}
            data-testid="lyrics-find"
          >
            <Icon icon={SearchIcon} />
          </Button>
        )}
        <Button
          variant="ghost"
          size="icon"
          aria-label="Close lyrics"
          title="Close"
          onClick={onClose}
          data-testid="lyrics-close"
        >
          <Icon icon={CloseIcon} />
        </Button>
      </div>
      <div className="relative flex shrink-0 flex-col gap-4 px-6 pt-1 pb-2 tv:hidden">
        <Link
          to="/music/albums/$albumId"
          params={{ albumId: track.albumId }}
          aria-label={track.albumTitle}
          className="w-[min(100%,32svh)] self-center"
        >
          <Cover
            image={track.cover}
            title={track.albumTitle}
            width={500}
            className="aspect-square w-full rounded-md shadow-lg"
          />
        </Link>
        <div className="flex items-center gap-2">
          <div className="min-w-0 flex-1">
            <Link
              to="/music/albums/$albumId"
              params={{ albumId: track.albumId }}
              className="block truncate text-lg font-bold hover:underline"
              data-testid="lyrics-panel-title"
            >
              {track.title}
            </Link>
            <ArtistLinks
              artists={track.artists}
              className="block truncate text-sm text-muted-foreground"
            />
          </div>
          {children}
        </div>
      </div>
      <LyricsBody
        track={track}
        panel
        className="relative [mask-image:linear-gradient(transparent,black_2.5rem,black_calc(100%-2.5rem),transparent)]"
      />
      {finding && (
        <FindLyricsDialog track={track} onDone={() => setFinding(false)} />
      )}
    </aside>
  )
}

/**
 * An admin picking a song's lyrics: LRCLIB's search (prefilled with the title and artist), No lyrics, or Automatic
 * (found by themselves again).
 */
export function FindLyricsDialog({
  track,
  onDone,
}: {
  track: TrackSummary
  onDone: () => void
}) {
  const queryClient = useQueryClient()
  const [text, setText] = useState(
    `${track.title} ${track.artists[0]?.name ?? ""}`.trim()
  )
  const [query, setQuery] = useState(text)
  const results = useQuery({
    queryKey: ["lyrics-search", query],
    queryFn: () =>
      unwrap(
        fetchClient.GET("/api/music/lyrics/search", {
          params: { query: { q: query } },
        })
      ),
    enabled: query.trim().length > 0,
    retry: false,
    staleTime: 5 * 60_000,
  })
  const choose = useMutation({
    mutationFn: (body: { lrclibId: number | null; none: boolean }) =>
      unwrap(
        fetchClient.PUT("/api/music/tracks/{id}/lyrics", {
          params: { path: { id: track.id } },
          body,
        })
      ),
    onSuccess: (lyrics) => {
      queryClient.setQueryData(lyricsQuery(track.id).queryKey, lyrics)
      onDone()
    },
    onError: (e) =>
      toast.error(
        e instanceof ApiError ? e.message : "Couldn't save the lyrics"
      ),
  })
  const seconds = (track.durationTicks ?? 0) / 10_000_000
  return (
    <Dialog open onOpenChange={(o) => !o && onDone()}>
      <DialogContent className="flex max-h-[85svh] flex-col sm:max-w-lg">
        <DialogHeader>
          <DialogTitle>Lyrics for {track.title}</DialogTitle>
        </DialogHeader>
        <form
          className="flex gap-2"
          onSubmit={(e) => {
            e.preventDefault()
            setQuery(text.trim())
          }}
        >
          <Input
            value={text}
            onChange={(e) => setText(e.target.value)}
            aria-label="Search LRCLIB"
            data-testid="lyrics-search"
          />
          <Button type="submit" variant="outline">
            Search
          </Button>
        </form>
        <div className="-mx-1 min-h-0 flex-1 overflow-y-auto px-1">
          {results.isFetching ? (
            <div className="flex justify-center py-6">
              <Spinner />
            </div>
          ) : results.isError ? (
            <p className="py-6 text-center text-muted-foreground">
              {results.error instanceof ApiError
                ? results.error.message
                : "The search failed"}
            </p>
          ) : results.data?.length === 0 ? (
            <p className="py-6 text-center text-muted-foreground">
              Nothing found
            </p>
          ) : (
            <ul className="flex flex-col gap-0.5" data-testid="lyrics-results">
              {results.data?.map((r) => (
                <li key={r.lrclibId}>
                  <button
                    type="button"
                    disabled={choose.isPending}
                    onClick={() =>
                      choose.mutate({ lrclibId: r.lrclibId, none: false })
                    }
                    className="flex w-full flex-col gap-0.5 rounded-md px-2 py-1.5 text-left transition-colors hover:bg-accent focus-visible:bg-accent focus-visible:outline-none"
                  >
                    <span className="flex items-center gap-1.5">
                      <span className="min-w-0 flex-1 truncate font-medium">
                        {r.title}
                      </span>
                      {r.synced && <Badge variant="secondary">Synced</Badge>}
                      {r.instrumental && (
                        <Badge variant="secondary">Instrumental</Badge>
                      )}
                      <span
                        className={cn(
                          "text-muted-foreground tabular-nums",
                          seconds > 0 &&
                            Math.abs(r.durationSeconds - seconds) <= 2 &&
                            "text-foreground"
                        )}
                      >
                        {formatClock(r.durationSeconds)}
                      </span>
                    </span>
                    <span className="truncate text-muted-foreground">
                      {[r.artist, r.album].filter(Boolean).join(" · ")}
                    </span>
                    {r.preview && (
                      <span className="line-clamp-2 whitespace-pre-line text-muted-foreground/70">
                        {r.preview}
                      </span>
                    )}
                  </button>
                </li>
              ))}
            </ul>
          )}
        </div>
        <div className="flex justify-end gap-2">
          <Button
            variant="outline"
            disabled={choose.isPending}
            onClick={() => choose.mutate({ lrclibId: null, none: true })}
          >
            No lyrics
          </Button>
          <Button
            variant="outline"
            disabled={choose.isPending}
            onClick={() => choose.mutate({ lrclibId: null, none: false })}
          >
            Automatic
          </Button>
        </div>
      </DialogContent>
    </Dialog>
  )
}
