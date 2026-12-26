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
  DeletedChannels,
  EditChannelDialog,
} from "@/components/admin/channel-edit"
import { ensembleText } from "@/components/admin/radio-scan-view"
import {
  RADIO_PROGRAMS,
  RADIO_SERVERS,
  type RadioProgram,
  RadioProgramIcon,
} from "@/components/admin/radio-servers"
import { RadioTunerDialog } from "@/components/admin/radio-tuner-dialog"
import {
  movedOrder,
  SortableRow,
  SortableRows,
} from "@/components/admin/sortable-rows"
import { useResumedScan } from "@/components/admin/use-resumed-scan"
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
  DeleteIcon,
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
  // Logos come in after the stations.
  const gettingLogos = !!sources.data?.tuners.some((t) => t.gettingLogos)
  useEffect(() => {
    if (!gettingLogos) return
    const refresh = () => {
      for (const path of ["/api/radio/admin/stations", "/api/radio/stations"])
        void queryClient.invalidateQueries({ queryKey: ["get", path] })
    }
    const timer = setInterval(refresh, 3000)
    return () => {
      clearInterval(timer)
      refresh()
    }
  }, [gettingLogos, queryClient])

  const [dialog, setDialog] = useState<{ source?: LivePlaylist } | null>(null)
  const [removing, setRemoving] = useState<{
    kind: "Playlist" | "Tuner"
    id: string
    name: string
  } | null>(null)
  const [tunerDialog, setTunerDialog] = useState<{
    tuner?: RadioTuner
    step?: "antenna" | "scan"
    server?: RadioProgram
  } | null>(null)
  const [resumed, endResumed] = useResumedScan("radio", !!tunerDialog)
  const resumedTuner = sources.data?.tuners.find((t) => t.id === resumed)
  const shownTuner =
    tunerDialog ??
    (resumedTuner ? { tuner: resumedTuner, step: "scan" as const } : null)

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
    onSuccess: (_, { kind, id }) => {
      for (const path of ["/api/radio/sources", "/api/system/tasks"])
        void queryClient.invalidateQueries({ queryKey: ["get", path] })
      const tuner = tuners.find((t) => t.id === id)
      if (kind === "Tuner" && tuner) setTunerDialog({ tuner, step: "scan" })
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
              <DropdownMenuItem onClick={() => setDialog({})}>
                <Icon icon={GuideIcon} />
                M3U playlist
              </DropdownMenuItem>
              {platform?.radioTuners && (
                <DropdownMenuItem onClick={() => setTunerDialog({})}>
                  <Icon icon={RadioIcon} />
                  RTL-SDR stick
                </DropdownMenuItem>
              )}
              {platform?.networkRadio &&
                RADIO_PROGRAMS.map((program) => (
                  <DropdownMenuItem
                    key={program}
                    onClick={() => setTunerDialog({ server: program })}
                  >
                    <RadioProgramIcon program={program} />
                    {RADIO_SERVERS[program].title}
                  </DropdownMenuItem>
                ))}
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
                  {t.program ? (
                    <RadioProgramIcon
                      program={t.program}
                      className="size-3.5"
                    />
                  ) : (
                    <Icon icon={RadioIcon} className="size-3.5" />
                  )}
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
              extra:
                t.fmStations && t.dabStations
                  ? `FM ${t.fmStations} · DAB+ ${t.dabStations}`
                  : undefined,
              lastRefreshAt: t.lastScanAt,
              lastError: t.lastError,
              busy: t.scanning ? (t.progress?.current ?? "Scanning…") : null,
              refreshTitle: "Scan for stations again",
              refreshLabel: `Scan ${t.name} again`,
              onRefresh: () => refresh.mutate({ kind: "Tuner", id: t.id }),
              onAntenna: t.connected
                ? () => setTunerDialog({ tuner: t, step: "antenna" })
                : undefined,
              onEdit: () => setTunerDialog({ tuner: t }),
              onRemove: () =>
                setRemoving({ kind: "Tuner", id: t.id, name: t.name }),
            })),
          ]}
        />
      </section>

      <StationsTable />

      <RadioTunerDialog
        open={!!shownTuner}
        tuner={shownTuner?.tuner}
        step={shownTuner?.step}
        server={shownTuner?.server}
        onScan={(tuner) => setTunerDialog({ tuner, step: "scan" })}
        onClose={() => {
          setTunerDialog(null)
          endResumed()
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
  const [editing, setEditing] = useState<string | null>(null)
  const update = useMutation({
    mutationFn: ({
      id,
      body,
    }: {
      id: string
      body: { hidden?: boolean; preferFm?: boolean }
    }) =>
      unwrap(
        fetchClient.PUT("/api/radio/stations/{id}", {
          params: { path: { id } },
          body: {
            name: null,
            group: null,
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
  const restoreAll = useMutation({
    mutationFn: () => unwrap(fetchClient.POST("/api/radio/stations/restore")),
    onError: (e) =>
      toast.error(problemMessage(e, "Couldn't restore the stations")),
    onSettled: () => invalidateRadio(queryClient),
  })
  if (!stations.data?.length) return null
  const shown = stations.data.filter((s) => !s.hidden)
  const edited = stations.data.find((s) => s.id === editing)

  return (
    <section className="flex flex-col gap-2" aria-label="Stations">
      <p className="text-xs text-muted-foreground">
        Stations from the playlists and tuners. Drag them into the order
        everyone sees (A–Z until you do; new stations go at the end). Every
        station plays through StroopwafelCast, and everyone listening to a
        station shares one stream.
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
        ids={shown.map((s) => s.id)}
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
                <TableHead className="w-16" />
              </TableRow>
            </TableHeader>
            <TableBody>
              {shown.map((s) => (
                <SortableRow key={s.id} id={s.id} label={s.name}>
                  <TableCell className="py-1">
                    <span className="flex items-center gap-2">
                      <ChannelLogo
                        channel={s}
                        className="h-6 w-10 bg-muted dark:bg-white/10"
                      />
                      <span className="truncate font-medium">{s.name}</span>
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
                  <TableCell className="py-0.5 pr-2 text-right whitespace-nowrap">
                    <Button
                      variant="ghost"
                      size="icon-sm"
                      aria-label={`Edit ${s.name}`}
                      title="Edit"
                      onClick={() => setEditing(s.id)}
                    >
                      <Icon icon={EditIcon} />
                    </Button>
                    <Button
                      variant="ghost"
                      size="icon-sm"
                      aria-label={`Delete ${s.name}`}
                      title="Delete"
                      onClick={() =>
                        update.mutate({ id: s.id, body: { hidden: true } })
                      }
                    >
                      <Icon icon={DeleteIcon} />
                    </Button>
                  </TableCell>
                </SortableRow>
              ))}
            </TableBody>
          </Table>
        </div>
      </SortableRows>
      <DeletedChannels
        rows={stations.data.filter((s) => s.hidden)}
        onRestore={(id) => update.mutate({ id, body: { hidden: false } })}
        onRestoreAll={() => restoreAll.mutate()}
      />
      <EditChannelDialog
        editing={edited ? { kind: "station", channel: edited } : null}
        onClose={() => setEditing(null)}
        onSaved={() => invalidateRadio(queryClient)}
      />
    </section>
  )
}
