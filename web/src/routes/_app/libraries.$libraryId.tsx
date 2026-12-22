import { useEffect, useLayoutEffect, useMemo, useRef, useState } from "react"
import { useQuery } from "@tanstack/react-query"
import {
  createFileRoute,
  Link,
  useElementScrollRestoration,
  useNavigate,
} from "@tanstack/react-router"
import { useVirtualizer } from "@tanstack/react-virtual"
import { $api, type ItemSummary, type Library } from "@/api/client"
import {
  defaultOrder,
  itemsQuery,
  libraryCollectionsQuery,
  MUSIC_SORTS,
  SORTS,
  type MusicSort,
  type Order,
  type Sort,
} from "@/api/queries"
import { NewCollectionDialog } from "@/components/collections/collections"
import { Icon } from "@/components/icon"
import {
  activeFilters,
  FilterMenu,
  matchesFilters,
  type Filters,
} from "@/components/library/library-filters"
import { useScans } from "@/components/library/use-scans"
import { ItemContextMenu } from "@/components/media/item-context-menu"
import { PlaceholderArt } from "@/components/media/placeholder-art"
import { PlayabilityBadge } from "@/components/media/playability-badge"
import { PosterCard, posterState } from "@/components/media/poster-card"
import {
  MusicLibrary,
  type MusicSearch,
  type MusicView,
} from "@/components/music/music-library"
import { Badge } from "@/components/ui/badge"
import { Button } from "@/components/ui/button"
import {
  DropdownMenu,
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
import {
  Table,
  TableBody,
  TableCell,
  TableHead,
  TableHeader,
  TableRow,
} from "@/components/ui/table"
import { formatDate, formatRuntime, plural } from "@/lib/format"
import { useCardScale, useTv, useUiScale } from "@/lib/tv/tv-mode"
import { GRID_SIZES, useGridSize, type GridSize } from "@/lib/grid-size"
import {
  AddIcon,
  ArrowDownIcon,
  ArrowUpIcon,
  CheckIcon,
  CollectionIcon,
  FilterIcon,
  GridIcon,
  MoviesIcon,
  ShowsIcon,
  SortIcon,
  StarIcon,
  SurpriseIcon,
  TableIcon,
} from "@/lib/icons"
import { imageSrcSet, imageUrl } from "@/lib/images"
import { useMe } from "@/lib/use-me"
import { ToolbarGlyph } from "@/components/tv/button-glyph"

type View = "grid" | "table" | "collections"
type Search = Filters &
  Omit<MusicSearch, "view"> & {
    sort?: Sort
    order?: Order
    view?: View | MusicView
  }

const SORT_LABELS: Record<Sort, string> = {
  title: "Title",
  year: "Year",
  dateAdded: "Date added",
  runtime: "Runtime",
  rating: "Rating",
}

const SIZE_LABELS: Record<GridSize, string> = {
  small: "Small",
  medium: "Medium",
  large: "Large",
}

const strings = (value: unknown) =>
  Array.isArray(value) && value.every((v) => typeof v === "string")
    ? (value as string[])
    : undefined
const numbers = (value: unknown) =>
  Array.isArray(value) && value.every((v) => typeof v === "number")
    ? (value as number[])
    : undefined

export const Route = createFileRoute("/_app/libraries/$libraryId")({
  validateSearch: (search: Record<string, unknown>): Search => ({
    sort: SORTS.includes(search.sort as Sort)
      ? (search.sort as Sort)
      : undefined,
    order:
      search.order === "desc" || search.order === "asc"
        ? search.order
        : undefined,
    view:
      search.view === "table" ||
      search.view === "grid" ||
      search.view === "collections" ||
      search.view === "albums" ||
      search.view === "artists" ||
      search.view === "songs"
        ? search.view
        : undefined,
    musicSort: MUSIC_SORTS.includes(search.musicSort as MusicSort)
      ? (search.musicSort as MusicSort)
      : undefined,
    all: search.all === true ? true : undefined,
    played:
      search.played === "played" || search.played === "unplayed"
        ? search.played
        : undefined,
    favorites: search.favorites === true ? true : undefined,
    genres: strings(search.genres),
    decades: numbers(search.decades),
  }),
  // Only what the server query depends on: filters and the view work on the loaded list.
  loaderDeps: ({ search }) => ({ sort: search.sort, order: search.order }),
  loader: ({ context, params, deps }) => {
    const sort = deps.sort ?? "title"
    // A music library's lists are its own (fetched by its page).
    const libraries = context.queryClient.getQueryData(
      $api.queryOptions("get", "/api/libraries").queryKey
    ) as Library[] | undefined
    if (libraries?.find((l) => l.id === params.libraryId)?.type === "Music")
      return
    void context.queryClient.prefetchQuery(
      itemsQuery(params.libraryId, sort, deps.order ?? defaultOrder(sort))
    )
  },
  component: LibraryRoute,
})

/** A music library shows its albums, artists and songs; movies and shows their posters. */
function LibraryRoute() {
  const { libraryId } = Route.useParams()
  const search = Route.useSearch()
  const navigate = useNavigate({ from: Route.fullPath })
  const libraries = $api.useQuery("get", "/api/libraries")
  const library = libraries.data?.find((l) => l.id === libraryId)
  if (libraries.isPending) return null
  if (library?.type === "Music")
    return (
      <MusicLibrary
        library={library}
        search={{
          ...search,
          view:
            search.view === "albums" ||
            search.view === "artists" ||
            search.view === "songs"
              ? search.view
              : undefined,
        }}
        onSearch={(next) =>
          void navigate({
            search: (prev) => ({ ...prev, ...next }),
            replace: true,
          })
        }
      />
    )
  return <LibraryPage />
}

function LibraryPage() {
  const { libraryId } = Route.useParams()
  const search = Route.useSearch()
  const { sort = "title" } = search
  const tv = useTv()
  // TV mode has no table: the D-pad moves through posters.
  const view: View =
    search.view === "collections" || (search.view === "table" && !tv)
      ? search.view
      : "grid"
  const order = search.order ?? defaultOrder(sort)
  const filters: Filters = {
    played: search.played,
    favorites: search.favorites,
    genres: search.genres,
    decades: search.decades,
  }
  const navigate = useNavigate({ from: Route.fullPath })
  const me = useMe()
  const [making, setMaking] = useState(false)
  const openCollection = (id: string) =>
    void navigate({
      to: "/collections/$collectionId",
      params: { collectionId: id },
    })
  const libraries = $api.useQuery("get", "/api/libraries")
  const library = libraries.data?.find((l) => l.id === libraryId)
  // Watched folders scan by themselves when files are copied in: notice that while the page is open.
  const scans = useScans({ idleMs: 30_000 })
  const scanning =
    scans.data?.scans.some((s) => s.libraryId === libraryId) ?? false
  const items = useQuery({
    ...itemsQuery(libraryId, sort, order),
    // Keep showing the list while a new sort loads, but never another library's items under this one's name.
    placeholderData: (previous, previousQuery) =>
      (
        previousQuery?.queryKey[2] as {
          params?: { query?: { libraryId?: string } }
        }
      )?.params?.query?.libraryId === libraryId
        ? previous
        : undefined,
  })
  const [gridSize, setGridSize] = useGridSize()
  const scale = useCardScale()
  // State, not a ref: on Back the items come from the cache, so the grid mounts in the same commit as this div, and
  // a child's layout effect runs before the parent's ref is attached. The grid re-runs once the element exists.
  const [scrollEl, setScrollEl] = useState<HTMLDivElement | null>(null)

  const filterKey = JSON.stringify([libraryId, sort, order, filters])
  const lastFilterKey = useRef(filterKey)
  useEffect(() => {
    // A new sort, filter or library starts at the top; Back keeps its restored position (first render).
    if (lastFilterKey.current === filterKey) return
    lastFilterKey.current = filterKey
    scrollEl?.scrollTo({ top: 0 })
  }, [filterKey, scrollEl])

  const setSearch = (next: Partial<Search>) =>
    void navigate({ search: (prev) => ({ ...prev, ...next }), replace: true })
  const setFilters = (next: Filters) =>
    setSearch({
      played: next.played,
      favorites: next.favorites,
      genres: next.genres,
      decades: next.decades,
    })

  const all = items.data
  const shown = useMemo(
    () => all?.filter((i) => matchesFilters(i, filters)),
    // eslint-disable-next-line react-hooks/exhaustive-deps -- filters is rebuilt each render; filterKey covers it
    [all, filterKey]
  )
  const total = all?.length ?? 0
  const count = shown?.length ?? 0
  const filtered = activeFilters(filters) > 0
  const noun = library?.type === "Shows" ? "show" : "movie"

  return (
    <div className="flex h-[calc(100svh-2.5rem-var(--player-bar-h,env(safe-area-inset-bottom)))] flex-col">
      <div className="flex h-10 shrink-0 items-center gap-2 border-b px-4">
        <h1 className="truncate text-sm font-semibold">
          {library?.name ?? "Library"}
        </h1>
        <span className="hidden text-xs whitespace-nowrap text-muted-foreground tabular-nums sm:inline">
          {items.isPending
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
          {view !== "collections" && (
            <>
              <Button
                size="sm"
                variant="outline"
                aria-label="Surprise me"
                title={`A random ${noun}${filtered ? " from these filters" : ""}, unwatched first`}
                disabled={!count}
                onClick={() => {
                  // Unwatched first (a show with episodes left counts); everything when all of them are watched.
                  const pool = shown ?? []
                  const unwatched = pool.filter((i) => !i.played)
                  const from = unwatched.length ? unwatched : pool
                  const pick = from[Math.floor(Math.random() * from.length)]
                  if (pick)
                    void navigate({
                      to: "/items/$itemId",
                      params: { itemId: pick.id },
                    })
                }}
                data-testid="surprise-me"
              >
                <Icon icon={SurpriseIcon} data-icon="inline-start" />
                <span className="hidden sm:inline">Surprise me</span>
              </Button>
              <FilterMenu
                items={all ?? []}
                filters={filters}
                onChange={setFilters}
              />
              <SortMenu
                sort={sort}
                order={order}
                onChange={(nextSort, nextOrder) =>
                  setSearch({
                    sort: nextSort === "title" ? undefined : nextSort,
                    order:
                      nextOrder === defaultOrder(nextSort)
                        ? undefined
                        : nextOrder,
                  })
                }
              />
            </>
          )}
          {view === "collections" && me.isAdmin && (
            <Button size="sm" variant="outline" onClick={() => setMaking(true)}>
              <Icon icon={AddIcon} data-icon="inline-start" />
              New collection
            </Button>
          )}
          <ViewMenu
            view={view}
            collections={library?.type === "Movies"}
            size={gridSize}
            onView={(v) => setSearch({ view: v === "grid" ? undefined : v })}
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
        {view === "collections" ? (
          <CollectionGrid
            libraryId={libraryId}
            minCard={GRID_SIZES[gridSize] * scale}
            onNew={me.isAdmin ? () => setMaking(true) : undefined}
          />
        ) : items.isPending ? (
          <div className="grid grid-cols-[repeat(auto-fill,minmax(10rem,1fr))] gap-x-3 gap-y-4 p-4">
            {Array.from({ length: 12 }, (_, i) => (
              <div key={i} className="flex flex-col gap-1">
                <Skeleton className="aspect-2/3 w-full" />
                <Skeleton className="h-3 w-3/4" />
              </div>
            ))}
          </div>
        ) : total === 0 ? (
          <Empty className="h-full">
            <EmptyHeader>
              <EmptyMedia variant="icon">
                <Icon
                  icon={library?.type === "Shows" ? ShowsIcon : MoviesIcon}
                />
              </EmptyMedia>
              <EmptyTitle>
                {scanning ? "Scanning…" : `No ${noun}s yet`}
              </EmptyTitle>
              <EmptyDescription>
                {scanning
                  ? "Items appear here as they're found."
                  : library?.lastScanAt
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
                onClick={() => setFilters({})}
              >
                Clear filters
              </Button>
            </EmptyContent>
          </Empty>
        ) : view === "grid" ? (
          <PosterGrid
            items={shown!}
            scrollEl={scrollEl}
            minCard={GRID_SIZES[gridSize] * scale}
          />
        ) : (
          <ItemTable
            items={shown!}
            shows={library?.type === "Shows"}
            sort={sort}
            order={order}
            onSort={(next) =>
              setSearch({
                sort: next === "title" ? undefined : next,
                order:
                  next === sort
                    ? order === "asc"
                      ? "desc"
                      : "asc"
                    : undefined,
              })
            }
          />
        )}
      </div>
      {me.isAdmin && (
        <NewCollectionDialog
          libraryId={libraryId}
          open={making}
          onOpenChange={setMaking}
          onMade={openCollection}
        />
      )}
    </div>
  )
}

/** The router remembers this element's scroll position per history entry, so Back returns to the same spot. */
const SCROLL_ID = "library"

function SortMenu({
  sort,
  order,
  onChange,
}: {
  sort: Sort
  order: Order
  onChange: (sort: Sort, order: Order) => void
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
            onValueChange={(v) => onChange(v as Sort, defaultOrder(v as Sort))}
          >
            {SORTS.map((s) => (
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

function ViewMenu({
  view,
  collections,
  size,
  onView,
  onSize,
}: {
  view: View
  /** Movie libraries can show their TMDB collections. */
  collections: boolean
  size: GridSize
  onView: (view: View) => void
  onSize: (size: GridSize) => void
}) {
  const tv = useTv()
  return (
    <DropdownMenu>
      <DropdownMenuTrigger
        render={<Button size="icon-sm" variant="outline" aria-label="View" />}
      >
        <Icon
          icon={
            view === "grid"
              ? GridIcon
              : view === "collections"
                ? CollectionIcon
                : TableIcon
          }
        />
      </DropdownMenuTrigger>
      <DropdownMenuContent align="end" className="w-40">
        <DropdownMenuGroup>
          <DropdownMenuLabel>Layout</DropdownMenuLabel>
          <DropdownMenuRadioGroup
            value={view}
            onValueChange={(v) => onView(v as View)}
          >
            <DropdownMenuRadioItem value="grid">Grid</DropdownMenuRadioItem>
            {!tv && (
              <DropdownMenuRadioItem value="table">Table</DropdownMenuRadioItem>
            )}
            {collections && (
              <DropdownMenuRadioItem value="collections">
                Collections
              </DropdownMenuRadioItem>
            )}
          </DropdownMenuRadioGroup>
        </DropdownMenuGroup>
        <DropdownMenuSeparator />
        <DropdownMenuGroup>
          <DropdownMenuLabel>Poster size</DropdownMenuLabel>
          <DropdownMenuRadioGroup
            value={size}
            onValueChange={(v) => onSize(v as GridSize)}
          >
            {(Object.keys(GRID_SIZES) as GridSize[]).map((s) => (
              <DropdownMenuRadioItem
                key={s}
                value={s}
                disabled={view === "table"}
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

/** The library's TMDB collections (two films or more here), as posters; a card opens the collection. */
function CollectionGrid({
  libraryId,
  minCard,
  onNew,
}: {
  libraryId: string
  minCard: number
  /** Admins: make one. */
  onNew?: () => void
}) {
  const collections = useQuery(libraryCollectionsQuery(libraryId))
  if (collections.isPending)
    return (
      <div className="grid grid-cols-[repeat(auto-fill,minmax(10rem,1fr))] gap-x-3 gap-y-4 p-4">
        {Array.from({ length: 6 }, (_, i) => (
          <Skeleton key={i} className="aspect-2/3 w-full" />
        ))}
      </div>
    )
  if (!collections.data?.length)
    return (
      <Empty className="h-full">
        <EmptyHeader>
          <EmptyMedia variant="icon">
            <Icon icon={CollectionIcon} />
          </EmptyMedia>
          <EmptyTitle>No collections yet</EmptyTitle>
          <EmptyDescription>
            A movie series' collection shows here once two of its movies are in
            this library.
          </EmptyDescription>
        </EmptyHeader>
        {onNew && (
          <EmptyContent>
            <Button size="sm" variant="outline" onClick={onNew}>
              <Icon icon={AddIcon} data-icon="inline-start" />
              New collection
            </Button>
          </EmptyContent>
        )}
      </Empty>
    )
  return (
    <div
      className="grid gap-x-3 gap-y-4 p-4"
      style={{
        gridTemplateColumns: `repeat(auto-fill, minmax(${minCard}px, 1fr))`,
      }}
      data-testid="library-collections"
    >
      {collections.data.map((c) => (
        <Link
          key={c.id}
          to="/collections/$collectionId"
          params={{ collectionId: c.id }}
          className="rounded-md outline-none focus-visible:ring-2 focus-visible:ring-ring"
        >
          <PosterCard
            title={c.name}
            subtitle={`${c.count} movies`}
            imageUrl={c.poster ? imageUrl(c.poster, minCard * 1.4) : undefined}
            imageSrcSet={
              c.poster ? imageSrcSet(c.poster, minCard * 1.4) : undefined
            }
            played={c.unplayed === 0}
            unplayedCount={
              c.unplayed > 0 && c.unplayed < c.count ? c.unplayed : undefined
            }
          />
        </Link>
      ))}
    </div>
  )
}

function subtitle(item: ItemSummary) {
  if (item.kind === "Series")
    return [
      item.year,
      `${item.childCount} episode${item.childCount === 1 ? "" : "s"}`,
    ]
      .filter(Boolean)
      .join(" · ")
  return [item.year, formatRuntime(item.runtimeTicks)]
    .filter(Boolean)
    .join(" · ")
}

const GAP_X = 12
const GAP_Y = 16
const PAD = 16
const TEXT_HEIGHT = 36

/** Poster grid; only the rows on screen are rendered. */
function PosterGrid({
  items,
  scrollEl,
  minCard,
}: {
  items: ItemSummary[]
  scrollEl: HTMLDivElement | null
  minCard: number
}) {
  const [width, setWidth] = useState(0)
  useLayoutEffect(() => {
    if (!scrollEl) return
    // Measure now, so the first frame isn't empty; then follow resizes.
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
  const cardWidth =
    columns > 0 ? (inner - gapX * (columns - 1)) / columns : minCard
  const rowHeight = Math.round(cardWidth * 1.5 + TEXT_HEIGHT * scale + gapY)
  const rows = Math.ceil(items.length / columns)

  // eslint-disable-next-line react-hooks/incompatible-library -- TanStack Virtual returns fresh functions each render by design
  const virtualizer = useVirtualizer({
    count: rows,
    getScrollElement: () => scrollEl,
    estimateSize: () => rowHeight,
    initialOffset: saved?.scrollY,
    overscan: 3,
    paddingStart: pad,
    paddingEnd: pad,
  })
  useLayoutEffect(() => virtualizer.measure(), [rowHeight, virtualizer])

  // The router restores the scroll position before the grid is tall enough to scroll that far, so restore it here
  // once, right after the first sized render.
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
          {items
            .slice(row.index * columns, row.index * columns + columns)
            .map((item) => (
              <ItemContextMenu key={item.id} item={item}>
                <Link
                  to="/items/$itemId"
                  params={{ itemId: item.id }}
                  className="rounded-md outline-none focus-visible:ring-2 focus-visible:ring-ring"
                >
                  <PosterCard
                    title={item.title}
                    subtitle={subtitle(item)}
                    imageUrl={
                      item.primary
                        ? imageUrl(item.primary, cardWidth)
                        : undefined
                    }
                    imageSrcSet={
                      item.primary
                        ? imageSrcSet(item.primary, cardWidth)
                        : undefined
                    }
                    {...posterState(item)}
                    className={item.isMissing ? "opacity-50" : undefined}
                  />
                </Link>
              </ItemContextMenu>
            ))}
        </div>
      ))}
    </div>
  )
}

function ItemTable({
  items,
  shows,
  sort,
  order,
  onSort,
}: {
  items: ItemSummary[]
  shows: boolean
  sort: Sort
  order: Order
  onSort: (sort: Sort) => void
}) {
  const head = (label: string, key?: Sort, className?: string) => (
    <TableHead className={className}>
      {key ? (
        <button
          type="button"
          onClick={() => onSort(key)}
          className="-ml-1 inline-flex items-center gap-1 rounded px-1 py-0.5 hover:bg-muted"
        >
          {label}
          {sort === key && (
            <Icon
              icon={order === "asc" ? ArrowUpIcon : ArrowDownIcon}
              className="size-3"
            />
          )}
        </button>
      ) : (
        label
      )}
    </TableHead>
  )
  return (
    <Table>
      <TableHeader className="sticky top-0 z-[1] bg-[color-mix(in_oklab,var(--muted)_50%,var(--background))] shadow-[inset_0_-1px_0_var(--border)]">
        <TableRow className="hover:bg-transparent">
          {head("Title", "title", "pl-4")}
          {head("Year", "year")}
          {head("Rating", "rating")}
          {shows ? head("Episodes") : head("Runtime", "runtime")}
          {head("Genres")}
          {!shows && head("Video")}
          {!shows && head("Audio")}
          {!shows && head("Direct play")}
          {head("Played")}
          {head("Added", "dateAdded")}
        </TableRow>
      </TableHeader>
      <TableBody>
        {items.map((item) => {
          const state = posterState(item)
          return (
            <ItemContextMenu key={item.id} item={item}>
              <TableRow className={item.isMissing ? "opacity-50" : undefined}>
                <TableCell className="max-w-96 py-1 pl-4">
                  <Link
                    to="/items/$itemId"
                    params={{ itemId: item.id }}
                    className="flex items-center gap-2 hover:underline"
                  >
                    <span className="aspect-2/3 h-5 shrink-0 overflow-hidden rounded-[3px] bg-muted">
                      {item.primary ? (
                        <img
                          src={imageUrl(item.primary, 160)}
                          alt=""
                          loading="lazy"
                          className="size-full object-cover"
                        />
                      ) : (
                        <PlaceholderArt title={item.title} showTitle={false} />
                      )}
                    </span>
                    <span className="truncate font-medium">{item.title}</span>
                  </Link>
                </TableCell>
                <TableCell className="py-1 tabular-nums">{item.year}</TableCell>
                <TableCell className="py-1 tabular-nums">
                  {item.communityRating != null && (
                    <span className="inline-flex items-center gap-1">
                      <Icon icon={StarIcon} className="size-3 text-amber-400" />
                      {item.communityRating.toFixed(1)}
                    </span>
                  )}
                </TableCell>
                <TableCell className="py-1 tabular-nums">
                  {shows ? item.childCount : formatRuntime(item.runtimeTicks)}
                </TableCell>
                <TableCell className="max-w-48 truncate py-1 text-muted-foreground">
                  {item.genres.slice(0, 2).join(", ")}
                </TableCell>
                {!shows && (
                  <TableCell className="py-1 font-mono text-[0.6875rem] text-muted-foreground">
                    {[item.videoCodec, item.height && `${item.height}p`]
                      .filter(Boolean)
                      .join(" ")}
                  </TableCell>
                )}
                {!shows && (
                  <TableCell className="py-1 font-mono text-[0.6875rem] text-muted-foreground">
                    {item.audioCodec}
                  </TableCell>
                )}
                {!shows && (
                  <TableCell className="py-1">
                    <PlayabilityBadge value={item.playability} />
                  </TableCell>
                )}
                <TableCell className="py-1 text-muted-foreground tabular-nums">
                  {state.unplayedCount ? (
                    `${state.unplayedCount} left`
                  ) : state.played ? (
                    <Icon
                      icon={CheckIcon}
                      className="size-3.5 text-primary"
                      aria-label="Played"
                    />
                  ) : null}
                </TableCell>
                <TableCell className="py-1 text-muted-foreground">
                  {formatDate(item.dateAdded)}
                </TableCell>
              </TableRow>
            </ItemContextMenu>
          )
        })}
      </TableBody>
    </Table>
  )
}
