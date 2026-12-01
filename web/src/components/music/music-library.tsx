import { useEffect, useLayoutEffect, useMemo, useRef, useState } from "react"
import { useQuery } from "@tanstack/react-query"
import { useElementScrollRestoration } from "@tanstack/react-router"
import { useVirtualizer } from "@tanstack/react-virtual"
import type {
  AlbumSummary,
  ArtistSummary,
  Library,
  TrackSummary,
} from "@/api/client"
import {
  MUSIC_SORTS,
  musicAlbumsQuery,
  musicArtistsQuery,
  musicDefaultOrder,
  musicTracksQuery,
  type MusicSort,
  type Order,
} from "@/api/queries"
import { Icon } from "@/components/icon"
import {
  activeFilters,
  FilterMenu,
  matchesMusicFilters,
  type Filters,
} from "@/components/library/library-filters"
import { useScans } from "@/components/library/use-scans"
import { AlbumCard, ArtistCard } from "@/components/music/music-cards"
import { useMusic } from "@/components/music/music-player"
import { TrackList, TrackListHeader } from "@/components/music/track-list"
import { Badge } from "@/components/ui/badge"
import { Button } from "@/components/ui/button"
import {
  DropdownMenu,
  DropdownMenuCheckboxItem,
  DropdownMenuContent,
  DropdownMenuGroup,
  DropdownMenuLabel,
  DropdownMenuRadioGroup,
  DropdownMenuRadioItem,
  DropdownMenuSeparator,
  DropdownMenuTrigger,
} from "@/components/ui/dropdown-menu"
import {
  Empty,
  EmptyContent,
  EmptyDescription,
  EmptyHeader,
  EmptyMedia,
  EmptyTitle,
} from "@/components/ui/empty"
import { Skeleton } from "@/components/ui/skeleton"
import { Spinner } from "@/components/ui/spinner"
import { plural } from "@/lib/format"
import { useCardScale, useUiScale } from "@/lib/tv/tv-mode"
import { GRID_SIZES, useGridSize, type GridSize } from "@/lib/grid-size"
import {
  AlbumIcon,
  ArrowDownIcon,
  ArrowUpIcon,
  ArtistIcon,
  FilterIcon,
  MusicIcon,
  PlayIcon,
  ShuffleIcon,
  SongsIcon,
  SortIcon,
} from "@/lib/icons"
import { ToolbarGlyph } from "@/components/tv/button-glyph"

export type MusicView = "albums" | "artists" | "songs"

export type MusicSearch = Filters & {
  view?: MusicView
  musicSort?: MusicSort
  order?: Order
  /** Artists: also the ones who are only on others' albums. */
  all?: boolean
}

const SORT_LABELS: Record<MusicSort, string> = {
  title: "Title",
  artist: "Artist",
  year: "Year",
  dateAdded: "Date added",
  plays: "Plays",
}

/** The sorts each view offers (artists by name, date added or plays; albums have no plays). */
const VIEW_SORTS: Record<MusicView, MusicSort[]> = {
  albums: ["title", "artist", "year", "dateAdded"],
  artists: ["title", "dateAdded"],
  songs: ["title", "artist", "year", "dateAdded", "plays"],
}

const collator = new Intl.Collator(undefined, {
  sensitivity: "base",
  numeric: true,
})

function sorted<T>(
  items: T[],
  sort: MusicSort,
  order: Order,
  key: (item: T, sort: MusicSort) => string | number | null
) {
  const out = [...items].sort((a, b) => {
    const x = key(a, sort)
    const y = key(b, sort)
    if (x == null && y == null) return 0
    if (x == null) return 1
    if (y == null) return -1
    return typeof x === "number" && typeof y === "number"
      ? x - y
      : collator.compare(String(x), String(y))
  })
  return order === "desc" ? out.reverse() : out
}

/** What a name sorts by: without leading punctuation or "The" ("Weird Al" under W, The Score under S), like the server's. */
const sortName = (name: string) =>
  name.replace(/^[^\p{L}\p{N}]+/u, "").replace(/^the\s+/i, "")

const albumKey = (a: AlbumSummary, s: MusicSort) =>
  s === "artist"
    ? `${sortName(a.artist.name)}\u0000${a.year ?? 0}\u0000${sortName(a.title)}`
    : s === "year"
      ? a.year
      : s === "dateAdded"
        ? a.dateAdded
        : sortName(a.title)
const artistKey = (a: ArtistSummary, s: MusicSort) =>
  s === "dateAdded" ? a.dateAdded : sortName(a.name)
const trackKey = (t: TrackSummary, s: MusicSort) =>
  s === "artist"
    ? `${sortName(t.artists[0]?.name ?? "")}\u0000${sortName(t.albumTitle)}\u0000${t.discNumber ?? 1}\u0000${String(t.trackNumber ?? 999).padStart(3, "0")}`
    : s === "year"
      ? t.year
      : s === "dateAdded"
        ? t.dateAdded
        : s === "plays"
          ? t.playCount
          : sortName(t.title)

/** The router keeps this scroller's position per history entry, so Back returns to the same spot. */
const SCROLL_ID = "music-library"

/**
 * A music library: its albums (square covers), artists (round) or songs (a table), filtered and sorted here over the
 * whole lists, with Play and Shuffle for what's shown. Filters, sort and view live in the URL.
 */
export function MusicLibrary({
  library,
  search,
  onSearch,
}: {
  library: Library
  search: MusicSearch
  onSearch: (next: Partial<MusicSearch>) => void
}) {
  const view = search.view ?? "albums"
  const sort = VIEW_SORTS[view].includes(search.musicSort ?? "title")
    ? (search.musicSort ?? (view === "albums" ? "artist" : "title"))
    : "title"
  const order = search.order ?? musicDefaultOrder(sort)
  const filters: Filters = {
    favorites: search.favorites,
    genres: search.genres,
    decades: search.decades,
  }
  const music = useMusic()
  const scans = useScans({ idleMs: 30_000 })
  const scanning =
    scans.data?.scans.some((s) => s.libraryId === library.id) ?? false
  const albums = useQuery({
    ...musicAlbumsQuery(library.id),
    enabled: view === "albums",
  })
  const artists = useQuery({
    ...musicArtistsQuery(library.id),
    enabled: view === "artists",
  })
  // Play and Shuffle need the songs in every view.
  const tracks = useQuery(musicTracksQuery(library.id))
  const [gridSize, setGridSize] = useGridSize()
  const scale = useCardScale()
  const [scrollEl, setScrollEl] = useState<HTMLDivElement | null>(null)

  const filterKey = JSON.stringify([
    library.id,
    view,
    sort,
    order,
    filters,
    search.all,
  ])
  const lastKey = useRef(filterKey)
  useEffect(() => {
    if (lastKey.current === filterKey) return
    lastKey.current = filterKey
    scrollEl?.scrollTo({ top: 0 })
  }, [filterKey, scrollEl])

  const shownAlbums = useMemo(
    () =>
      albums.data
        ? sorted(
            albums.data.filter((a) => matchesMusicFilters(a, filters)),
            sort,
            order,
            albumKey
          )
        : undefined,
    // eslint-disable-next-line react-hooks/exhaustive-deps -- filterKey covers the filters
    [albums.data, filterKey]
  )
  const shownArtists = useMemo(
    () =>
      artists.data
        ? sorted(
            artists.data.filter(
              (a) =>
                (search.all || a.albumCount > 0) &&
                (!filters.favorites || a.isFavorite)
            ),
            sort,
            order,
            artistKey
          )
        : undefined,
    // eslint-disable-next-line react-hooks/exhaustive-deps -- filterKey covers the filters
    [artists.data, filterKey]
  )
  const shownTracks = useMemo(
    () =>
      tracks.data
        ? sorted(
            tracks.data.filter((t) => matchesMusicFilters(t, filters)),
            sort,
            order,
            trackKey
          )
        : undefined,
    // eslint-disable-next-line react-hooks/exhaustive-deps -- filterKey covers the filters
    [tracks.data, filterKey]
  )

  // What Play and Shuffle play: the songs of what's shown, in its order.
  const playable = useMemo(() => {
    if (!tracks.data) return []
    if (view === "songs") return shownTracks ?? []
    const order = view === "albums" ? shownAlbums?.map((a) => a.id) : null
    const artistIds =
      view === "artists" ? new Set(shownArtists?.map((a) => a.id)) : null
    // The songs of the albums or artists shown (those are filtered already).
    const filtered = tracks.data
    if (order) {
      const rank = new Map(order.map((id, i) => [id, i]))
      return filtered
        .filter((t) => rank.has(t.albumId))
        .sort(
          (a, b) =>
            rank.get(a.albumId)! - rank.get(b.albumId)! ||
            (a.discNumber ?? 1) - (b.discNumber ?? 1) ||
            (a.trackNumber ?? 999) - (b.trackNumber ?? 999)
        )
    }
    return filtered.filter(
      (t) =>
        t.artists.some((a) => artistIds?.has(a.id)) ||
        artistIds?.has(t.albumArtist.id)
    )
    // eslint-disable-next-line react-hooks/exhaustive-deps -- filterKey covers the filters
  }, [tracks.data, shownTracks, shownAlbums, shownArtists, view, filterKey])

  const pending =
    view === "albums"
      ? albums.isPending
      : view === "artists"
        ? artists.isPending
        : tracks.isPending
  const all =
    view === "albums"
      ? albums.data
      : view === "artists"
        ? artists.data
        : tracks.data
  const shown =
    view === "albums"
      ? shownAlbums
      : view === "artists"
        ? shownArtists
        : shownTracks
  const total =
    view === "artists"
      ? (artists.data?.filter((a) => search.all || a.albumCount > 0).length ??
        0)
      : (all?.length ?? 0)
  const count = shown?.length ?? 0
  const filtered = activeFilters(filters) > 0
  const noun =
    view === "albums" ? "album" : view === "artists" ? "artist" : "song"

  return (
    <div className="flex h-[calc(100svh-2.5rem-var(--player-bar-h,env(safe-area-inset-bottom)))] flex-col">
      <div className="flex h-10 shrink-0 items-center gap-2 border-b px-4">
        <h1 className="truncate text-sm font-semibold">{library.name}</h1>
        <span className="hidden text-xs whitespace-nowrap text-muted-foreground tabular-nums sm:inline">
          {pending
            ? ""
            : filtered
              ? `${count} of ${plural(total, noun)}`
              : plural(total, noun)}
        </span>
        {scanning && (
          <Badge variant="secondary" className="gap-1">
            <Spinner className="size-3" />
            <span className="hidden sm:inline">Scanning…</span>
          </Badge>
        )}
        <div className="ml-auto flex items-center gap-1.5" data-tv-toolbar>
          <ToolbarGlyph />
          <Button
            size="sm"
            variant="outline"
            disabled={!playable.length}
            onClick={() => music.play(playable)}
            data-testid="music-play-all"
          >
            <Icon icon={PlayIcon} data-icon="inline-start" />
            <span className="hidden sm:inline">Play</span>
          </Button>
          <Button
            size="sm"
            variant="outline"
            disabled={!playable.length}
            onClick={() => music.play(playable, null, { shuffle: true })}
            data-testid="music-shuffle-all"
          >
            <Icon icon={ShuffleIcon} data-icon="inline-start" />
            <span className="hidden sm:inline">Shuffle</span>
          </Button>
          {view === "artists" ? (
            <ArtistFilterMenu
              favorites={!!filters.favorites}
              all={!!search.all}
              onChange={(next) => onSearch(next)}
            />
          ) : (
            <FilterMenu
              items={(view === "albums" ? albums.data : tracks.data) ?? []}
              filters={filters}
              played={false}
              onChange={(next) =>
                onSearch({
                  favorites: next.favorites,
                  genres: next.genres,
                  decades: next.decades,
                })
              }
            />
          )}
          <SortMenu
            sorts={VIEW_SORTS[view]}
            sort={sort}
            order={order}
            onChange={(nextSort, nextOrder) =>
              onSearch({
                musicSort: nextSort,
                order:
                  nextOrder === musicDefaultOrder(nextSort)
                    ? undefined
                    : nextOrder,
              })
            }
          />
          <ViewMenu
            view={view}
            size={gridSize}
            onView={(v) =>
              onSearch({
                view: v === "albums" ? undefined : v,
                musicSort: undefined,
                order: undefined,
              })
            }
            onSize={setGridSize}
          />
        </div>
      </div>
      <div
        ref={setScrollEl}
        className="min-h-0 flex-1 overflow-auto"
        data-testid="library-scroll"
        data-scroll-restoration-id={SCROLL_ID}
      >
        {pending ? (
          <div className="grid grid-cols-[repeat(auto-fill,minmax(10rem,1fr))] gap-x-3 gap-y-4 p-4">
            {Array.from({ length: 12 }, (_, i) => (
              <div key={i} className="flex flex-col gap-1">
                <Skeleton className="aspect-square w-full" />
                <Skeleton className="h-3 w-3/4" />
              </div>
            ))}
          </div>
        ) : total === 0 ? (
          <Empty className="h-full">
            <EmptyHeader>
              <EmptyMedia variant="icon">
                <Icon icon={MusicIcon} />
              </EmptyMedia>
              <EmptyTitle>
                {scanning ? "Scanning…" : `No ${noun}s yet`}
              </EmptyTitle>
              <EmptyDescription>
                {scanning
                  ? "Music appears here as it's found."
                  : library.lastScanAt
                    ? `Nothing was found in ${library.paths.join(", ")}.`
                    : "This library hasn't been scanned yet."}
              </EmptyDescription>
            </EmptyHeader>
          </Empty>
        ) : count === 0 ? (
          <Empty className="h-full">
            <EmptyHeader>
              <EmptyMedia variant="icon">
                <Icon icon={FilterIcon} />
              </EmptyMedia>
              <EmptyTitle>No {noun}s match these filters</EmptyTitle>
            </EmptyHeader>
            <EmptyContent>
              <Button
                size="sm"
                variant="outline"
                onClick={() =>
                  onSearch({
                    favorites: undefined,
                    genres: undefined,
                    decades: undefined,
                  })
                }
              >
                Clear filters
              </Button>
            </EmptyContent>
          </Empty>
        ) : view === "songs" ? (
          <>
            <TrackListHeader
              columns={SONG_COLUMNS}
              className="sticky top-0 z-10 bg-background"
            />
            <TrackList
              tracks={shownTracks!}
              columns={SONG_COLUMNS}
              scrollEl={scrollEl}
              scrollId={SCROLL_ID}
            />
          </>
        ) : (
          <CardGrid
            count={count}
            scrollEl={scrollEl}
            minCard={GRID_SIZES[gridSize] * scale}
            textHeight={view === "artists" ? 40 : 36}
            render={(i, width) =>
              view === "albums" ? (
                <AlbumCard
                  key={shownAlbums![i].id}
                  album={shownAlbums![i]}
                  width={width}
                />
              ) : (
                <ArtistCard
                  key={shownArtists![i].id}
                  artist={shownArtists![i]}
                  width={width}
                />
              )
            }
          />
        )}
      </div>
    </div>
  )
}

const SONG_COLUMNS = {
  number: "none",
  album: true,
  year: true,
  plays: true,
} as const

const GAP_X = 12
const GAP_Y = 16
const PAD = 16

/** Square cards in rows; only the rows on screen are rendered. */
function CardGrid({
  count,
  scrollEl,
  minCard,
  textHeight,
  render,
}: {
  count: number
  scrollEl: HTMLDivElement | null
  minCard: number
  textHeight: number
  render: (index: number, width: number) => React.ReactNode
}) {
  const [width, setWidth] = useState(0)
  useLayoutEffect(() => {
    if (!scrollEl) return
    setWidth(scrollEl.clientWidth)
    const observer = new ResizeObserver(([entry]) =>
      setWidth(entry.contentRect.width)
    )
    observer.observe(scrollEl)
    return () => observer.disconnect()
  }, [scrollEl])
  const saved = useElementScrollRestoration({ id: SCROLL_ID })
  // The TV layout's rem sizes are larger: its gaps, padding and text too.
  const scale = useUiScale()
  const [pad, gapX, gapY] = [PAD * scale, GAP_X * scale, GAP_Y * scale]
  const inner = Math.max(0, width - pad * 2)
  const columns = Math.max(1, Math.floor((inner + gapX) / (minCard + gapX)))
  const cardWidth = (inner - gapX * (columns - 1)) / columns
  const rowHeight = Math.round(cardWidth + textHeight * scale + gapY)
  // eslint-disable-next-line react-hooks/incompatible-library -- TanStack Virtual returns fresh functions each render by design
  const virtualizer = useVirtualizer({
    count: Math.ceil(count / columns),
    getScrollElement: () => scrollEl,
    estimateSize: () => rowHeight,
    initialOffset: saved?.scrollY,
    overscan: 3,
    paddingStart: pad,
    paddingEnd: pad,
  })
  useLayoutEffect(() => virtualizer.measure(), [rowHeight, virtualizer])
  const restored = useRef(false)
  useLayoutEffect(() => {
    if (restored.current || width === 0 || !scrollEl) return
    restored.current = true
    if (saved?.scrollY) scrollEl.scrollTop = saved.scrollY
  }, [width, scrollEl, saved])
  if (width === 0) return null
  return (
    <div className="relative" style={{ height: virtualizer.getTotalSize() }}>
      {virtualizer.getVirtualItems().map((row) => (
        <div
          key={row.key}
          // TV mode: the page starts on the first card.
          data-tv-autofocus={row.index === 0 || undefined}
          className="absolute inset-x-0 grid px-4"
          style={{
            top: row.start,
            height: rowHeight - gapY,
            gridTemplateColumns: `repeat(${columns}, minmax(0, 1fr))`,
            columnGap: gapX,
          }}
        >
          {Array.from(
            { length: Math.min(columns, count - row.index * columns) },
            (_, i) => render(row.index * columns + i, cardWidth)
          )}
        </div>
      ))}
    </div>
  )
}

function ArtistFilterMenu({
  favorites,
  all,
  onChange,
}: {
  favorites: boolean
  all: boolean
  onChange: (next: Partial<MusicSearch>) => void
}) {
  return (
    <DropdownMenu>
      <DropdownMenuTrigger
        render={
          <Button
            size="sm"
            variant={favorites || all ? "secondary" : "outline"}
            aria-label="Filter"
          />
        }
      >
        <Icon icon={FilterIcon} data-icon="inline-start" />
        <span className="hidden sm:inline">Filter</span>
      </DropdownMenuTrigger>
      <DropdownMenuContent align="end" className="w-56">
        <DropdownMenuGroup>
          <DropdownMenuCheckboxItem
            checked={favorites}
            onCheckedChange={(on) => onChange({ favorites: on || undefined })}
          >
            Favourites
          </DropdownMenuCheckboxItem>
          <DropdownMenuCheckboxItem
            checked={all}
            onCheckedChange={(on) => onChange({ all: on || undefined })}
          >
            Also artists only on others' albums
          </DropdownMenuCheckboxItem>
        </DropdownMenuGroup>
      </DropdownMenuContent>
    </DropdownMenu>
  )
}

function SortMenu({
  sorts,
  sort,
  order,
  onChange,
}: {
  sorts: MusicSort[]
  sort: MusicSort
  order: Order
  onChange: (sort: MusicSort, order: Order) => void
}) {
  return (
    <DropdownMenu>
      <DropdownMenuTrigger
        render={<Button size="sm" variant="outline" aria-label="Sort" />}
      >
        <Icon icon={SortIcon} data-icon="inline-start" />
        <span className="hidden sm:inline">{SORT_LABELS[sort]}</span>
        <Icon
          icon={order === "asc" ? ArrowUpIcon : ArrowDownIcon}
          className="hidden sm:block"
        />
      </DropdownMenuTrigger>
      <DropdownMenuContent align="end" className="w-40">
        <DropdownMenuGroup>
          <DropdownMenuLabel>Sort by</DropdownMenuLabel>
          <DropdownMenuRadioGroup
            value={sort}
            onValueChange={(v) =>
              onChange(v as MusicSort, musicDefaultOrder(v as MusicSort))
            }
          >
            {MUSIC_SORTS.filter((s) => sorts.includes(s)).map((s) => (
              <DropdownMenuRadioItem key={s} value={s}>
                {SORT_LABELS[s]}
              </DropdownMenuRadioItem>
            ))}
          </DropdownMenuRadioGroup>
        </DropdownMenuGroup>
        <DropdownMenuSeparator />
        <DropdownMenuGroup>
          <DropdownMenuRadioGroup
            value={order}
            onValueChange={(v) => onChange(sort, v as Order)}
          >
            <DropdownMenuRadioItem value="asc">Ascending</DropdownMenuRadioItem>
            <DropdownMenuRadioItem value="desc">
              Descending
            </DropdownMenuRadioItem>
          </DropdownMenuRadioGroup>
        </DropdownMenuGroup>
      </DropdownMenuContent>
    </DropdownMenu>
  )
}

const SIZE_LABELS: Record<GridSize, string> = {
  small: "Small",
  medium: "Medium",
  large: "Large",
}

function ViewMenu({
  view,
  size,
  onView,
  onSize,
}: {
  view: MusicView
  size: GridSize
  onView: (view: MusicView) => void
  onSize: (size: GridSize) => void
}) {
  return (
    <DropdownMenu>
      <DropdownMenuTrigger
        render={
          <Button
            size="icon-sm"
            variant="outline"
            aria-label="View"
            data-testid="music-view"
          />
        }
      >
        <Icon
          icon={
            view === "albums"
              ? AlbumIcon
              : view === "artists"
                ? ArtistIcon
                : SongsIcon
          }
        />
      </DropdownMenuTrigger>
      <DropdownMenuContent align="end" className="w-40">
        <DropdownMenuGroup>
          <DropdownMenuLabel>Show</DropdownMenuLabel>
          <DropdownMenuRadioGroup
            value={view}
            onValueChange={(v) => onView(v as MusicView)}
          >
            <DropdownMenuRadioItem value="albums">Albums</DropdownMenuRadioItem>
            <DropdownMenuRadioItem value="artists">
              Artists
            </DropdownMenuRadioItem>
            <DropdownMenuRadioItem value="songs">Songs</DropdownMenuRadioItem>
          </DropdownMenuRadioGroup>
        </DropdownMenuGroup>
        <DropdownMenuSeparator />
        <DropdownMenuGroup>
          <DropdownMenuLabel>Cover size</DropdownMenuLabel>
          <DropdownMenuRadioGroup
            value={size}
            onValueChange={(v) => onSize(v as GridSize)}
          >
            {(Object.keys(GRID_SIZES) as GridSize[]).map((s) => (
              <DropdownMenuRadioItem
                key={s}
                value={s}
                disabled={view === "songs"}
              >
                {SIZE_LABELS[s]}
              </DropdownMenuRadioItem>
            ))}
          </DropdownMenuRadioGroup>
        </DropdownMenuGroup>
      </DropdownMenuContent>
    </DropdownMenu>
  )
}
