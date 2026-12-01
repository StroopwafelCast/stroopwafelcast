import { Fragment, useLayoutEffect, useRef, type ReactNode } from "react"
import { useSortable } from "@dnd-kit/sortable"
import { CSS } from "@dnd-kit/utilities"
import { Link, useElementScrollRestoration } from "@tanstack/react-router"
import { useVirtualizer } from "@tanstack/react-virtual"
import type { TrackSummary } from "@/api/client"
import { useIsMobile } from "@/hooks/use-mobile"
import { Icon } from "@/components/icon"
import { ArtistLinks } from "@/components/music/artist-links"
import { Cover } from "@/components/music/cover"
import { SortableRows } from "@/components/admin/sortable-rows"
import {
  MusicContextMenu,
  MusicMoreMenu,
  type MenuExtra,
} from "@/components/music/music-menus"
import { useMusic } from "@/components/music/music-player"
import { formatClock } from "@/lib/format"
import {
  DragIcon,
  FavouriteIcon,
  RemoveFromQueueIcon,
  VolumeHighIcon,
} from "@/lib/icons"
import { cn } from "@/lib/utils"
import { useUiScale } from "@/lib/tv/tv-mode"

export type TrackColumns = {
  /** The track's number on its album, its place in the list, or none (a phone shows the cover instead). */
  number: "track" | "index" | "none"
  album?: boolean
  year?: boolean
  plays?: boolean
  /** A drag handle first (a playlist its owner orders). */
  handle?: boolean
}

const ROW = 32
const PHONE_ROW = 48

function seconds(ticks: number | null) {
  return (ticks ?? 0) / 10_000_000
}

/** Desktop: cover, #, title, artist, album, year, plays, heart, time, ⋯. */
function gridColumns(columns: TrackColumns) {
  return [
    columns.handle ? "1rem" : null,
    "1.5rem",
    columns.number !== "none" ? "1.5rem" : null,
    "minmax(0,3fr)",
    "minmax(0,2fr)",
    columns.album ? "minmax(0,2fr)" : null,
    columns.year ? "3rem" : null,
    columns.plays ? "3rem" : null,
    "1.5rem",
    "3rem",
    "1.75rem",
  ]
    .filter(Boolean)
    .join(" ")
}

/** The column titles of a {@link TrackList} (desktop). */
export function TrackListHeader({
  columns,
  className,
}: {
  columns: TrackColumns
  className?: string
}) {
  return (
    <div
      className={cn(
        "hidden h-7 items-center gap-x-3 border-b px-4 text-[0.6875rem] font-medium text-muted-foreground md:grid",
        className
      )}
      style={{ gridTemplateColumns: gridColumns(columns) }}
    >
      {columns.handle && <span />}
      <span />
      {columns.number !== "none" && <span className="text-right">#</span>}
      <span>Title</span>
      <span>Artist</span>
      {columns.album && <span>Album</span>}
      {columns.year && <span>Year</span>}
      {columns.plays && <span className="text-right">Plays</span>}
      <span />
      <span className="text-right">Time</span>
      <span />
    </div>
  )
}

/**
 * Songs as compact rows: a click plays the list from that song, right-click / long-press (or ⋯) opens its menu. The
 * song playing is marked. Album pages get disc headers; long lists pass `scrollEl` and only render what's on screen.
 */
export function TrackList({
  tracks,
  columns,
  discs,
  scrollEl,
  scrollId,
}: {
  tracks: TrackSummary[]
  columns: TrackColumns
  /** Show "Disc 2" headers (an album with more than one disc). */
  discs?: boolean
  /** Virtualise against this scroller (the Songs view). */
  scrollEl?: HTMLElement | null
  scrollId?: string
}) {
  const mobile = useIsMobile()
  const rowHeight = (mobile ? PHONE_ROW : ROW) * useUiScale()
  if (scrollEl !== undefined)
    return (
      <VirtualTrackList
        tracks={tracks}
        columns={columns}
        scrollEl={scrollEl}
        rowHeight={rowHeight}
        scrollId={scrollId}
      />
    )
  return (
    <div role="list">
      {tracks.map((track, index) => {
        const disc = track.discNumber ?? 1
        const header =
          discs && (index === 0 || (tracks[index - 1].discNumber ?? 1) !== disc)
        return (
          <Fragment key={track.id}>
            {header && (
              <p className="px-4 pt-3 pb-1 text-[0.6875rem] font-medium text-muted-foreground">
                Disc {disc}
              </p>
            )}
            <TrackRow
              track={track}
              list={tracks}
              index={index}
              columns={columns}

              style={{ height: rowHeight }}
            />
          </Fragment>
        )
      })}
    </div>
  )
}

function VirtualTrackList({
  tracks,
  columns,
  scrollEl,
  rowHeight,
  scrollId,
}: {
  tracks: TrackSummary[]
  columns: TrackColumns
  scrollEl: HTMLElement | null
  rowHeight: number
  scrollId?: string
}) {
  const saved = useElementScrollRestoration({ id: scrollId ?? "none" })
  // eslint-disable-next-line react-hooks/incompatible-library -- TanStack Virtual returns fresh functions each render by design
  const virtualizer = useVirtualizer({
    count: tracks.length,
    getScrollElement: () => scrollEl,
    estimateSize: () => rowHeight,
    initialOffset: scrollId ? saved?.scrollY : undefined,
    overscan: 12,
  })
  useLayoutEffect(() => virtualizer.measure(), [rowHeight, virtualizer])
  const restored = useRef(false)
  useLayoutEffect(() => {
    if (restored.current || !scrollEl || !scrollId) return
    restored.current = true
    if (saved?.scrollY) scrollEl.scrollTop = saved.scrollY
  }, [scrollEl, saved, scrollId])
  if (!scrollEl) return null
  return (
    <div
      role="list"
      className="relative"
      style={{ height: virtualizer.getTotalSize() }}
    >
      {virtualizer.getVirtualItems().map((row) => (
        <TrackRow
          key={tracks[row.index].id}
          track={tracks[row.index]}
          list={tracks}
          index={row.index}
          columns={columns}
          className="absolute inset-x-0"
          style={{ top: row.start, height: rowHeight }}
        />
      ))}
    </div>
  )
}

function TrackRow({
  track,
  list,
  index,
  columns,
  className,
  style,
  handle,
  extra,
}: {
  track: TrackSummary
  list: TrackSummary[]
  index: number
  columns: TrackColumns
  className?: string
  style?: React.CSSProperties
  handle?: ReactNode
  extra?: MenuExtra
}) {
  const music = useMusic()
  const playing = music.current?.id === track.id
  const play = () => music.play(list, index)
  const cover = (className: string) => (
    <Cover
      image={track.cover}
      title={track.albumTitle}
      width={36}
      className={className}
    />
  )
  return (
    <MusicContextMenu
      target={{ kind: "track", track, list, index }}
      extra={extra}
    >
      <div
        role="listitem"
        tabIndex={0}
        className={cn(
          "group/track flex cursor-default items-center gap-3 px-4 text-xs outline-none select-none hover:bg-muted/60 focus-visible:bg-muted md:grid md:gap-x-3",
          track.isMissing && "opacity-50",
          className
        )}
        style={{ ...style, gridTemplateColumns: gridColumns(columns) }}
        onClick={(e) => {
          if ((e.target as HTMLElement).closest("a,button")) return
          play()
        }}
        onKeyDown={(e) => {
          if (e.key === "Enter" && e.target === e.currentTarget) play()
        }}
        data-testid="track-row"
        data-playing={playing || undefined}
      >
        {handle}
        {/* The cover; on desktop then the number (the speaker while it plays). A phone shows the cover only. */}
        {cover("size-9 md:size-6")}
        {columns.number !== "none" && (
          <span className="hidden shrink-0 justify-end text-muted-foreground tabular-nums md:flex">
            {playing ? (
              <Icon icon={VolumeHighIcon} className="size-3.5 text-primary" />
            ) : columns.number === "track" ? (
              (track.trackNumber ?? "")
            ) : (
              index + 1
            )}
          </span>
        )}
        <span className="min-w-0 flex-1 md:flex-none">
          <span
            className={cn("block truncate", playing && "text-primary")}
            title={track.title}
          >
            {track.title}
          </span>
          <span className="block truncate text-[0.6875rem] text-muted-foreground md:hidden">
            {[
              track.artists.map((a) => a.name).join(", "),
              columns.album ? track.albumTitle : null,
            ]
              .filter(Boolean)
              .join(" · ")}
          </span>
        </span>
        <ArtistLinks
          artists={track.artists}
          className="hidden truncate text-muted-foreground md:block"
        />
        {columns.album && (
          <Link
            to="/music/albums/$albumId"
            params={{ albumId: track.albumId }}
            className="hidden truncate text-muted-foreground hover:text-foreground hover:underline md:block"
          >
            {track.albumTitle}
          </Link>
        )}
        {columns.year && (
          <span className="hidden text-muted-foreground tabular-nums md:block">
            {track.year ?? ""}
          </span>
        )}
        {columns.plays && (
          <span className="hidden text-right text-muted-foreground tabular-nums md:block">
            {track.playCount || ""}
          </span>
        )}
        <span className="hidden md:block">
          {track.isFavorite && (
            <Icon
              icon={FavouriteIcon}
              className="size-3.5 fill-red-500 text-red-500"
            />
          )}
        </span>
        <span className="shrink-0 text-right text-muted-foreground tabular-nums">
          {formatClock(seconds(track.durationTicks))}
        </span>
        <MusicMoreMenu
          target={{ kind: "track", track, list, index }}
          extra={extra}
          className="-mr-1.5 shrink-0 opacity-100 md:opacity-0 md:group-focus-within/track:opacity-100 md:group-hover/track:opacity-100 md:focus-visible:opacity-100 md:aria-expanded:opacity-100"
        />
      </div>
    </MusicContextMenu>
  )
}

export function totalSeconds(tracks: TrackSummary[]) {
  return tracks.reduce((sum, t) => sum + seconds(t.durationTicks), 0)
}

/**
 * A playlist's songs: its owner drags them into order (by the handle; on a phone after a short press; Space and the
 * arrows on the keyboard) and takes them out from a song's menu. Others see a plain list.
 */
export function PlaylistTrackList({
  entries,
  columns,
  onMove,
  onRemove,
}: {
  entries: { key: string; track: TrackSummary }[]
  columns: TrackColumns
  onMove?: (key: string, after: string | null) => void
  onRemove?: (key: string) => void
}) {
  const mobile = useIsMobile()
  const tracks = entries.map((e) => e.track)
  const height = (mobile ? PHONE_ROW : ROW) * useUiScale()
  if (!onMove)
    return (
      <div role="list">
        {entries.map((e, i) => (
          <TrackRow
            key={e.key}
            track={e.track}
            list={tracks}
            index={i}
            columns={columns}
            style={{ height }}
          />
        ))}
      </div>
    )
  return (
    <SortableRows ids={entries.map((e) => e.key)} onMove={onMove}>
      <div role="list">
        {entries.map((e, i) => (
          <SortableTrackRow
            key={e.key}
            id={e.key}
            track={e.track}
            list={tracks}
            index={i}
            columns={{ ...columns, handle: true }}
            height={height}
            onRemove={onRemove ? () => onRemove(e.key) : undefined}
          />
        ))}
      </div>
    </SortableRows>
  )
}

function SortableTrackRow({
  id,
  track,
  list,
  index,
  columns,
  height,
  onRemove,
}: {
  id: string
  track: TrackSummary
  list: TrackSummary[]
  index: number
  columns: TrackColumns
  height: number
  onRemove?: () => void
}) {
  const {
    attributes,
    listeners,
    setNodeRef,
    setActivatorNodeRef,
    transform,
    transition,
    isDragging,
  } = useSortable({
    id,
    transition: { duration: 100, easing: "ease-out" },
  })
  return (
    <div
      ref={setNodeRef}
      style={{ transform: CSS.Translate.toString(transform), transition }}
      className={cn(isDragging && "relative z-10 bg-muted")}
    >
      <TrackRow
        track={track}
        list={list}
        index={index}
        columns={columns}
        style={{ height }}
        handle={
          <button
            type="button"
            ref={setActivatorNodeRef}
            {...attributes}
            {...listeners}
            aria-label={`Move ${track.title}`}
            className="flex size-5 shrink-0 cursor-grab touch-none items-center justify-center rounded-sm text-muted-foreground outline-none hover:text-foreground focus-visible:ring-2 focus-visible:ring-ring active:cursor-grabbing"
            data-testid="drag-handle"
          >
            <Icon icon={DragIcon} className="size-3.5" />
          </button>
        }
        extra={
          onRemove
            ? (Item) => (
                <Item onClick={onRemove}>
                  <Icon icon={RemoveFromQueueIcon} />
                  Remove from this playlist
                </Item>
              )
            : undefined
        }
      />
    </div>
  )
}
