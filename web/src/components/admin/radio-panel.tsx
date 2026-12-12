import { useEffect, useRef, useState } from "react"
import {
  type QueryClient,
  useMutation,
  useQuery,
  useQueryClient,
} from "@tanstack/react-query"
import { toast } from "sonner"
import {
  fetchClient,
  unwrap,
  type AdminRadioStation,
  type LivePlaylist,
  type RadioTuner,
} from "@/api/client"
import {
  RADIO_PATHS,
  radioAdminStationsQuery,
  radioSourcesQuery,
  radioStreamsQuery,
} from "@/api/queries"
import { Icon } from "@/components/icon"
import {
  ensembleText,
  RadioTunerDialog,
} from "@/components/admin/radio-tuner-dialog"
import {
  movedOrder,
  SortableRow,
  SortableRows,
} from "@/components/admin/sortable-rows"
import { ChannelLogo } from "@/components/live/channel-logo"
import { problemMessage } from "@/components/metadata/use-refresh-item"
import {
  SourceDialog,
  SourceTable,
  type SourceRow,
} from "@/components/admin/live-tv-panel"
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
  DropdownMenu,
  DropdownMenuContent,
  DropdownMenuItem,
  DropdownMenuTrigger,
} from "@/components/ui/dropdown-menu"
import { Input } from "@/components/ui/input"
import { Spinner } from "@/components/ui/spinner"
import { Switch } from "@/components/ui/switch"
import {
  Table,
  TableBody,
  TableCell,
  TableHead,
  TableHeader,
  TableRow,
} from "@/components/ui/table"
import { formatBytes, plural } from "@/lib/format"
import {
  AddIcon,
  ArrowDownIcon,
  EditIcon,
  GuideIcon,
  RadioIcon,
} from "@/lib/icons"
import { usePlatform } from "@/lib/use-platform"
import { cn } from "@/lib/utils"

function invalidateRadio(queryClient: QueryClient) {
  for (const path of RADIO_PATHS)
    void queryClient.invalidateQueries({ queryKey: ["get", path] })
}

/** Administration → Radio: radio playlists (internet radio) and radio tuners, and their stations. */
export function RadioPanel() {
  const platform = usePlatform()
  const queryClient = useQueryClient()
  const sources = useQuery({
    ...radioSourcesQuery(),
    // While something refreshes or scans, poll; with tuners, their state every few seconds.
    refetchInterval: (query) =>
      query.state.data?.busy
        ? 1000
        : query.state.data?.tuners.length
          ? 5000
          : false,
  })
  const wasBusy = useRef(false)
  const busy = !!sources.data?.busy
  useEffect(() => {
    if (wasBusy.current && !busy) invalidateRadio(queryClient)
    wasBusy.current = busy
  }, [busy, queryClient])

  const [dialog, setDialog] = useState<{ source?: LivePlaylist } | null>(null)
  const [removing, setRemoving] = useState<{
    kind: "Playlist" | "Tuner"
    id: string
    name: string
  } | null>(null)
  const [tunerDialog, setTunerDialog] = useState<{ tuner?: RadioTuner } | null>(
    null
  )

  const refresh = useMutation({
    mutationFn: ({ kind, id }: { kind: "Playlist" | "Tuner"; id: string }) =>
      kind === "Tuner"
        ? unwrap(
            fetchClient.POST("/api/radio/tuners/{id}/scan", {
              params: { path: { id } },
            })
          )
        : unwrap(
            fetchClient.POST("/api/livetv/playlists/{id}/refresh", {
              params: { path: { id } },
            })
          ),
    onSuccess: () =>
      void queryClient.invalidateQueries({
        queryKey: ["get", "/api/radio/sources"],
      }),
    onError: (e) =>
      toast.error(problemMessage(e, "Couldn't start the refresh")),
  })
  const remove = useMutation({
    mutationFn: ({ kind, id }: { kind: "Playlist" | "Tuner"; id: string }) =>
      kind === "Tuner"
        ? unwrap(
            fetchClient.DELETE("/api/radio/tuners/{id}", {
              params: { path: { id } },
            })
          )
        : unwrap(
            fetchClient.DELETE("/api/livetv/playlists/{id}", {
              params: { path: { id } },
            })
          ),
    onSuccess: () => invalidateRadio(queryClient),
    onError: () => toast.error("Couldn't remove it"),
    onSettled: () => setRemoving(null),
  })

  const playlists = sources.data?.playlists ?? []
  const tuners = sources.data?.tuners ?? []

  return (
    <div className="flex flex-col gap-6 p-4">
      <section className="flex flex-col gap-2" aria-label="Radio sources">
        <div className="flex items-center justify-between gap-2">
          <p className="text-xs text-muted-foreground">
            Stations come from playlists of internet radio and from radio tuners
            (FM and DAB+). Playlists refresh daily.
          </p>
          <DropdownMenu>
            <DropdownMenuTrigger
              render={<Button size="sm" className="gap-1" />}
            >
              <Icon icon={AddIcon} data-icon="inline-start" />
              Add
              <Icon icon={ArrowDownIcon} data-icon="inline-end" />
            </DropdownMenuTrigger>
            <DropdownMenuContent align="end" className="w-44">
              <DropdownMenuItem onClick={() => setDialog({})}>
                <Icon icon={GuideIcon} />
                M3U playlist
              </DropdownMenuItem>
              {platform?.radioTuners && (
                <DropdownMenuItem onClick={() => setTunerDialog({})}>
                  <Icon icon={RadioIcon} />
                  Radio tuner
                </DropdownMenuItem>
              )}
            </DropdownMenuContent>
          </DropdownMenu>
        </div>
        <SourceTable
          empty="No radio playlists or tuners yet."
          loading={sources.isPending}
          rows={[
            ...playlists.map((p): SourceRow => ({
              id: p.id,
              name: p.name,
              location: p.location,
              count: plural(p.channelCount, "station"),
              lastRefreshAt: p.lastRefreshAt,
              lastError: p.lastError,
              busy: p.refreshing ? "Refreshing…" : null,
              refreshTitle: "Refresh now",
              onRefresh: () => refresh.mutate({ kind: "Playlist", id: p.id }),
              onEdit: () => setDialog({ source: p }),
              onRemove: () =>
                setRemoving({ kind: "Playlist", id: p.id, name: p.name }),
            })),
            ...tuners.map((t): SourceRow => ({
              id: t.id,
              name: t.name,
              location: (
                <span className="flex items-center gap-1.5 font-sans text-xs">
                  <Icon icon={RadioIcon} className="size-3.5" />
                  {[t.fm && "FM", t.dab && "DAB+"].filter(Boolean).join(" · ")}
                  {!t.connected && (
                    <Badge
                      variant="outline"
                      data-testid="radio-tuner-disconnected"
                    >
                      Not connected
                    </Badge>
                  )}
                  {t.state && t.state !== "free" && (
                    <span className="text-muted-foreground">· {t.state}</span>
                  )}
                </span>
              ),
              locationTitle: [
                t.deviceName,
                ...(t.summary?.ensembles.map((e) =>
                  [ensembleText(e), e.signal?.label].filter(Boolean).join(" · ")
                ) ?? []),
              ].join("\n"),
              count: plural(t.stationCount, "station"),
              extra: t.summary
                ? `FM ${t.summary.fm} · DAB+ ${t.summary.dab}`
                : undefined,
              lastRefreshAt: t.lastScanAt,
              lastError: t.lastError,
              busy: t.scanning ? (t.progress?.current ?? "Scanning…") : null,
              refreshTitle: "Scan for stations again",
              refreshLabel: `Scan ${t.name} again`,
              onRefresh: () => refresh.mutate({ kind: "Tuner", id: t.id }),
              onEdit: () => setTunerDialog({ tuner: t }),
              onRemove: () =>
                setRemoving({ kind: "Tuner", id: t.id, name: t.name }),
            })),
          ]}
        />
      </section>

      <StationsTable />

      <RadioTunerDialog
        open={!!tunerDialog}
        tuner={tunerDialog?.tuner}
        onClose={() => {
          setTunerDialog(null)
          invalidateRadio(queryClient)
        }}
      />

      <SourceDialog
        open={!!dialog}
        onOpenChange={(open) => !open && setDialog(null)}
        kind="Playlist"
        source={dialog?.source}
        radio
        onSaved={() => {
          setDialog(null)
          invalidateRadio(queryClient)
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
              {removing?.kind === "Tuner"
                ? "Its stations and their settings go too. Add it again to scan for them."
                : "Its stations and their settings go too. The playlist itself isn't touched."}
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

// ---- Stations ----------------------------------------------------------------------------------------------------

function StationsTable() {
  const queryClient = useQueryClient()
  const stations = useQuery(radioAdminStationsQuery())
  const streams = useQuery(radioStreamsQuery())
  const playing = new Map((streams.data ?? []).map((s) => [s.stationId, s]))
  const listeners = (streams.data ?? []).reduce((n, s) => n + s.listeners, 0)
  const [renaming, setRenaming] = useState<string | null>(null)
  const update = useMutation({
    mutationFn: ({
      id,
      body,
    }: {
      id: string
      body: { name?: string; hidden?: boolean; preferFm?: boolean }
    }) =>
      unwrap(
        fetchClient.PUT("/api/radio/stations/{id}", {
          params: { path: { id } },
          body: {
            name: body.name ?? null,
            hidden: body.hidden ?? null,
            preferFm: body.preferFm ?? null,
          },
        })
      ),
    onSuccess: () => invalidateRadio(queryClient),
    onError: (e) => toast.error(problemMessage(e, "Couldn't save the station")),
  })
  // The order everyone sees (drag and drop): shown at once, then fetched again.
  const move = useMutation({
    mutationFn: ({ id, after }: { id: string; after: string | null }) =>
      unwrap(
        fetchClient.POST("/api/radio/stations/{id}/move", {
          params: { path: { id } },
          body: { after },
        })
      ),
    onMutate: ({ id, after }) =>
      queryClient.setQueryData(
        radioAdminStationsQuery().queryKey,
        (rows: AdminRadioStation[] | undefined) =>
          rows ? movedOrder(rows, id, after) : rows
      ),
    onError: (e) => toast.error(problemMessage(e, "Couldn't move the station")),
    onSettled: () => invalidateRadio(queryClient),
  })
  const resetOrder = useMutation({
    mutationFn: () => unwrap(fetchClient.DELETE("/api/radio/stations/order")),
    onError: (e) => toast.error(problemMessage(e, "Couldn't reset the order")),
    onSettled: () => invalidateRadio(queryClient),
  })
  if (!stations.data?.length) return null

  return (
    <section className="flex flex-col gap-2" aria-label="Stations">
      <p className="text-xs text-muted-foreground">
        Stations from the playlists and tuners. Drag them into the order
        everyone sees (A–Z until you do; new stations go at the end). Hidden
        stations don&apos;t show to anyone. Every station plays through
        StroopwafelCast, and everyone listening to a station shares one stream.
        {!!streams.data?.length && (
          <span className="text-foreground" data-testid="radio-streams">
            {" "}
            Playing now: {plural(streams.data.length, "station")} to{" "}
            {plural(listeners, "device")}.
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
        ids={stations.data.map((s) => s.id)}
        onMove={(id, after) => move.mutate({ id, after })}
      >
        <div className="rounded-md border">
          <Table data-testid="admin-stations">
            <TableHeader>
              <TableRow>
                <TableHead className="w-7 pl-2">
                  <span className="sr-only">Order</span>
                </TableHead>
                <TableHead>Station</TableHead>
                <TableHead>From</TableHead>
                <TableHead>Listening</TableHead>
                {/* The switch's hit area reaches 12px past it: room for it, or the table scrolls sideways by 3px. */}
                <TableHead className="w-20 pr-3 text-right">Shown</TableHead>
              </TableRow>
            </TableHeader>
            <TableBody>
              {stations.data.map((s) => (
                <SortableRow
                  key={s.id}
                  id={s.id}
                  label={s.name}
                  className={cn(s.hidden && "text-muted-foreground")}
                >
                  <TableCell className="py-1">
                    <span className="flex items-center gap-2">
                      <ChannelLogo
                        channel={s}
                        className="h-6 w-10 bg-muted dark:bg-white/10"
                      />
                      {renaming === s.id ? (
                        <RenameInput
                          station={s}
                          onDone={(name) => {
                            setRenaming(null)
                            if (name !== null && name !== s.name)
                              update.mutate({ id: s.id, body: { name } })
                          }}
                        />
                      ) : (
                        <>
                          <span className="truncate font-medium">{s.name}</span>
                          <Button
                            variant="ghost"
                            size="icon-xs"
                            aria-label={`Rename ${s.name}`}
                            onClick={() => setRenaming(s.id)}
                          >
                            <Icon icon={EditIcon} />
                          </Button>
                        </>
                      )}
                      {s.group && (
                        <span className="hidden truncate text-muted-foreground lg:inline">
                          {s.group}
                        </span>
                      )}
                    </span>
                  </TableCell>
                  <TableCell className="py-1 text-muted-foreground">
                    <span className="flex flex-wrap items-center gap-1">
                      <span className="truncate">{s.sourceName}</span>
                      {s.receptions.map((r) => (
                        <Badge
                          key={r.band + r.label}
                          variant="outline"
                          className={cn(
                            r.quality === "Weak" && "text-muted-foreground"
                          )}
                        >
                          {r.band === "Dab" ? `DAB+ ${r.label}` : r.label}
                          {r.signal && (
                            <SignalBars level={r.signal} size="sm" />
                          )}
                        </Badge>
                      ))}
                      {s.receptions.some((r) => r.band === "Dab") &&
                        s.receptions.some((r) => r.band === "Fm") && (
                          <label className="flex items-center gap-1 text-[0.6875rem]">
                            <Switch
                              size="sm"
                              checked={s.preferFm}
                              onCheckedChange={(preferFm) =>
                                update.mutate({ id: s.id, body: { preferFm } })
                              }
                            />
                            Prefer FM
                          </label>
                        )}
                    </span>
                  </TableCell>
                  <TableCell
                    className="py-1 text-muted-foreground tabular-nums"
                    data-testid="station-listening"
                  >
                    {playing.get(s.id) &&
                      `${plural(playing.get(s.id)!.listeners, "device")} · ${formatBytes(playing.get(s.id)!.bytesOut)} out${playing.get(s.id)!.paused ? " · paused" : ""}`}
                  </TableCell>
                  <TableCell className="py-0.5 pr-3 text-right">
                    <Switch
                      aria-label={`Show ${s.name}`}
                      checked={!s.hidden}
                      onCheckedChange={(shown) =>
                        update.mutate({ id: s.id, body: { hidden: !shown } })
                      }
                    />
                  </TableCell>
                </SortableRow>
              ))}
            </TableBody>
          </Table>
        </div>
      </SortableRows>
    </section>
  )
}

/** Renames in place: Enter saves, Escape cancels; an empty name gives the station its own name back (next refresh). */
function RenameInput({
  station,
  onDone,
}: {
  station: AdminRadioStation
  onDone: (name: string | null) => void
}) {
  const [value, setValue] = useState(station.name)
  return (
    <Input
      autoFocus
      value={value}
      aria-label={`New name for ${station.name}`}
      className="h-6 w-48"
      onChange={(e) => setValue(e.target.value)}
      onBlur={() => onDone(value.trim() === station.name ? null : value.trim())}
      onKeyDown={(e) => {
        if (e.key === "Enter") onDone(value.trim())
        if (e.key === "Escape") onDone(null)
      }}
    />
  )
}
