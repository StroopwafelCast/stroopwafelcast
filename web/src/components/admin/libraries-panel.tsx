import { useState } from "react"
import { useMutation, useQueryClient } from "@tanstack/react-query"
import { toast } from "sonner"
import {
  $api,
  fetchClient,
  unwrap,
  type Library,
  type ScanSnapshot,
  type WatchWait,
} from "@/api/client"
import {
  movedOrder,
  SortableRow,
  SortableRows,
} from "@/components/admin/sortable-rows"
import { Icon } from "@/components/icon"
import {
  AddLibraryDialog,
  type NewLibraryType,
} from "@/components/library/add-library-dialog"
import { libraryTypeLabel, shortPath } from "@/components/library/library-list"
import { useRemoveLibrary } from "@/components/library/use-remove-library"
import { refreshScans } from "@/components/library/use-scans"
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
import { Button } from "@/components/ui/button"
import {
  DropdownMenu,
  DropdownMenuContent,
  DropdownMenuItem,
  DropdownMenuTrigger,
} from "@/components/ui/dropdown-menu"
import { Progress } from "@/components/ui/progress"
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
import { formatRelative, plural } from "@/lib/format"
import {
  AddIcon,
  ArrowDownIcon,
  DeleteIcon,
  EditIcon,
  MetadataIcon,
  MoviesIcon,
  MusicIcon,
  NotWatchingIcon,
  RefreshIcon,
  ShowsIcon,
  StopIcon,
  WaitingIcon,
  WatchingIcon,
} from "@/lib/icons"

const TYPES = [
  { type: "Movies", icon: MoviesIcon },
  { type: "Shows", icon: ShowsIcon },
  { type: "Music", icon: MusicIcon },
] as const

export function LibrariesPanel({
  scans,
  waiting,
}: {
  scans: ScanSnapshot[]
  waiting: WatchWait[]
}) {
  const queryClient = useQueryClient()
  const [adding, setAdding] = useState(false)
  const [newType, setNewType] = useState<NewLibraryType>("Movies")
  const [editing, setEditing] = useState<Library | null>(null)
  const [removing, setRemoving] = useState<Library | null>(null)
  const libraries = $api.useQuery("get", "/api/libraries")
  const remove = useRemoveLibrary()

  const scan = useMutation({
    mutationFn: (id: string) =>
      unwrap(
        fetchClient.POST("/api/libraries/{id}/scan", {
          params: { path: { id } },
        })
      ),
    onSuccess: () => refreshScans(queryClient),
    onError: () => toast.error("Couldn't start the scan"),
  })
  const scanAll = useMutation({
    mutationFn: () => unwrap(fetchClient.POST("/api/scans")),
    onSuccess: () => refreshScans(queryClient),
  })
  const refreshMetadata = useMutation({
    mutationFn: (library: Library) =>
      unwrap(
        fetchClient.POST("/api/libraries/{id}/refresh-metadata", {
          params: { path: { id: library.id } },
        })
      ),
    onSuccess: (_, library) => {
      refreshScans(queryClient)
      toast.success(
        library.type === "Music"
          ? "Looking every artist up again…"
          : "Fetching everything from TMDB again…"
      )
    },
    onError: () => toast.error("Couldn't start the refresh"),
  })
  // The order the sidebar, Home and search list them in (drag and drop): shown at once, then fetched again.
  const librariesKey = $api.queryOptions("get", "/api/libraries").queryKey
  const move = useMutation({
    mutationFn: ({ id, after }: { id: string; after: string | null }) =>
      unwrap(
        fetchClient.POST("/api/libraries/{id}/move", {
          params: { path: { id } },
          body: { after },
        })
      ),
    onMutate: async ({ id, after }) => {
      await queryClient.cancelQueries({ queryKey: librariesKey })
      queryClient.setQueryData(librariesKey, (rows: Library[] | undefined) =>
        rows ? movedOrder(rows, id, after) : rows
      )
    },
    onError: () => toast.error("Couldn't move the library"),
    onSettled: () => {
      void queryClient.invalidateQueries({ queryKey: librariesKey })
      void queryClient.invalidateQueries({
        queryKey: $api.queryOptions("get", "/api/home").queryKey,
      })
    },
  })
  const cancel = useMutation({
    mutationFn: (libraryId: string) =>
      unwrap(
        fetchClient.DELETE("/api/scans/{libraryId}", {
          params: { path: { libraryId } },
        })
      ),
    onSuccess: () => refreshScans(queryClient),
  })

  return (
    <section className="flex flex-col gap-2 p-4">
      <div className="flex items-center justify-end gap-1.5">
        <Button
          size="sm"
          variant="outline"
          disabled={!libraries.data?.length || scanAll.isPending}
          onClick={() => scanAll.mutate()}
        >
          <Icon icon={RefreshIcon} data-icon="inline-start" />
          Scan all
        </Button>
        <DropdownMenu>
          <DropdownMenuTrigger render={<Button size="sm" className="gap-1" />}>
            <Icon icon={AddIcon} data-icon="inline-start" />
            Add
            <Icon icon={ArrowDownIcon} data-icon="inline-end" />
          </DropdownMenuTrigger>
          <DropdownMenuContent align="end" className="w-44">
            {TYPES.map((t) => (
              <DropdownMenuItem
                key={t.type}
                onClick={() => {
                  setNewType(t.type)
                  setAdding(true)
                }}
              >
                <Icon icon={t.icon} />
                {libraryTypeLabel(t.type)}
              </DropdownMenuItem>
            ))}
          </DropdownMenuContent>
        </DropdownMenu>
      </div>
      {/* Outside the table: dnd-kit renders its screen reader texts as divs. */}
      <SortableRows
        ids={libraries.data?.map((l) => l.id) ?? []}
        onMove={(id, after) => move.mutate({ id, after })}
      >
        <div className="rounded-md border">
          <Table data-testid="admin-libraries">
            <TableHeader>
              <TableRow>
                <TableHead className="w-7 pl-2">
                  <span className="sr-only">Order</span>
                </TableHead>
                <TableHead>Name</TableHead>
                <TableHead>Type</TableHead>
                <TableHead>Folders</TableHead>
                <TableHead>Items</TableHead>
                <TableHead>Status</TableHead>
                <TableHead className="w-32" />
              </TableRow>
            </TableHeader>
            <TableBody>
              {libraries.isPending &&
                Array.from({ length: 2 }, (_, i) => (
                  <TableRow key={i}>
                    <TableCell colSpan={7}>
                      <Skeleton className="h-4 w-full" />
                    </TableCell>
                  </TableRow>
                ))}
              {libraries.data?.map((l) => {
                const progress = scans.find((s) => s.libraryId === l.id)
                return (
                  <SortableRow key={l.id} id={l.id} label={l.name}>
                    <TableCell className="font-medium">{l.name}</TableCell>
                    <TableCell>
                      <Badge variant="secondary">
                        {libraryTypeLabel(l.type)}
                      </Badge>
                    </TableCell>
                    <TableCell className="font-mono text-[0.6875rem] text-muted-foreground">
                      {l.folders.map((f) => (
                        <div
                          key={f.id}
                          title={f.path}
                          className="flex items-center gap-1.5"
                        >
                          {shortPath(f.path)}
                          {f.isOffline ? (
                            <Badge variant="destructive" className="font-sans">
                              Offline
                            </Badge>
                          ) : (
                            <WatchMark watch={f.watch} />
                          )}
                        </div>
                      ))}
                    </TableCell>
                    <TableCell className="text-muted-foreground tabular-nums">
                      {l.type === "Movies"
                        ? plural(l.counts.movies, "movie")
                        : l.type === "Music"
                          ? `${plural(l.counts.albums, "album")} · ${plural(l.counts.tracks, "song")}`
                          : `${plural(l.counts.series, "show")} · ${plural(l.counts.episodes, "episode")}`}
                    </TableCell>
                    <TableCell>
                      <ScanStatus
                        library={l}
                        progress={progress}
                        waiting={waiting.find((w) => w.libraryId === l.id)}
                      />
                    </TableCell>
                    <TableCell className="py-0.5 text-right">
                      {progress ? (
                        <Button
                          variant="ghost"
                          size="icon-sm"
                          aria-label={`Stop scanning ${l.name}`}
                          title="Stop scan"
                          onClick={() => cancel.mutate(l.id)}
                        >
                          <Icon icon={StopIcon} />
                        </Button>
                      ) : (
                        <Button
                          variant="ghost"
                          size="icon-sm"
                          aria-label={`Scan ${l.name}`}
                          title="Scan now"
                          onClick={() => scan.mutate(l.id)}
                        >
                          <Icon icon={RefreshIcon} />
                        </Button>
                      )}
                      {l.fetchFromInternet && (
                        <Button
                          variant="ghost"
                          size="icon-sm"
                          aria-label={`Refresh metadata of ${l.name}`}
                          title={
                            l.type === "Music"
                              ? "Refresh metadata: look every artist up again"
                              : "Refresh metadata: fetch everything from TMDB again"
                          }
                          disabled={!!progress}
                          onClick={() => refreshMetadata.mutate(l)}
                        >
                          <Icon icon={MetadataIcon} />
                        </Button>
                      )}
                      <Button
                        variant="ghost"
                        size="icon-sm"
                        aria-label={`Edit ${l.name}`}
                        title="Edit"
                        onClick={() => setEditing(l)}
                      >
                        <Icon icon={EditIcon} />
                      </Button>
                      <Button
                        variant="ghost"
                        size="icon-sm"
                        aria-label={`Remove ${l.name}`}
                        title="Remove"
                        onClick={() => setRemoving(l)}
                      >
                        <Icon icon={DeleteIcon} />
                      </Button>
                    </TableCell>
                  </SortableRow>
                )
              })}
              {libraries.data?.length === 0 && (
                <TableRow>
                  <TableCell
                    colSpan={7}
                    className="py-6 text-center text-muted-foreground"
                  >
                    No libraries yet.
                  </TableCell>
                </TableRow>
              )}
            </TableBody>
          </Table>
        </div>
      </SortableRows>

      <AddLibraryDialog
        open={adding}
        onOpenChange={setAdding}
        newType={newType}
        onSaved={(library) => toast.success(`Added ${library.name}, scanning…`)}
      />
      <AddLibraryDialog
        open={!!editing}
        onOpenChange={(open) => !open && setEditing(null)}
        library={editing ?? undefined}
        onSaved={(library) => toast.success(`Saved ${library.name}`)}
      />

      <AlertDialog
        open={!!removing}
        onOpenChange={(open) => !open && !remove.isPending && setRemoving(null)}
      >
        <AlertDialogContent>
          <AlertDialogHeader>
            <AlertDialogTitle>Remove {removing?.name}?</AlertDialogTitle>
            <AlertDialogDescription>
              StroopwafelCast forgets this library and everything it knows about
              it. Nothing on disk is deleted.
            </AlertDialogDescription>
          </AlertDialogHeader>
          <AlertDialogFooter>
            <AlertDialogCancel disabled={remove.isPending}>
              Cancel
            </AlertDialogCancel>
            <AlertDialogAction
              variant="destructive"
              disabled={remove.isPending}
              onClick={() => {
                if (!removing) return
                const library = removing
                remove.mutate(library.id, {
                  onSuccess: () => toast.success(`Removed ${library.name}`),
                  onError: () => toast.error(`Couldn't remove ${library.name}`),
                  onSettled: () => setRemoving(null),
                })
              }}
            >
              {remove.isPending && <Spinner data-icon="inline-start" />}
              Remove
            </AlertDialogAction>
          </AlertDialogFooter>
        </AlertDialogContent>
      </AlertDialog>
    </section>
  )
}

const PHASES: Record<ScanSnapshot["phase"], string> = {
  Queued: "Queued",
  Walking: "Listing folders",
  Saving: "Reading",
  Metadata: "Fetching metadata",
  Probing: "Probing",
}

/** Whether a folder is watched for new files; nothing while it's starting or when watching is off. */
function WatchMark({ watch }: { watch: Library["folders"][number]["watch"] }) {
  const [icon, label] =
    watch.state === "Watching"
      ? [WatchingIcon, "Watched: new files show up once they're copied in"]
      : watch.state === "NetworkShare"
        ? [
            NotWatchingIcon,
            `Not watched: a network share (${watch.detail}) doesn't report files copied onto its server. New files show up at the next scan.`,
          ]
        : watch.state === "Unavailable"
          ? [NotWatchingIcon, `Not watched: ${watch.detail}`]
          : watch.state === "LibraryOff"
            ? [NotWatchingIcon, "Not watched: turned off for this library"]
            : [null, ""]
  if (!icon) return null
  return (
    <span title={label} aria-label={label} className="flex">
      <Icon icon={icon} className="size-3.5 text-muted-foreground" />
    </span>
  )
}

/** Live progress while scanning, a copy being waited for, otherwise how the last scan went. */
function ScanStatus({
  library,
  progress,
  waiting,
}: {
  library: Library
  progress?: ScanSnapshot
  waiting?: WatchWait
}) {
  if (progress) {
    const [done, total] =
      progress.phase === "Probing"
        ? [progress.probesDone, progress.probesTotal]
        : progress.phase === "Metadata"
          ? [progress.metadataDone, progress.metadataTotal]
          : [progress.foldersDone, progress.foldersTotal]
    return (
      <div
        className="flex min-w-48 flex-col gap-1"
        title={progress.currentPath ?? undefined}
      >
        <span className="flex items-center gap-1.5">
          {progress.phase !== "Queued" && <Spinner className="size-3" />}
          {PHASES[progress.phase]}
          {total > 0 && (
            <span className="text-muted-foreground tabular-nums">
              {done}/{total}
            </span>
          )}
        </span>
        {progress.phase !== "Queued" && (
          <Progress
            value={total > 0 ? (done / total) * 100 : null}
            className="h-1 w-40"
          />
        )}
      </div>
    )
  }
  if (waiting)
    return (
      <span
        className="flex items-center gap-1.5 text-muted-foreground"
        title="New or changed files: scanned once the copying has finished"
      >
        <Icon icon={WaitingIcon} className="size-3.5" />
        {waiting.changing > 0 ? "Copying in…" : "New files · scanning soon"}
      </span>
    )
  if (!library.lastScanAt)
    return <span className="text-muted-foreground">Never scanned</span>
  const summary = library.lastScanSummary
  const detail = summary
    ? `${new Date(library.lastScanAt).toLocaleString()} · ${(summary.durationMs / 1000).toFixed(1)} s · ${summary.newFiles} new, ${summary.changedFiles} changed, ${summary.missingFiles} missing, ${summary.metadataUpdated} from TMDB, ${summary.unmatched} unmatched, ${summary.probed} probed`
    : new Date(library.lastScanAt).toLocaleString()
  const status = library.lastScanStatus
  return (
    <span
      className="flex items-center gap-1.5 text-muted-foreground"
      title={detail}
    >
      {status && status !== "Ok" && (
        <Badge variant={status === "Cancelled" ? "outline" : "destructive"}>
          {status}
        </Badge>
      )}
      {formatRelative(library.lastScanAt)}
    </span>
  )
}
