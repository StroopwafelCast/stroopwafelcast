import { Fragment, useEffect, useId, useRef, useState } from "react"
import {
  useMutation,
  useQuery,
  useQueryClient,
  type QueryClient,
} from "@tanstack/react-query"
import { toast } from "sonner"
import {
  $api,
  ApiError,
  fetchClient,
  unwrap,
  type AdminChannel,
  type LiveGuideSource,
  type LivePlaylist,
  type LiveTuner,
  type SourceCheckResult,
} from "@/api/client"
import {
  LIVE_TV_PATHS,
  liveAdminChannelsQuery,
  liveSourcesQuery,
  liveStreamsQuery,
} from "@/api/queries"
import { Icon } from "@/components/icon"
import { ChannelLogo } from "@/components/live/channel-logo"
import { problemMessage } from "@/components/metadata/use-refresh-item"
import {
  movedOrder,
  SortableRow,
  SortableRows,
} from "@/components/admin/sortable-rows"
import {
  DeletedChannels,
  EditChannelDialog,
} from "@/components/admin/channel-edit"
import { TunerDialog } from "@/components/admin/tuner-dialog"
import { useResumedScan } from "@/components/admin/use-resumed-scan"
import {
  AlertDialog,
  AlertDialogAction,
  AlertDialogCancel,
  AlertDialogContent,
  AlertDialogDescription,
  AlertDialogFooter,
  AlertDialogHeader,
  AlertDialogTitle,
} from "@/components/ui/alert-dialog"
import { Badge } from "@/components/ui/badge"
import { SignalBars } from "@/components/live/signal-bars"
import { Button } from "@/components/ui/button"
import {
  Command,
  CommandEmpty,
  CommandGroup,
  CommandInput,
  CommandItem,
  CommandList,
} from "@/components/ui/command"
import {
  Dialog,
  DialogClose,
  DialogContent,
  DialogDescription,
  DialogHeader,
  DialogTitle,
} from "@/components/ui/dialog"
import {
  DropdownMenu,
  DropdownMenuContent,
  DropdownMenuItem,
  DropdownMenuTrigger,
} from "@/components/ui/dropdown-menu"
import {
  Field,
  FieldDescription,
  FieldError,
  FieldGroup,
  FieldLabel,
} from "@/components/ui/field"
import { Input } from "@/components/ui/input"
import {
  Popover,
  PopoverContent,
  PopoverTrigger,
} from "@/components/ui/popover"
import { Skeleton } from "@/components/ui/skeleton"
import { Spinner } from "@/components/ui/spinner"
import {
  Tooltip,
  TooltipContent,
  TooltipTrigger,
} from "@/components/ui/tooltip"
import {
  Table,
  TableBody,
  TableCell,
  TableHead,
  TableHeader,
  TableRow,
} from "@/components/ui/table"
import { BrowseButton } from "@/components/admin/folder-picker"
import {
  ASK_ABOVE,
  channelCount,
  GroupPicker,
} from "@/components/admin/group-picker"
import {
  accountSummary,
  expiresSoon,
  XtreamDialog,
} from "@/components/admin/xtream-dialog"
import {
  serverSummary,
  TvheadendDialog,
} from "@/components/admin/tvheadend-dialog"
import {
  firstSentence,
  formatBytes,
  formatRelative,
  plural,
} from "@/lib/format"
import {
  AddIcon,
  ArrowDownIcon,
  DeleteIcon,
  EditIcon,
  GuideIcon,
  RefreshIcon,
  TunerIcon,
} from "@/lib/icons"
import { isAbsolutePath, lastSegment } from "@/lib/paths"
import { usePlatform } from "@/lib/use-platform"
import { cn } from "@/lib/utils"
import tvheadendMark from "@/assets/tvheadend.png"

type Kind = "Playlist" | "Guide" | "Tuner"
/** What the playlist/guide dialog edits. */
type SourceKind = "Playlist" | "Guide"

function invalidateLiveTv(queryClient: QueryClient) {
  for (const path of LIVE_TV_PATHS)
    void queryClient.invalidateQueries({ queryKey: ["get", path] })
}

/** Administration → Live TV: channel sources (M3U playlists, TV tuners), XMLTV guides, and per-channel settings. */
export function LiveTvPanel() {
  const platform = usePlatform()
  const queryClient = useQueryClient()
  const sources = useQuery({
    ...liveSourcesQuery(),
    // While something refreshes, poll; once it's done, everything Live TV shows may have changed. With tuners, their
    // state (watching, signal) is refreshed every few seconds.
    refetchInterval: (query) =>
      query.state.data?.refreshing
        ? 1000
        : query.state.data?.tuners.length
          ? 5000
          : false,
  })
  const wasRefreshing = useRef(false)
  const refreshing = !!sources.data?.refreshing
  useEffect(() => {
    if (wasRefreshing.current && !refreshing) invalidateLiveTv(queryClient)
    wasRefreshing.current = refreshing
  }, [refreshing, queryClient])
  // A scan or refresh that finished while something else still runs (a tuner receives the guide right after its scan):
  // its channels are there already.
  const finished = sources.data
    ? [
        ...sources.data.tuners.map((t) => t.lastScanAt),
        ...sources.data.playlists.map((p) => p.lastRefreshAt),
      ].join()
    : null
  const lastFinished = useRef(finished)
  useEffect(() => {
    if (
      lastFinished.current !== null &&
      finished !== null &&
      finished !== lastFinished.current
    )
      invalidateLiveTv(queryClient)
    lastFinished.current = finished
  }, [finished, queryClient])

  const [dialog, setDialog] = useState<{
    kind: SourceKind
    source?: LivePlaylist | LiveGuideSource
    location?: string
  } | null>(null)
  const [removing, setRemoving] = useState<{
    kind: Kind
    id: string
    name: string
  } | null>(null)
  const [tunerDialog, setTunerDialog] = useState<{
    tuner?: LiveTuner
    scan?: boolean
  } | null>(null)
  const [resumed, endResumed] = useResumedScan("tv", !!tunerDialog)
  const resumedTuner = sources.data?.tuners.find((t) => t.id === resumed)
  const shownTuner =
    tunerDialog ?? (resumedTuner ? { tuner: resumedTuner, scan: true } : null)
  const [xtreamDialog, setXtreamDialog] = useState<{
    source?: LivePlaylist
  } | null>(null)
  const [tvheadendDialog, setTvheadendDialog] = useState<{
    source?: LivePlaylist
  } | null>(null)

  const refresh = useMutation({
    mutationFn: ({ kind, id }: { kind: Kind; id: string }) =>
      kind === "Playlist"
        ? unwrap(
            fetchClient.POST("/api/livetv/playlists/{id}/refresh", {
              params: { path: { id } },
            })
          )
        : kind === "Tuner"
          ? unwrap(
              fetchClient.POST("/api/livetv/tuners/{id}/scan", {
                params: { path: { id } },
              })
            )
          : unwrap(
              fetchClient.POST("/api/livetv/guides/{id}/refresh", {
                params: { path: { id } },
              })
            ),
    onSuccess: (_, { kind, id }) => {
      for (const path of ["/api/livetv/sources", "/api/system/tasks"])
        void queryClient.invalidateQueries({ queryKey: ["get", path] })
      const tuner = sources.data?.tuners.find((t) => t.id === id)
      if (kind === "Tuner" && tuner) setTunerDialog({ tuner, scan: true })
    },
    onError: (e, { kind }) =>
      toast.error(
        problemMessage(
          e,
          kind === "Tuner"
            ? "Couldn't start the scan"
            : "Couldn't start the refresh"
        )
      ),
  })
  const remove = useMutation({
    mutationFn: ({ kind, id }: { kind: Kind; id: string }) =>
      kind === "Playlist"
        ? unwrap(
            fetchClient.DELETE("/api/livetv/playlists/{id}", {
              params: { path: { id } },
            })
          )
        : kind === "Tuner"
          ? unwrap(
              fetchClient.DELETE("/api/livetv/tuners/{id}", {
                params: { path: { id } },
              })
            )
          : unwrap(
              fetchClient.DELETE("/api/livetv/guides/{id}", {
                params: { path: { id } },
              })
            ),
    onSuccess: () => invalidateLiveTv(queryClient),
    onError: () => toast.error("Couldn't remove it"),
    onSettled: () => setRemoving(null),
  })
  const addSuggested = useMutation({
    mutationFn: (location: string) =>
      unwrap(
        fetchClient.POST("/api/livetv/guides", {
          body: {
            name: guideName(location),
            location,
            refreshHours: null,
            sortOrder: null,
          },
        })
      ),
    onSuccess: () => invalidateLiveTv(queryClient),
    onError: (e) => toast.error(problemMessage(e, "Couldn't add the guide")),
  })

  const playlists = sources.data?.playlists ?? []
  const guides = sources.data?.guides ?? []
  const tuners = sources.data?.tuners ?? []
  const suggested = sources.data?.suggestedGuides ?? []

  return (
    <div className="flex flex-col gap-6 p-4">
      <section className="flex flex-col gap-2" aria-label="Channel sources">
        <div className="flex items-center justify-end">
          <DropdownMenu>
            <DropdownMenuTrigger
              render={<Button size="sm" className="gap-1" />}
            >
              <Icon icon={AddIcon} data-icon="inline-start" />
              Add
              <Icon icon={ArrowDownIcon} data-icon="inline-end" />
            </DropdownMenuTrigger>
            <DropdownMenuContent align="end" className="w-44">
              <DropdownMenuItem onClick={() => setDialog({ kind: "Playlist" })}>
                <Icon icon={GuideIcon} />
                M3U playlist
              </DropdownMenuItem>
              <DropdownMenuItem onClick={() => setXtreamDialog({})}>
                <Icon icon={GuideIcon} />
                Xtream Codes
              </DropdownMenuItem>
              <DropdownMenuItem onClick={() => setTvheadendDialog({})}>
                <img src={tvheadendMark} alt="" className="size-3.5 shrink-0" />
                tvheadend
              </DropdownMenuItem>
              {platform?.tvTuners && (
                <DropdownMenuItem onClick={() => setTunerDialog({})}>
                  <Icon icon={TunerIcon} />
                  TV tuner
                </DropdownMenuItem>
              )}
            </DropdownMenuContent>
          </DropdownMenu>
        </div>
        <SourceTable
          empty="No playlists or tuners yet."
          loading={sources.isPending}
          rows={[
            ...playlists.map((p): SourceRow => {
              const xtream = p.kind === "Xtream"
              const tvheadend = p.kind === "Tvheadend"
              const days = expiresSoon(p.account)
              return {
                id: p.id,
                name: p.name,
                location: xtream ? (
                  <span className="font-sans text-xs">
                    Xtream · {hostOf(p.location)}
                  </span>
                ) : tvheadend ? (
                  <span className="font-sans text-xs">
                    tvheadend · {hostOf(p.location)}
                  </span>
                ) : (
                  p.location
                ),
                locationTitle: xtream || tvheadend ? p.location : undefined,
                count: channelCount(
                  p.channelCount,
                  p.groups,
                  !!p.includedGroups
                ),
                extra:
                  [
                    xtream && p.account ? accountSummary(p.account) : null,
                    tvheadend && p.server ? serverSummary(p.server) : null,
                    p.newGroups.length
                      ? plural(p.newGroups.length, "new group")
                      : null,
                  ]
                    .filter(Boolean)
                    .join(" · ") || undefined,
                warning:
                  days === null
                    ? undefined
                    : days === 0
                      ? "Expires today"
                      : `Expires in ${plural(days, "day")}`,
                lastRefreshAt: p.lastRefreshAt,
                lastError: p.lastError,
                busy: p.refreshing ? "Refreshing…" : null,
                refreshTitle: "Refresh now",
                onRefresh: () => refresh.mutate({ kind: "Playlist", id: p.id }),
                onEdit: () =>
                  xtream
                    ? setXtreamDialog({ source: p })
                    : tvheadend
                      ? setTvheadendDialog({ source: p })
                      : setDialog({ kind: "Playlist", source: p }),
                onRemove: () =>
                  setRemoving({ kind: "Playlist", id: p.id, name: p.name }),
              }
            }),
            ...tuners.map((t): SourceRow => ({
              id: t.id,
              name: t.name,
              location: (
                <span className="flex items-center gap-1.5 font-sans text-xs">
                  <Icon icon={TunerIcon} className="size-3.5" />
                  Antenna ·{" "}
                  {plural(t.tunerCount || t.tuners.length || 1, "tuner")}
                  {!t.connected && (
                    <Badge variant="outline" data-testid="tuner-disconnected">
                      Not connected
                    </Badge>
                  )}
                </span>
              ),
              locationTitle: t.deviceName,
              count: plural(t.channelCount, "channel"),
              lastRefreshAt: t.lastScanAt,
              lastError: t.lastError,
              busy: t.scanning
                ? t.progress && t.progress.total > 0
                  ? `Scanning… ${t.progress.done}/${t.progress.total}`
                  : "Scanning…"
                : null,
              refreshTitle: "Scan for channels again",
              refreshLabel: `Scan ${t.name} again`,
              onRefresh: () => refresh.mutate({ kind: "Tuner", id: t.id }),
              onEdit: () => setTunerDialog({ tuner: t }),
              onRemove: () =>
                setRemoving({ kind: "Tuner", id: t.id, name: t.name }),
              below: showsTunerStates(t) ? <TunerStates tuner={t} /> : null,
            })),
          ]}
        />
      </section>

      <section className="flex flex-col gap-2" aria-label="Guides">
        <div className="flex items-center justify-between gap-2">
          <p className="text-xs text-muted-foreground">
            XMLTV guides (.xml or .xml.gz). Channels match a guide channel by
            their tvg-id; pick one by hand below.
          </p>
          <Button
            size="sm"
            variant="outline"
            onClick={() => setDialog({ kind: "Guide" })}
          >
            <Icon icon={AddIcon} data-icon="inline-start" />
            Add guide
          </Button>
        </div>
        {suggested.length > 0 && (
          <div
            className="flex flex-col gap-1.5 rounded-md border border-dashed p-3"
            data-testid="suggested-guides"
          >
            <p className="text-xs">
              {suggested.length === 1
                ? "Your playlist names a guide:"
                : "Your playlists name these guides:"}
            </p>
            {suggested.map((url) => (
              <div key={url} className="flex items-center gap-2">
                <span className="min-w-0 flex-1 truncate font-mono text-[0.6875rem] text-muted-foreground">
                  {url}
                </span>
                <Button
                  size="sm"
                  variant="secondary"
                  disabled={addSuggested.isPending}
                  onClick={() => addSuggested.mutate(url)}
                >
                  Add
                </Button>
              </div>
            ))}
          </div>
        )}
        <SourceTable
          empty="No guides yet."
          loading={sources.isPending}
          rows={guides.map((g): SourceRow => {
            const air = g.kind === "OverTheAir"
            // A guide from the air goes with its tuner, an Xtream account's or tvheadend server's with it.
            const owned = air || !!g.playlistId
            const fromTvheadend = playlists.some(
              (p) => p.id === g.playlistId && p.kind === "Tvheadend"
            )
            return {
              id: g.id,
              name: g.name,
              location: air ? (
                <span className="font-sans text-xs">From the broadcast</span>
              ) : g.playlistId ? (
                <span className="font-sans text-xs">
                  {fromTvheadend ? "From tvheadend" : "From the provider"}
                </span>
              ) : (
                g.location
              ),
              count: `${plural(g.channelCount, "channel")} · ${plural(g.programmeCount, "programme")}`,
              extra: g.coverageEnd
                ? `until ${new Date(g.coverageEnd).toLocaleDateString(undefined, { weekday: "short", day: "numeric", month: "short" })}`
                : undefined,
              lastRefreshAt: g.lastRefreshAt,
              lastError: g.lastError,
              busy: g.refreshing ? (air ? "Receiving…" : "Refreshing…") : null,
              refreshTitle: air ? "Receive the guide now" : "Refresh now",
              onRefresh: () => refresh.mutate({ kind: "Guide", id: g.id }),
              onEdit: owned
                ? undefined
                : () => setDialog({ kind: "Guide", source: g }),
              onRemove: owned
                ? undefined
                : () => setRemoving({ kind: "Guide", id: g.id, name: g.name }),
            }
          })}
        />
      </section>

      <ChannelsTable />

      <TunerDialog
        open={!!shownTuner}
        onOpenChange={(open) => {
          if (open) return
          setTunerDialog(null)
          endResumed()
        }}
        tuner={shownTuner?.tuner}
        scan={shownTuner?.scan}
        onChanged={() => invalidateLiveTv(queryClient)}
      />

      <XtreamDialog
        open={!!xtreamDialog}
        onOpenChange={(open) => !open && setXtreamDialog(null)}
        source={xtreamDialog?.source}
        onSaved={() => {
          setXtreamDialog(null)
          invalidateLiveTv(queryClient)
        }}
      />

      <TvheadendDialog
        open={!!tvheadendDialog}
        onOpenChange={(open) => !open && setTvheadendDialog(null)}
        source={tvheadendDialog?.source}
        onSaved={() => {
          setTvheadendDialog(null)
          invalidateLiveTv(queryClient)
        }}
      />

      <SourceDialog
        open={!!dialog}
        onOpenChange={(open) => !open && setDialog(null)}
        kind={dialog?.kind ?? "Playlist"}
        source={dialog?.source}
        onSaved={() => {
          setDialog(null)
          invalidateLiveTv(queryClient)
        }}
      />

      <AlertDialog
        open={!!removing}
        onOpenChange={(open) => !open && setRemoving(null)}
      >
        <AlertDialogContent size="sm">
          <AlertDialogHeader>
            <AlertDialogTitle>Remove {removing?.name}?</AlertDialogTitle>
            <AlertDialogDescription>
              {removing?.kind === "Playlist"
                ? "Its channels and their settings go too. The playlist itself isn't touched."
                : removing?.kind === "Tuner"
                  ? "Its channels and their guide go too. Add it again to scan for them."
                  : "Its programmes go; channels mapped to it fall back to another guide or none."}
            </AlertDialogDescription>
          </AlertDialogHeader>
          <AlertDialogFooter>
            <AlertDialogCancel>Cancel</AlertDialogCancel>
            <AlertDialogAction
              variant="destructive"
              disabled={remove.isPending}
              onClick={() => removing && remove.mutate(removing)}
            >
              {remove.isPending && <Spinner data-icon="inline-start" />}
              Remove
            </AlertDialogAction>
          </AlertDialogFooter>
        </AlertDialogContent>
      </AlertDialog>
    </div>
  )
}

/** "http://line.provider.example:8080/" → "line.provider.example:8080". */
function hostOf(location: string) {
  try {
    return new URL(location).host
  } catch {
    return location
  }
}

/** "https://i.mjh.nz/PlutoTV/us.xml.gz" → "PlutoTV us"; "…/epg_ripper_NL1.xml.gz" → "epg ripper NL1". */
function guideName(location: string) {
  // A file on the server: its name ("D:\\Guides\\epg.xml" is a URL to the browser, with scheme "d:").
  if (isAbsolutePath(location)) return lastSegment(location).slice(0, 128)
  try {
    const url = new URL(location)
    const parts = url.pathname.split("/").filter(Boolean)
    const file = (parts.pop() ?? url.host)
      .replace(/\.xml(\.gz)?$|\.gz$/i, "")
      .replace(/[_-]+/g, " ")
    const folder = parts.pop()
    return (
      (folder && file.length <= 3 ? `${folder} ${file}` : file).slice(0, 128) ||
      url.host
    )
  } catch {
    return lastSegment(location).slice(0, 128) || "Guide"
  }
}

export type SourceRow = {
  id: string
  name: string
  /** A URL or path (shown in mono), or something richer (a tuner's kind and state). */
  location: React.ReactNode
  locationTitle?: string
  count: string
  extra?: string
  /** Something to act on soon (an Xtream account that expires within a week). */
  warning?: string
  lastRefreshAt?: string | null
  lastError?: string | null
  /** While busy: "Refreshing…", "Scanning… 12/28". */
  busy: string | null
  refreshTitle: string
  refreshLabel?: string
  onRefresh: () => void
  /** A radio tuner's antenna setup. */
  onAntenna?: () => void
  onEdit?: () => void
  onRemove?: () => void
  /** A line under the row (a tuner's tuners). */
  below?: React.ReactNode
}

export function SourceTable({
  rows,
  loading,
  empty,
}: {
  rows: SourceRow[]
  loading: boolean
  empty: string
}) {
  return (
    <div className="rounded-md border">
      <Table>
        <TableHeader>
          <TableRow>
            <TableHead className="pl-4">Name</TableHead>
            <TableHead>Location</TableHead>
            <TableHead>Contents</TableHead>
            <TableHead>Refreshed</TableHead>
            <TableHead className="w-24" />
          </TableRow>
        </TableHeader>
        <TableBody>
          {loading ? (
            <TableRow>
              <TableCell colSpan={5} className="pl-4">
                <Skeleton className="h-4 w-64" />
              </TableCell>
            </TableRow>
          ) : rows.length === 0 ? (
            <TableRow>
              <TableCell colSpan={5} className="pl-4 text-muted-foreground">
                {empty}
              </TableCell>
            </TableRow>
          ) : (
            rows.map((r) => (
              <Fragment key={r.id}>
                <TableRow className={cn(r.below && "border-b-0")}>
                  <TableCell className="py-1 pl-4 font-medium">
                    {r.name}
                  </TableCell>
                  <TableCell
                    className="max-w-80 truncate py-1 font-mono text-[0.6875rem] text-muted-foreground"
                    title={
                      r.locationTitle ??
                      (typeof r.location === "string" ? r.location : undefined)
                    }
                  >
                    {r.location}
                  </TableCell>
                  <TableCell className="py-1 tabular-nums">
                    {r.count}
                    {r.extra && (
                      <span className="text-muted-foreground">
                        {" "}
                        · {r.extra}
                      </span>
                    )}
                    {r.warning && (
                      <span className="text-amber-600 dark:text-amber-400">
                        {" "}
                        · {r.warning}
                      </span>
                    )}
                  </TableCell>
                  <TableCell className="py-1">
                    {r.busy ? (
                      <span className="flex items-center gap-1.5 text-muted-foreground tabular-nums">
                        <Spinner className="size-3" /> {r.busy}
                      </span>
                    ) : r.lastError ? (
                      <Tooltip>
                        <TooltipTrigger
                          render={
                            <Badge
                              variant="destructive"
                              className="max-w-72"
                              data-testid="source-error"
                            />
                          }
                        >
                          <span className="min-w-0 truncate">
                            {firstSentence(r.lastError)}
                          </span>
                        </TooltipTrigger>
                        <TooltipContent className="block">
                          {r.lastError}
                        </TooltipContent>
                      </Tooltip>
                    ) : (
                      <span className="text-muted-foreground">
                        {r.lastRefreshAt
                          ? formatRelative(r.lastRefreshAt)
                          : "Not yet"}
                      </span>
                    )}
                  </TableCell>
                  <TableCell className="py-0.5 text-right whitespace-nowrap">
                    <Button
                      variant="ghost"
                      size="icon-sm"
                      aria-label={r.refreshLabel ?? `Refresh ${r.name}`}
                      title={r.refreshTitle}
                      disabled={!!r.busy}
                      onClick={r.onRefresh}
                    >
                      <Icon icon={RefreshIcon} />
                    </Button>
                    {r.onAntenna && (
                      <Button
                        variant="ghost"
                        size="icon-sm"
                        aria-label={`Antenna setup for ${r.name}`}
                        title="Antenna setup"
                        disabled={!!r.busy}
                        onClick={r.onAntenna}
                      >
                        <Icon icon={TunerIcon} />
                      </Button>
                    )}
                    {r.onEdit && (
                      <Button
                        variant="ghost"
                        size="icon-sm"
                        aria-label={`Edit ${r.name}`}
                        title="Edit"
                        onClick={r.onEdit}
                      >
                        <Icon icon={EditIcon} />
                      </Button>
                    )}
                    {r.onRemove && (
                      <Button
                        variant="ghost"
                        size="icon-sm"
                        aria-label={`Remove ${r.name}`}
                        title="Remove"
                        onClick={r.onRemove}
                      >
                        <Icon icon={DeleteIcon} />
                      </Button>
                    )}
                  </TableCell>
                </TableRow>
                {r.below && (
                  <TableRow className="hover:bg-transparent">
                    <TableCell colSpan={5} className="pt-0 pb-1.5 pl-4">
                      {r.below}
                    </TableCell>
                  </TableRow>
                )}
              </Fragment>
            ))
          )}
        </TableBody>
      </Table>
    </div>
  )
}

const TUNER_STATES: Record<string, string> = {
  Watching: "watching",
  Guide: "receiving the guide",
  Idle: "just watched",
  Scanning: "scanning",
}

/** Busy tuners and the pause buffer; nothing while every tuner is free. */
const showsTunerStates = (tuner: LiveTuner) =>
  tuner.connected &&
  (tuner.tuners.some((t) => t.state !== "Free") || tuner.pauseBufferBytes > 0)

/** "Tuner 1: watching · 578 MHz ▂▄▆█   Pause buffer 1.2 GB" (the numbers in the bars' tooltip). */
function TunerStates({ tuner }: { tuner: LiveTuner }) {
  const busy = tuner.tuners.filter((t) => t.state !== "Free")
  return (
    <p
      className="flex flex-wrap gap-x-4 gap-y-0.5 text-[0.6875rem] text-muted-foreground tabular-nums"
      data-testid="tuner-states"
    >
      {busy.map((t) => (
        <span key={t.index} className="inline-flex items-center gap-1.5">
          Tuner {t.index + 1}: {TUNER_STATES[t.state] ?? t.state.toLowerCase()}
          {t.multiplex && ` · ${t.multiplex}`}
          {t.signal && <SignalBars level={t.signal} size="sm" />}
        </span>
      ))}
      {tuner.pauseBufferBytes > 0 && (
        <span>Pause buffer {formatBytes(tuner.pauseBufferBytes)}</span>
      )}
    </p>
  )
}

// ---- Add / edit a playlist or guide ------------------------------------------------------------------------------

export function SourceDialog({
  open,
  onOpenChange,
  kind,
  source,
  onSaved,
  radio = false,
}: {
  open: boolean
  onOpenChange: (open: boolean) => void
  kind: SourceKind
  source?: LivePlaylist | LiveGuideSource
  onSaved: () => void
  /** A radio playlist (Administration → Radio): its entries become stations. */
  radio?: boolean
}) {
  const what = radio
    ? "radio playlist"
    : kind === "Playlist"
      ? "playlist"
      : "guide"
  return (
    <Dialog open={open} onOpenChange={onOpenChange}>
      <DialogContent className="sm:max-w-lg">
        <DialogHeader>
          <DialogTitle>{source ? `Edit ${what}` : `Add ${what}`}</DialogTitle>
          <DialogDescription>
            {radio
              ? "An M3U or PLS playlist of internet radio streams, by URL or a file on this server (only ever read)."
              : kind === "Playlist"
                ? "An M3U playlist by URL, or a file on this server (only ever read)."
                : "An XMLTV guide by URL, or a file on this server; plain or gzipped."}
          </DialogDescription>
        </DialogHeader>
        {open && (
          <SourceForm
            kind={kind}
            source={source}
            onSaved={onSaved}
            radio={radio}
          />
        )}
      </DialogContent>
    </Dialog>
  )
}

function SourceForm({
  kind,
  source,
  onSaved,
  radio,
}: {
  kind: SourceKind
  source?: LivePlaylist | LiveGuideSource
  onSaved: () => void
  radio: boolean
}) {
  const id = useId()
  const playlist =
    kind === "Playlist" ? (source as LivePlaylist | undefined) : undefined
  const [name, setName] = useState(source?.name ?? "")
  const [location, setLocation] = useState(source?.location ?? "")
  const [userAgent, setUserAgent] = useState(playlist?.userAgent ?? "")
  const [referrer, setReferrer] = useState(playlist?.referrer ?? "")
  const [refreshHours, setRefreshHours] = useState(
    String(source?.refreshHours ?? (kind === "Playlist" ? 24 : 12))
  )
  const [maxStreams, setMaxStreams] = useState(
    playlist?.maxStreams ? String(playlist.maxStreams) : ""
  )
  const limited = kind === "Playlist" && !radio
  const checkState = useSourceCheck(kind, location, userAgent, referrer)
  const check = checkState === "checking" ? null : checkState
  // A big playlist (an Xtream m3u_plus link) imports only the groups picked.
  const [groups, setGroups] = useState<string[] | null>(
    playlist?.includedGroups ?? null
  )
  const allGroups = limited
    ? check?.ok
      ? check.groups
      : (playlist?.groups ?? [])
    : []
  const needsGroups =
    allGroups.reduce((n, g) => n + g.channels, 0) > ASK_ABOVE && !groups?.length

  const save = useMutation({
    mutationFn: async () => {
      const hours = Number(refreshHours)
      if (kind === "Playlist") {
        const body = {
          name,
          location,
          userAgent,
          referrer,
          refreshHours: hours,
          purpose: radio ? ("Radio" as const) : ("Tv" as const),
          maxStreams: limited && maxStreams.trim() ? Number(maxStreams) : null,
          includedGroups: limited ? groups : null,
        }
        if (source)
          await unwrap(
            fetchClient.PUT("/api/livetv/playlists/{id}", {
              params: { path: { id: source.id } },
              body,
            })
          )
        else await unwrap(fetchClient.POST("/api/livetv/playlists", { body }))
        return
      }
      const body = { name, location, refreshHours: hours, sortOrder: null }
      if (source)
        await unwrap(
          fetchClient.PUT("/api/livetv/guides/{id}", {
            params: { path: { id: source.id } },
            body,
          })
        )
      else await unwrap(fetchClient.POST("/api/livetv/guides", { body }))
    },
    onSuccess: () => {
      toast.success(
        source
          ? "Saved"
          : radio
            ? "Playlist added; loading its stations…"
            : kind === "Playlist"
              ? "Playlist added; loading its channels…"
              : "Guide added; loading it…"
      )
      onSaved()
    },
  })
  const error = save.error instanceof ApiError ? save.error : null

  return (
    <form
      onSubmit={(e) => {
        e.preventDefault()
        if (!needsGroups) save.mutate()
      }}
    >
      <FieldGroup className="gap-4">
        <Field data-invalid={!!error?.fieldError("name") || undefined}>
          <FieldLabel htmlFor={`${id}-name`}>Name</FieldLabel>
          <Input
            id={`${id}-name`}
            value={name}
            onChange={(e) => setName(e.target.value)}
            required
            aria-invalid={!!error?.fieldError("name") || undefined}
          />
          <FieldError>{error?.fieldError("name")}</FieldError>
        </Field>
        <Field
          data-invalid={
            !!error?.fieldError("location") || check?.ok === false || undefined
          }
        >
          <FieldLabel htmlFor={`${id}-location`}>URL or file</FieldLabel>
          <div className="flex items-center gap-1.5">
            <Input
              id={`${id}-location`}
              value={location}
              onChange={(e) => setLocation(e.target.value)}
              placeholder={
                kind === "Playlist"
                  ? "https://example.com/channels.m3u8"
                  : "https://example.com/guide.xml.gz"
              }
              className="font-mono text-xs"
              spellCheck={false}
              required
              aria-invalid={
                !!error?.fieldError("location") ||
                check?.ok === false ||
                undefined
              }
            />
            <BrowseButton
              value={location}
              mode={kind === "Playlist" ? "playlist" : "guide"}
              onPick={setLocation}
            />
          </div>
          {checkState === "checking" ? (
            <FieldDescription className="flex items-center gap-1.5">
              <Spinner className="size-3" /> Checking…
            </FieldDescription>
          ) : check?.ok ? (
            <FieldDescription data-testid="source-check">
              {kind === "Playlist"
                ? radio
                  ? plural(check.channelCount, "station")
                  : `${plural(check.channelCount, "channel")}${check.guideUrls.length ? ` · names ${plural(check.guideUrls.length, "guide")}` : ""}`
                : `${plural(check.channelCount, "channel")} in the guide`}
            </FieldDescription>
          ) : check && !check.ok ? (
            <FieldError data-testid="source-check">{check.error}</FieldError>
          ) : null}
          <FieldError>{error?.fieldError("location")}</FieldError>
        </Field>
        {limited && (
          <GroupPicker
            groups={allGroups}
            value={groups}
            onChange={setGroups}
            newGroups={playlist?.newGroups}
            error={
              needsGroups && check?.ok
                ? "Pick the groups to import."
                : (error?.fieldError("includedGroups") ?? undefined)
            }
          />
        )}
        {kind === "Playlist" && (
          <>
            <div className="grid grid-cols-2 gap-3">
              <Field
                data-invalid={!!error?.fieldError("userAgent") || undefined}
              >
                <FieldLabel htmlFor={`${id}-ua`}>User agent</FieldLabel>
                <Input
                  id={`${id}-ua`}
                  value={userAgent}
                  onChange={(e) => setUserAgent(e.target.value)}
                  placeholder="Optional"
                />
                <FieldError>{error?.fieldError("userAgent")}</FieldError>
              </Field>
              <Field
                data-invalid={!!error?.fieldError("referrer") || undefined}
              >
                <FieldLabel htmlFor={`${id}-referrer`}>Referrer</FieldLabel>
                <Input
                  id={`${id}-referrer`}
                  value={referrer}
                  onChange={(e) => setReferrer(e.target.value)}
                  placeholder="Optional"
                />
                <FieldError>{error?.fieldError("referrer")}</FieldError>
              </Field>
            </div>
            <FieldDescription className="-mt-2">
              Only if the provider asks for them: StroopwafelCast sends them
              when it fetches the streams.
            </FieldDescription>
          </>
        )}
        <div className={cn(limited && "grid grid-cols-2 gap-3")}>
          <Field
            data-invalid={!!error?.fieldError("refreshHours") || undefined}
            className={cn(!limited && "w-40")}
          >
            <FieldLabel htmlFor={`${id}-hours`}>
              Refresh every (hours)
            </FieldLabel>
            <Input
              id={`${id}-hours`}
              type="number"
              min={1}
              max={168}
              value={refreshHours}
              onChange={(e) => setRefreshHours(e.target.value)}
            />
            <FieldError>{error?.fieldError("refreshHours")}</FieldError>
          </Field>
          {limited && (
            <Field
              data-invalid={!!error?.fieldError("maxStreams") || undefined}
            >
              <FieldLabel htmlFor={`${id}-max`}>Channels at once</FieldLabel>
              <Input
                id={`${id}-max`}
                type="number"
                min={1}
                max={1000}
                value={maxStreams}
                onChange={(e) => setMaxStreams(e.target.value)}
                placeholder="No limit"
              />
              <FieldError>{error?.fieldError("maxStreams")}</FieldError>
            </Field>
          )}
        </div>
        {limited && (
          <FieldDescription className="-mt-2">
            The provider&apos;s connection limit, if it has one. Everyone
            watching the same channel shares one connection.
          </FieldDescription>
        )}
        {error && !error.problem?.errors && (
          <FieldError>{error.message}</FieldError>
        )}
        <div className="flex items-center justify-end gap-2">
          <DialogClose render={<Button type="button" variant="ghost" />}>
            Cancel
          </DialogClose>
          <Button type="submit" disabled={save.isPending || needsGroups}>
            {save.isPending && <Spinner data-icon="inline-start" />}
            {source ? "Save" : "Add"}
          </Button>
        </div>
      </FieldGroup>
    </form>
  )
}

type Check = SourceCheckResult

/** Checks a location 800 ms after typing stops, once it looks complete (a URL or an absolute path). */
function useSourceCheck(
  kind: SourceKind,
  location: string,
  userAgent: string,
  referrer: string
) {
  const [result, setResult] = useState<{ key: string; check: Check } | null>(
    null
  )
  const [checking, setChecking] = useState<string | null>(null)
  const value = location.trim()
  const complete =
    /^https?:\/\/[^/\s]+\/\S*$/i.test(value) || isAbsolutePath(value)
  const key = `${kind}|${value}|${userAgent}|${referrer}`
  useEffect(() => {
    if (!complete) return
    let cancelled = false
    const timer = window.setTimeout(async () => {
      setChecking(key)
      const { data } = await fetchClient.POST("/api/livetv/check-source", {
        body: { kind, location: value, userAgent, referrer },
      })
      if (cancelled) return
      setChecking(null)
      if (data) setResult({ key, check: data })
    }, 800)
    return () => {
      cancelled = true
      window.clearTimeout(timer)
    }
  }, [key, complete, kind, value, userAgent, referrer])
  if (!complete) return null
  if (checking === key) return "checking" as const
  return result?.key === key ? result.check : null
}

// ---- Channels ---------------------------------------------------------------------------------------------------

function ChannelsTable() {
  const queryClient = useQueryClient()
  const channels = useQuery(liveAdminChannelsQuery())
  const streams = useQuery(liveStreamsQuery())
  const watching = new Map((streams.data ?? []).map((s) => [s.channelId, s]))
  const devices = (streams.data ?? []).reduce((n, s) => n + s.viewers, 0)
  const [editing, setEditing] = useState<string | null>(null)
  const [deleting, setDeleting] = useState<AdminChannel | null>(null)
  const refresh = () => {
    invalidateLiveTv(queryClient)
    // The remap runs in the background; look again shortly.
    window.setTimeout(() => invalidateLiveTv(queryClient), 1500)
  }
  const update = useMutation({
    mutationFn: ({
      id,
      body,
    }: {
      id: string
      body: {
        hidden?: boolean
        convert?: boolean
        guide?: {
          mode: "Auto" | "Manual" | "None"
          sourceId?: string
          xmltvId?: string
        }
      }
    }) =>
      unwrap(
        fetchClient.PUT("/api/livetv/channels/{id}", {
          params: { path: { id } },
          body: {
            name: null,
            group: null,
            number: null,
            hidden: body.hidden ?? null,
            convert: body.convert ?? null,
            guide: body.guide
              ? {
                  mode: body.guide.mode,
                  sourceId: body.guide.sourceId ?? null,
                  xmltvId: body.guide.xmltvId ?? null,
                }
              : null,
          },
        })
      ),
    onSuccess: refresh,
    onError: (e) => toast.error(problemMessage(e, "Couldn't save the channel")),
  })
  // The order everyone sees (drag and drop): shown at once, then fetched again.
  const move = useMutation({
    mutationFn: ({ id, after }: { id: string; after: string | null }) =>
      unwrap(
        fetchClient.POST("/api/livetv/channels/{id}/move", {
          params: { path: { id } },
          body: { after },
        })
      ),
    onMutate: ({ id, after }) =>
      queryClient.setQueryData(
        liveAdminChannelsQuery().queryKey,
        (rows: AdminChannel[] | undefined) =>
          rows ? movedOrder(rows, id, after) : rows
      ),
    onError: (e) => toast.error(problemMessage(e, "Couldn't move the channel")),
    onSettled: () => invalidateLiveTv(queryClient),
  })
  const resetOrder = useMutation({
    mutationFn: () => unwrap(fetchClient.DELETE("/api/livetv/channels/order")),
    onError: (e) => toast.error(problemMessage(e, "Couldn't reset the order")),
    onSettled: () => invalidateLiveTv(queryClient),
  })
  const restoreAll = useMutation({
    mutationFn: () => unwrap(fetchClient.POST("/api/livetv/channels/restore")),
    onError: (e) =>
      toast.error(problemMessage(e, "Couldn't restore the channels")),
    onSettled: refresh,
  })
  if (!channels.data?.length) return null
  const shown = channels.data.filter((c) => !c.hidden)
  const edited = channels.data.find((c) => c.id === editing)

  return (
    <section className="flex flex-col gap-2" aria-label="Channels">
      <p className="text-xs text-muted-foreground">
        Channels from the playlists and tuners. Drag them into the order
        everyone sees (new channels go at the end). Every channel plays through
        StroopwafelCast, and everyone watching a channel shares one stream (from
        the provider, or one tuner per frequency).
        {!!streams.data?.length && (
          <span className="text-foreground" data-testid="live-streams">
            {" "}
            Streaming now: {plural(streams.data.length, "channel")} to{" "}
            {plural(devices, "device")}.
          </span>
        )}{" "}
        <button
          type="button"
          className="text-muted-foreground underline-offset-2 hover:text-foreground hover:underline"
          onClick={() => resetOrder.mutate()}
        >
          Reset the order
        </button>
      </p>
      {/* Outside the table: dnd-kit renders its screen reader texts as divs. */}
      <SortableRows
        ids={shown.map((c) => c.id)}
        onMove={(id, after) => move.mutate({ id, after })}
      >
        <div className="rounded-md border">
          <Table data-testid="admin-channels">
            <TableHeader>
              <TableRow>
                <TableHead className="w-7 pl-2">
                  <span className="sr-only">Order</span>
                </TableHead>
                <TableHead className="w-10 text-right">#</TableHead>
                <TableHead>Channel</TableHead>
                <TableHead>Source</TableHead>
                <TableHead>Group</TableHead>
                <TableHead>Guide</TableHead>
                <TableHead>Watching</TableHead>
                <TableHead className="w-16" />
              </TableRow>
            </TableHeader>
            <TableBody>
              {shown.map((c) => (
                <SortableRow key={c.id} id={c.id} label={c.name}>
                  <TableCell className="py-1 text-right tabular-nums">
                    {c.number}
                  </TableCell>
                  <TableCell className="py-1">
                    <span className="flex items-center gap-2">
                      <ChannelLogo
                        channel={c}
                        className="h-6 w-10 bg-muted dark:bg-white/10"
                      />
                      <span className="truncate font-medium">{c.name}</span>
                      {c.kind === "Unsupported" && (
                        <Badge
                          variant="outline"
                          title="DASH, files and other streams don't play"
                        >
                          Can&apos;t play
                        </Badge>
                      )}
                      {c.kind === "Ts" && (
                        <Badge
                          variant="outline"
                          title="Raw MPEG-TS: converted to HLS while it's watched"
                        >
                          MPEG-TS
                        </Badge>
                      )}
                      {c.convert && c.kind === "Hls" && (
                        <Badge
                          variant="outline"
                          render={<button type="button" />}
                          title="Converted while it's watched: browsers couldn't decode it as it is. Click to play it as it is again."
                          onClick={() =>
                            update.mutate({
                              id: c.id,
                              body: { convert: false },
                            })
                          }
                          data-testid="channel-converted"
                        >
                          Converted
                        </Badge>
                      )}
                    </span>
                  </TableCell>
                  <TableCell
                    className="py-1 text-muted-foreground"
                    data-testid="channel-source"
                  >
                    <span className="flex items-center gap-1.5">
                      <span className="truncate">{c.sourceName}</span>
                      {c.signal && <SignalBars level={c.signal} size="sm" />}
                    </span>
                  </TableCell>
                  <TableCell className="py-1 text-muted-foreground">
                    {c.group}
                  </TableCell>
                  <TableCell className="py-0.5">
                    <GuidePicker
                      channel={c}
                      onPick={(guide) =>
                        update.mutate({ id: c.id, body: { guide } })
                      }
                    />
                  </TableCell>
                  <TableCell
                    className="py-1 text-muted-foreground tabular-nums"
                    data-testid="channel-watching"
                  >
                    {watching.get(c.id)?.recording && (
                      <span className="mr-1.5 inline-flex items-center gap-1 text-red-500">
                        <span className="size-1.5 rounded-full bg-red-500" />
                        Recording
                      </span>
                    )}
                    {watching.get(c.id) &&
                      `${plural(watching.get(c.id)!.viewers, "device")} · ${formatBytes(watching.get(c.id)!.downloadedBytes)} in, ${formatBytes(watching.get(c.id)!.servedBytes)} out`}
                  </TableCell>
                  <TableCell className="py-0.5 pr-2 text-right whitespace-nowrap">
                    <Button
                      variant="ghost"
                      size="icon-sm"
                      aria-label={`Edit ${c.name}`}
                      title="Edit"
                      onClick={() => setEditing(c.id)}
                    >
                      <Icon icon={EditIcon} />
                    </Button>
                    {c.canDelete && (
                      <Button
                        variant="ghost"
                        size="icon-sm"
                        aria-label={`Delete ${c.name}`}
                        title="Delete"
                        onClick={() =>
                          c.planned > 0
                            ? setDeleting(c)
                            : update.mutate({
                                id: c.id,
                                body: { hidden: true },
                              })
                        }
                      >
                        <Icon icon={DeleteIcon} />
                      </Button>
                    )}
                  </TableCell>
                </SortableRow>
              ))}
            </TableBody>
          </Table>
        </div>
      </SortableRows>
      <DeletedChannels
        rows={channels.data.filter((c) => c.hidden)}
        onRestore={(id) => update.mutate({ id, body: { hidden: false } })}
        onRestoreAll={() => restoreAll.mutate()}
      />
      <EditChannelDialog
        editing={edited ? { kind: "channel", channel: edited } : null}
        onClose={() => setEditing(null)}
        onSaved={refresh}
      />
      <AlertDialog
        open={!!deleting}
        onOpenChange={(open) => !open && setDeleting(null)}
      >
        <AlertDialogContent size="sm">
          <AlertDialogHeader>
            <AlertDialogTitle>Delete {deleting?.name}?</AlertDialogTitle>
            <AlertDialogDescription>
              Its planned recordings and series go too.
            </AlertDialogDescription>
          </AlertDialogHeader>
          <AlertDialogFooter>
            <AlertDialogCancel>Cancel</AlertDialogCancel>
            <AlertDialogAction
              variant="destructive"
              onClick={() => {
                if (deleting)
                  update.mutate({ id: deleting.id, body: { hidden: true } })
                setDeleting(null)
              }}
            >
              Delete
            </AlertDialogAction>
          </AlertDialogFooter>
        </AlertDialogContent>
      </AlertDialog>
    </section>
  )
}

/** The guide a channel shows: automatic (tvg-id), a guide channel picked by hand, or none. */
function GuidePicker({
  channel: c,
  onPick,
}: {
  channel: AdminChannel
  onPick: (guide: {
    mode: "Auto" | "Manual" | "None"
    sourceId?: string
    xmltvId?: string
  }) => void
}) {
  const [open, setOpen] = useState(false)
  const [q, setQ] = useState("")
  const options = $api.useQuery(
    "get",
    "/api/livetv/guide-channels",
    { params: { query: { q } } },
    { enabled: open }
  )
  const label =
    c.guideMatch === "None"
      ? c.guideOverride === "None"
        ? "No guide (set)"
        : "None"
      : `${c.guideChannelName ?? c.xmltvId} · ${c.guideMatch === "TvgId" ? "tvg-id" : "picked"}`
  return (
    <Popover open={open} onOpenChange={setOpen}>
      <PopoverTrigger
        render={
          <Button
            variant="ghost"
            size="sm"
            className="max-w-64 justify-start font-normal"
            data-testid="guide-picker"
          >
            <span
              className={cn(
                "truncate",
                c.guideMatch === "None" && "text-muted-foreground"
              )}
            >
              {label}
            </span>
            {c.guideMatch !== "None" && (
              <span className="text-[0.625rem] text-muted-foreground tabular-nums">
                {c.programmeCount}
              </span>
            )}
          </Button>
        }
      />
      <PopoverContent className="w-80 p-0" align="start">
        <Command shouldFilter={false}>
          <CommandInput
            placeholder="Search guide channels…"
            value={q}
            onValueChange={setQ}
          />
          <CommandList>
            <CommandGroup>
              <CommandItem
                value="auto"
                onSelect={() => {
                  onPick({ mode: "Auto" })
                  setOpen(false)
                }}
              >
                Automatic (by tvg-id{c.tvgId ? ` ${c.tvgId}` : ""})
              </CommandItem>
              <CommandItem
                value="none"
                onSelect={() => {
                  onPick({ mode: "None" })
                  setOpen(false)
                }}
              >
                No guide
              </CommandItem>
            </CommandGroup>
            <CommandGroup heading="Guide channels">
              {options.isPending && open ? (
                <div className="px-2.5 py-1.5 text-xs text-muted-foreground">
                  Loading…
                </div>
              ) : null}
              {(options.data?.items ?? []).map((o) => (
                <CommandItem
                  key={`${o.sourceId}|${o.xmltvId}`}
                  value={`${o.sourceId}|${o.xmltvId}`}
                  className="[&>svg:last-child]:hidden"
                  onSelect={() => {
                    onPick({
                      mode: "Manual",
                      sourceId: o.sourceId,
                      xmltvId: o.xmltvId,
                    })
                    setOpen(false)
                  }}
                >
                  <span className="min-w-0 flex-1 truncate">
                    {o.displayName ?? o.xmltvId}
                  </span>
                  <span className="max-w-[45%] truncate text-[0.625rem] text-muted-foreground">
                    {o.sourceName}
                  </span>
                </CommandItem>
              ))}
              {options.data &&
                options.data.total > options.data.items.length && (
                  <div className="px-2.5 py-1.5 text-[0.625rem] text-muted-foreground">
                    {options.data.items.length.toLocaleString()} of{" "}
                    {options.data.total.toLocaleString()}: search for the rest
                  </div>
                )}
            </CommandGroup>
            <CommandEmpty>No guide channels match.</CommandEmpty>
          </CommandList>
        </Command>
      </PopoverContent>
    </Popover>
  )
}
