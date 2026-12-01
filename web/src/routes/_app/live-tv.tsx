import { useEffect, useMemo, useRef, useState } from "react"
import { useQuery } from "@tanstack/react-query"
import { createFileRoute, Link, useNavigate } from "@tanstack/react-router"
import type { GuideProgramme, LiveChannel } from "@/api/client"
import {
  liveChannelsQuery,
  liveGuideQuery,
  programmeQuery,
} from "@/api/queries"
import { Icon } from "@/components/icon"
import { ChannelLogo, programmeProgress } from "@/components/live/channel-logo"
import { FavoriteButton, useFavoriteChannel } from "@/components/live/favorites"
import {
  RecordButton,
  RecordDot,
  RecordGlyph,
  type RecordTarget,
  SeriesButton,
  SeriesGlyph,
  useRecordAction,
  useSeriesAction,
} from "@/components/live/recording-actions"
import { RecordingsView } from "@/components/live/recordings"
import { FAVORITES, groupLabel, inGroup } from "@/components/live/groups"
import { ProgrammeArt, useNow } from "@/components/live/programme-art"
import { Button } from "@/components/ui/button"
import {
  ContextMenu,
  ContextMenuContent,
  ContextMenuItem,
  ContextMenuTrigger,
} from "@/components/ui/context-menu"
import {
  Empty,
  EmptyDescription,
  EmptyHeader,
  EmptyMedia,
  EmptyTitle,
} from "@/components/ui/empty"
import {
  Popover,
  PopoverContent,
  PopoverTrigger,
} from "@/components/ui/popover"
import {
  Select,
  SelectContent,
  SelectItem,
  SelectTrigger,
  SelectValue,
} from "@/components/ui/select"
import { Skeleton } from "@/components/ui/skeleton"
import { Tabs, TabsList, TabsTrigger } from "@/components/ui/tabs"
import { formatDayName, formatTimeOfDay } from "@/lib/format"
import {
  ChevronLeftIcon,
  ChevronRightIcon,
  LiveTvIcon,
  PlayIcon,
  FavouriteIcon,
} from "@/lib/icons"
import { useMe } from "@/lib/use-me"
import { cn } from "@/lib/utils"
import { useUiScale } from "@/lib/tv/tv-mode"
import { ToolbarGlyph } from "@/components/tv/button-glyph"

type View = "channels" | "guide" | "recordings"
type Search = { view?: View; group?: string; day?: number }

export const Route = createFileRoute("/_app/live-tv")({
  validateSearch: (search: Record<string, unknown>): Search => ({
    view:
      search.view === "guide" || search.view === "recordings"
        ? search.view
        : undefined,
    group: typeof search.group === "string" ? search.group : undefined,
    day:
      typeof search.day === "number" && search.day > 0 && search.day < 8
        ? search.day
        : undefined,
  }),
  loader: ({ context }) => {
    void context.queryClient.prefetchQuery(liveChannelsQuery())
  },
  component: LiveTvPage,
})

function LiveTvPage() {
  const { view = "channels", group, day = 0 } = Route.useSearch()
  const navigate = useNavigate({ from: Route.fullPath })
  const channels = useQuery(liveChannelsQuery())
  const me = useMe()
  const groups = useMemo(
    () => [
      ...new Set(
        (channels.data ?? [])
          .map((c) => c.group)
          .filter((g): g is string => !!g)
      ),
    ],
    [channels.data]
  )
  const hasFavorites = (channels.data ?? []).some((c) => c.favorite)
  const shown = inGroup(channels.data ?? [], group)

  return (
    <div className="flex h-[calc(100svh-2.5rem-var(--player-bar-h,env(safe-area-inset-bottom)))] flex-col">
      <Tabs
        value={view}
        onValueChange={(value) =>
          void navigate({
            search: (s) => ({
              ...s,
              view:
                value === "guide" || value === "recordings"
                  ? (value as View)
                  : undefined,
            }),
            replace: true,
          })
        }
        className="gap-0"
      >
        <div
          className="flex h-10 shrink-0 items-center gap-2 border-b px-4 sm:gap-3"
          // TV mode: out of the D-pad's way; a left stick click goes here.
          data-tv-toolbar
        >
          <h1 className="shrink-0 text-sm font-semibold whitespace-nowrap">
            Live TV
          </h1>
          <ToolbarGlyph />
          <TabsList variant="line" className="h-10">
            <TabsTrigger value="channels">Channels</TabsTrigger>
            <TabsTrigger value="guide">Guide</TabsTrigger>
            <TabsTrigger value="recordings">Recordings</TabsTrigger>
          </TabsList>
          {view !== "recordings" &&
            (groups.length > 1 || hasFavorites || group === FAVORITES) && (
              <Select
                value={group ?? "all"}
                onValueChange={(value) =>
                  void navigate({
                    search: (s) => ({
                      ...s,
                      group: value === "all" ? undefined : (value as string),
                    }),
                    replace: true,
                  })
                }
              >
                <SelectTrigger
                  size="sm"
                  className="ml-auto w-32 min-w-0 sm:w-40"
                  aria-label="Group"
                >
                  <SelectValue>{(v: string) => groupLabel(v)}</SelectValue>
                </SelectTrigger>
                <SelectContent>
                  <SelectItem value="all">All groups</SelectItem>
                  {(hasFavorites || group === FAVORITES) && (
                    <SelectItem value={FAVORITES}>Favourites</SelectItem>
                  )}
                  {groups.map((g) => (
                    <SelectItem key={g} value={g}>
                      {g}
                    </SelectItem>
                  ))}
                </SelectContent>
              </Select>
            )}
        </div>
      </Tabs>

      {view === "recordings" ? (
        <RecordingsView />
      ) : channels.isPending ? (
        <div className="flex flex-col gap-1 p-4">
          {Array.from({ length: 6 }, (_, i) => (
            <Skeleton key={i} className="h-9" />
          ))}
        </div>
      ) : shown.length === 0 && group === FAVORITES ? (
        <Empty className="h-full">
          <EmptyHeader>
            <EmptyMedia variant="icon">
              <Icon icon={FavouriteIcon} />
            </EmptyMedia>
            <EmptyTitle>No favourites</EmptyTitle>
            <EmptyDescription>
              Add a channel with its heart, in the list or while watching it.
            </EmptyDescription>
          </EmptyHeader>
        </Empty>
      ) : shown.length === 0 ? (
        <Empty className="h-full">
          <EmptyHeader>
            <EmptyMedia variant="icon">
              <Icon icon={LiveTvIcon} />
            </EmptyMedia>
            <EmptyTitle>No channels yet</EmptyTitle>
            <EmptyDescription>
              {me.isAdmin ? (
                <>
                  Add a TV tuner or an M3U playlist (and an XMLTV guide) in{" "}
                  <Link
                    to="/admin"
                    search={{ tab: "livetv" }}
                    className="underline"
                  >
                    Administration → Live TV
                  </Link>
                  .
                </>
              ) : (
                "An administrator can add a TV tuner or an M3U playlist in Administration."
              )}
            </EmptyDescription>
          </EmptyHeader>
        </Empty>
      ) : view === "guide" ? (
        <Guide
          channels={shown}
          day={day}
          onDay={(d) =>
            void navigate({
              search: (s) => ({ ...s, day: d || undefined }),
              replace: true,
            })
          }
        />
      ) : (
        <ChannelList channels={shown} />
      )}
    </div>
  )
}

// ---- Channels ----------------------------------------------------------------------------------------------------

function ChannelList({ channels }: { channels: LiveChannel[] }) {
  const now = useNow()
  const { group } = Route.useSearch()
  const favorite = useFavoriteChannel()
  return (
    <ul
      className="min-h-0 flex-1 overflow-y-auto"
      aria-label="Channels"
      data-testid="channel-list"
    >
      {channels.map((c) => {
        const progress = c.now ? programmeProgress(c.now, now) : null
        return (
          <ContextMenu key={c.id}>
            <ContextMenuTrigger
              render={
                <li className="flex items-center border-b transition-colors hover:bg-muted/50" />
              }
            >
              <Link
                to="/live/$channelId"
                params={{ channelId: c.id }}
                search={{ group }}
                className="grid min-w-0 flex-1 grid-cols-[1.5rem_3.5rem_minmax(0,1fr)] items-center gap-3 py-1.5 pl-4 text-xs md:grid-cols-[2rem_3.5rem_minmax(0,12rem)_minmax(0,28rem)_minmax(0,1fr)]"
              >
                <span className="text-right text-muted-foreground tabular-nums">
                  {c.number}
                </span>
                <ChannelLogo
                  channel={c}
                  className="h-7 w-14 bg-muted dark:bg-white/10"
                />
                {/* Phones: the name above what's on; wider: their own columns. */}
                <span className="flex min-w-0 flex-col gap-0.5 md:contents">
                  <span className="truncate font-medium">{c.name}</span>
                  <span className="flex min-w-0 flex-col gap-1">
                    <span className="flex min-w-0 items-baseline gap-2">
                      {c.now?.recording && (
                        <RecordDot
                          recording={c.now.recording}
                          className="self-center"
                        />
                      )}
                      <span className="truncate">
                        {c.now?.title ??
                          (c.hasGuide
                            ? "Nothing in the guide now"
                            : "No guide")}
                      </span>
                      {c.now && (
                        <span className="shrink-0 text-[0.6875rem] text-muted-foreground tabular-nums">
                          until {formatTimeOfDay(c.now.end)}
                        </span>
                      )}
                    </span>
                    {progress !== null && (
                      <span className="h-0.5 max-w-80 overflow-hidden rounded-full bg-muted">
                        <span
                          className="block h-full bg-primary"
                          style={{ width: `${progress * 100}%` }}
                        />
                      </span>
                    )}
                  </span>
                </span>
                <span className="hidden truncate text-muted-foreground md:block">
                  {c.next && (
                    <>
                      <span className="tabular-nums">
                        {formatTimeOfDay(c.next.start)}
                      </span>{" "}
                      {c.next.title}
                    </>
                  )}
                </span>
              </Link>
              <FavoriteButton
                favorite={c.favorite}
                name={c.name}
                onToggle={() =>
                  favorite.mutate({ id: c.id, favorite: !c.favorite })
                }
                className="mx-2 shrink-0"
              />
            </ContextMenuTrigger>
            <ContextMenuContent className="w-48">
              <ProgrammeMenuItems
                programme={c.now ?? null}
                channel={c}
                current
              />
            </ContextMenuContent>
          </ContextMenu>
        )
      })}
    </ul>
  )
}

// ---- Guide -------------------------------------------------------------------------------------------------------

const ROW = 40
const HOUR_MS = 3_600_000

function startOfDay(offset: number) {
  const d = new Date()
  d.setHours(0, 0, 0, 0)
  d.setDate(d.getDate() + offset)
  return d
}

/**
 * Channels down, time across in 30-minute columns, for one local day. One scroll area in both directions with a
 * sticky time row and channel column (the one place with visible scrollbars: the ScrollRow rule in docs/ui-rules.md is for rows).
 */
function Guide({
  channels,
  day,
  onDay,
}: {
  channels: LiveChannel[]
  day: number
  onDay: (day: number) => void
}) {
  const now = useNow()
  const { group } = Route.useSearch()
  const scroller = useRef<HTMLDivElement>(null)
  const [narrow, setNarrow] = useState(
    () => window.matchMedia("(max-width: 640px)").matches
  )
  useEffect(() => {
    const query = window.matchMedia("(max-width: 640px)")
    const onChange = () => setNarrow(query.matches)
    query.addEventListener("change", onChange)
    return () => query.removeEventListener("change", onChange)
  }, [])
  // The TV layout's rem sizes are larger: the guide's too.
  const scale = useUiScale()
  const pxPerMinute = (narrow ? 4 : 6) * scale
  const labelWidth = (narrow ? 56 : 160) * scale
  const dayStart = startOfDay(day)
  const dayEnd = startOfDay(day + 1)
  const width = ((dayEnd.getTime() - dayStart.getTime()) / 60_000) * pxPerMinute
  const x = (time: number) =>
    ((time - dayStart.getTime()) / 60_000) * pxPerMinute

  const guide = useQuery(
    liveGuideQuery(dayStart.toISOString(), dayEnd.toISOString())
  )
  const visible = new Set(channels.map((c) => c.id))
  const byChannel = useMemo(() => {
    const map = new Map<string, GuideProgramme[]>()
    for (const p of guide.data?.programmes ?? []) {
      const list = map.get(p.channelId) ?? []
      list.push(p)
      map.set(p.channelId, list)
    }
    return map
  }, [guide.data])

  // Days the guide covers, from today.
  const coverageEnd = guide.data?.coverageEnd
    ? new Date(guide.data.coverageEnd).getTime()
    : null
  const days = Array.from({ length: 7 }, (_, i) => i).filter(
    (i) =>
      i === 0 ||
      i === day ||
      (coverageEnd !== null && startOfDay(i).getTime() < coverageEnd)
  )

  // Open at half an hour before now's time of day, on any day.
  const time = new Date(now)
  const scrollTo = (time.getHours() * 60 + time.getMinutes() - 30) * pxPerMinute
  useEffect(() => {
    scroller.current?.scrollTo({
      left: Math.max(0, scrollTo),
      behavior: "instant",
    })
    // eslint-disable-next-line react-hooks/exhaustive-deps -- on a new day or scale only, not every tick
  }, [day, pxPerMinute])

  const scrollBy = (hours: number) =>
    scroller.current?.scrollBy({
      left: hours * 60 * pxPerMinute,
      behavior: "instant",
    })
  const showNow = now >= dayStart.getTime() && now < dayEnd.getTime()

  return (
    <div className="flex min-h-0 flex-1 flex-col">
      <div
        className="flex h-9 shrink-0 items-center gap-1 border-b px-3"
        data-tv-toolbar
      >
        {days.map((d) => (
          <Button
            key={d}
            variant={d === day ? "secondary" : "ghost"}
            size="sm"
            onClick={() => onDay(d)}
          >
            {formatDayName(startOfDay(d))}
          </Button>
        ))}
        <div className="ml-auto flex items-center gap-1">
          <Button
            variant="ghost"
            size="icon-sm"
            aria-label="Earlier"
            onClick={() => scrollBy(-2)}
          >
            <Icon icon={ChevronLeftIcon} />
          </Button>
          <Button
            variant="ghost"
            size="sm"
            onClick={() => {
              if (day !== 0) onDay(0)
              else
                scroller.current?.scrollTo({
                  left: Math.max(0, scrollTo),
                  behavior: "instant",
                })
            }}
          >
            Now
          </Button>
          <Button
            variant="ghost"
            size="icon-sm"
            aria-label="Later"
            onClick={() => scrollBy(2)}
          >
            <Icon icon={ChevronRightIcon} />
          </Button>
        </div>
      </div>

      <div
        ref={scroller}
        className="relative min-h-0 flex-1 overflow-auto"
        data-testid="guide"
      >
        <div className="relative" style={{ width: labelWidth + width }}>
          {/* Time row */}
          <div className="sticky top-0 z-[2] flex h-7 border-b bg-background">
            <div
              className="sticky left-0 z-[3] h-7 shrink-0 border-r bg-background"
              style={{ width: labelWidth }}
            />
            {Array.from({ length: 48 }, (_, i) => (
              <div
                key={i}
                className="shrink-0 border-l px-1.5 text-[0.6875rem] leading-7 text-muted-foreground tabular-nums"
                style={{ width: 30 * pxPerMinute }}
              >
                {formatTimeOfDay(
                  new Date(dayStart.getTime() + (i * HOUR_MS) / 2)
                )}
              </div>
            ))}
          </div>

          {channels.map((c) => (
            <div
              key={c.id}
              className="relative flex border-b"
              style={{ height: ROW * scale }}
            >
              <Link
                to="/live/$channelId"
                params={{ channelId: c.id }}
                search={{ group }}
                aria-label={`Watch ${c.name}`}
                className="sticky left-0 z-[1] flex shrink-0 items-center gap-2 border-r bg-background px-2 transition-colors hover:bg-muted"
                style={{ width: labelWidth }}
              >
                <ChannelLogo
                  channel={c}
                  className="h-6 w-10 bg-muted dark:bg-white/10"
                />
                {!narrow && (
                  <span className="flex min-w-0 flex-col">
                    <span className="truncate text-xs font-medium">
                      {c.name}
                    </span>
                    <span className="flex items-center gap-1 text-[0.625rem] text-muted-foreground tabular-nums">
                      {c.number}
                      {c.favorite && (
                        <Icon
                          icon={FavouriteIcon}
                          className="size-2.5 fill-current text-red-500"
                          aria-label="Favourite"
                        />
                      )}
                    </span>
                  </span>
                )}
              </Link>
              <div className="relative" style={{ width }}>
                {(byChannel.get(c.id) ?? []).map((p) => {
                  const start = Math.max(0, x(new Date(p.start).getTime()))
                  const end = Math.min(width, x(new Date(p.end).getTime()))
                  if (end - start < 1) return null
                  const past = new Date(p.end).getTime() <= now
                  const current = !past && new Date(p.start).getTime() <= now
                  return (
                    <ProgrammeCell
                      key={p.id}
                      programme={p}
                      channel={c}
                      left={start}
                      width={end - start}
                      past={past}
                      current={current}
                    />
                  )
                })}
                {c.hasGuide === false && (
                  <div
                    className="sticky flex h-full w-48 items-center px-2 text-[0.6875rem] text-muted-foreground"
                    style={{ left: labelWidth }}
                  >
                    No guide
                  </div>
                )}
              </div>
            </div>
          ))}

          {showNow && (
            <div
              aria-hidden
              data-testid="now-line"
              className="pointer-events-none absolute top-0 bottom-0 z-[1] w-0.5 bg-primary"
              style={{ left: labelWidth + x(now) }}
            />
          )}
        </div>
        {guide.isPending && visible.size > 0 && (
          <div className="pointer-events-none absolute inset-x-0 top-7 p-4 text-center text-xs text-muted-foreground">
            Loading the guide…
          </div>
        )}
      </div>
    </div>
  )
}

function ProgrammeCell({
  programme: p,
  channel,
  left,
  width,
  past,
  current,
}: {
  programme: GuideProgramme
  channel: LiveChannel
  left: number
  width: number
  past: boolean
  current: boolean
}) {
  const [open, setOpen] = useState(false)
  // Right-click (long-press on touch): Watch and Record without opening the details.
  const menu = current || (!past && channel.kind !== "Unsupported")
  const trigger = (
    <PopoverTrigger
      render={
        <button
          type="button"
          data-testid="guide-programme"
          className={cn(
            "absolute inset-y-0.5 flex flex-col justify-center overflow-hidden rounded-sm border px-1.5 text-left transition-colors",
            current
              ? "border-primary/40 bg-primary/15 hover:bg-primary/25"
              : "bg-muted/40 hover:bg-muted",
            past && "text-muted-foreground"
          )}
          style={{ left: left + 1, width: Math.max(2, width - 2) }}
        />
      }
    >
      {width > 24 && (
        <>
          <span className="flex items-center gap-1 truncate text-xs font-medium">
            {p.recording && <RecordDot recording={p.recording} />}
            <span className="truncate">{p.title}</span>
          </span>
          <span className="truncate text-[0.625rem] text-muted-foreground tabular-nums">
            {formatTimeOfDay(p.start)}
            {p.subTitle ? ` · ${p.subTitle}` : ""}
          </span>
        </>
      )}
    </PopoverTrigger>
  )
  return (
    <Popover open={open} onOpenChange={setOpen}>
      {menu ? (
        <ContextMenu>
          <ContextMenuTrigger render={trigger} />
          <ContextMenuContent className="w-48">
            <ProgrammeMenuItems
              programme={p}
              channel={channel}
              current={current}
            />
          </ContextMenuContent>
        </ContextMenu>
      ) : (
        trigger
      )}
      <PopoverContent className="w-80 gap-2" align="start">
        {open && (
          <ProgrammeDetails programme={p} channel={channel} current={current} />
        )}
      </PopoverContent>
    </Popover>
  )
}

/** The guide block's right-click menu, mounted only while it's open (a mutation per block would add up). */
function ProgrammeMenuItems({
  programme,
  channel,
  current,
}: {
  /** The programme Record is for; null: only Watch (a channel without a guide). */
  programme: RecordTarget | null
  channel: LiveChannel
  current: boolean
}) {
  const { group } = Route.useSearch()
  const navigate = useNavigate()
  return (
    <>
      {current && (
        <ContextMenuItem
          onClick={() =>
            void navigate({
              to: "/live/$channelId",
              params: { channelId: channel.id },
              search: { group },
            })
          }
        >
          <Icon icon={PlayIcon} />
          Watch
        </ContextMenuItem>
      )}
      {programme && channel.kind !== "Unsupported" && (
        <>
          <RecordMenuItem programme={programme} channelId={channel.id} />
          <SeriesMenuItem programme={programme} channelId={channel.id} />
        </>
      )}
    </>
  )
}

function SeriesMenuItem({
  programme,
  channelId,
}: {
  programme: RecordTarget
  channelId: string
}) {
  const series = useSeriesAction(programme, channelId)
  return (
    <ContextMenuItem
      disabled={!series.mayChange}
      onClick={series.run}
      data-testid="programme-menu-series"
    >
      <SeriesGlyph active={!!series.series} />
      {series.label}
    </ContextMenuItem>
  )
}

function RecordMenuItem({
  programme,
  channelId,
}: {
  programme: RecordTarget
  channelId: string
}) {
  const record = useRecordAction(programme, channelId)
  if (!record) return null
  return (
    <ContextMenuItem
      disabled={!record.mayChange}
      onClick={record.run}
      data-testid="programme-menu-record"
    >
      <RecordGlyph recording={record.recording} />
      {record.label}
    </ContextMenuItem>
  )
}

function ProgrammeDetails({
  programme: p,
  channel,
  current,
}: {
  programme: GuideProgramme
  channel: LiveChannel
  current: boolean
}) {
  const { group } = Route.useSearch()
  const detail = useQuery(programmeQuery(p.id))
  const episode =
    p.season != null || p.episode != null
      ? `${p.season != null ? `S${String(p.season).padStart(2, "0")}` : ""}${p.episode != null ? `E${String(p.episode).padStart(2, "0")}` : ""}`
      : null
  return (
    <div className="flex flex-col gap-2" data-testid="programme-details">
      {detail.data?.hasImage && (
        <ProgrammeArt
          programme={detail.data}
          channel={channel}
          width={288}
          className="rounded-sm"
        />
      )}
      <div className="flex flex-col gap-0.5">
        <p className="text-sm font-semibold">{p.title}</p>
        {(p.subTitle || episode) && (
          <p className="text-xs text-muted-foreground">
            {[episode, p.subTitle].filter(Boolean).join(" · ")}
          </p>
        )}
        <p className="text-[0.6875rem] text-muted-foreground tabular-nums">
          {channel.name} · {formatTimeOfDay(p.start)} – {formatTimeOfDay(p.end)}
          {p.categories.length > 0 &&
            ` · ${p.categories.slice(0, 3).join(", ")}`}
        </p>
      </div>
      {detail.data?.description && (
        <p className="line-clamp-6 text-xs">{detail.data.description}</p>
      )}
      <div className="flex flex-wrap gap-1.5">
        {current && (
          <Button
            size="sm"
            nativeButton={false}
            render={
              <Link
                to="/live/$channelId"
                params={{ channelId: channel.id }}
                search={{ group }}
              />
            }
          >
            <Icon icon={PlayIcon} data-icon="inline-start" />
            Watch
          </Button>
        )}
        {channel.kind !== "Unsupported" && (
          <>
            <RecordButton programme={p} channelId={channel.id} />
            <SeriesButton programme={p} channelId={channel.id} />
          </>
        )}
      </div>
    </div>
  )
}
