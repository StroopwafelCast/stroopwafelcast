import { useEffect, useRef, useState } from "react"
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query"
import { toast } from "sonner"
import { ApiError, fetchClient, unwrap, type Schemas } from "@/api/client"
import { JellyfinFlow } from "@/components/admin/import-jellyfin"
import { PlexFlow } from "@/components/admin/import-plex"
import { importStatusQuery as statusQuery } from "@/components/admin/import-shared"
import { Icon } from "@/components/icon"
import { Button } from "@/components/ui/button"
import {
  Dialog,
  DialogContent,
  DialogDescription,
  DialogHeader,
  DialogTitle,
} from "@/components/ui/dialog"
import { FieldError } from "@/components/ui/field"
import { Progress } from "@/components/ui/progress"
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
import { ImportIcon } from "@/lib/icons"

type ImportStatus = Schemas["ImportStatus"]
type UserResult = Schemas["ImportUserResult"]
type Unmatched = Schemas["ImportUnmatched"]
type Source = "jellyfin" | "plex"

const SOURCES: { source: Source; title: string; detail: string }[] = [
  {
    source: "jellyfin",
    title: "Jellyfin or Emby",
    detail: "Sign in to the server",
  },
  { source: "plex", title: "Plex", detail: "Sign in with Plex" },
]

/**
 * Administration → Import (M11): watch history from Jellyfin, Emby or Plex. A button per source opens the wizard in a
 * dialog (connect, then who becomes whom); its Preview (nothing written) lands on the page, then Import and the
 * report. The report stays until the next preview, so unmatched items can be fixed (Identify, a rescan) and the import
 * run again.
 */
export function ImportPanel() {
  const queryClient = useQueryClient()
  const status = useQuery({
    ...statusQuery(),
    refetchInterval: (query) =>
      query.state.data?.state === "Fetching" ||
      query.state.data?.state === "Importing"
        ? 1000
        : false,
  })
  const state = status.data?.state

  // Kept here, so closing the dialog or starting over keeps the sign-ins.
  const [jellyfinSession, setJellyfinSession] = useState<string | null>(null)
  const [plexSession, setPlexSession] = useState<string | null>(null)
  // The sign-in the preview used: the server ends it once the import is done, so it's forgotten here then too.
  const previewedWith = useRef<string | null>(null)

  // Once an import is done, every list, page and Home row may show something else.
  const previous = useRef(state)
  useEffect(() => {
    if (previous.current === "Importing" && state === "Done") {
      void queryClient.invalidateQueries()
      toast.success("Watch history imported")
      const ended = previewedWith.current
      if (ended) {
        setJellyfinSession((s) => (s === ended ? null : s))
        setPlexSession((s) => (s === ended ? null : s))
      }
      previewedWith.current = null
    }
    previous.current = state
  }, [state, queryClient])

  const clear = useMutation({
    mutationFn: () => unwrap(fetchClient.DELETE("/api/import")),
    onSuccess: () => queryClient.invalidateQueries(statusQuery()),
  })
  // The source stays while the dialog closes, so its title doesn't change during the exit animation.
  const [wizard, setWizard] = useState<{ source: Source; open: boolean }>({
    source: "jellyfin",
    open: false,
  })
  const open = (source: Source) => setWizard({ source, open: true })
  const close = () => setWizard((w) => ({ ...w, open: false }))
  const previewed = (session: string | null) => {
    previewedWith.current = session
    close()
  }

  return (
    <section className="flex flex-col gap-3 p-4">
      {!status.data ? (
        <Spinner />
      ) : state === "Idle" ? (
        <SourceChooser onPick={open} />
      ) : (
        <StatusView
          status={status.data}
          onClear={() => clear.mutate()}
          clearing={clear.isPending}
          onImportAgain={open}
        />
      )}
      <Dialog open={wizard.open} onOpenChange={(o) => !o && close()}>
        <DialogContent className="max-h-[calc(100svh-2rem)] overflow-y-auto sm:max-w-2xl">
          <DialogHeader>
            <DialogTitle>
              Import from{" "}
              {SOURCES.find((s) => s.source === wizard.source)?.title}
            </DialogTitle>
            <DialogDescription>
              {wizard.source === "plex"
                ? "Sign in, choose the server, then who becomes whom here."
                : "Sign in to the server, then choose who becomes whom here."}{" "}
              The preview shows what would change; nothing is written yet.
            </DialogDescription>
          </DialogHeader>
          {wizard.source === "jellyfin" ? (
            <JellyfinFlow
              session={jellyfinSession}
              onSession={setJellyfinSession}
              onPreviewed={previewed}
            />
          ) : (
            <PlexFlow
              session={plexSession}
              onSession={setPlexSession}
              onPreviewed={previewed}
            />
          )}
        </DialogContent>
      </Dialog>
    </section>
  )
}

/** Nothing imported yet (or started over): where from, in the middle of the page. */
function SourceChooser({ onPick }: { onPick: (source: Source) => void }) {
  return (
    <div className="flex min-h-[50svh] flex-col items-center justify-center gap-4 text-center">
      <div className="flex max-w-md flex-col items-center gap-1">
        <Icon icon={ImportIcon} className="mb-1 size-6 text-muted-foreground" />
        <h2 className="text-sm font-medium">Import watch history</h2>
        <p className="text-xs text-muted-foreground">
          Bring over what each person played, where they stopped and their
          favourites. Nothing on the other server changes, and nothing here is
          lost: importing again only adds what&apos;s new.
        </p>
      </div>
      <div className="flex flex-wrap justify-center gap-3">
        {SOURCES.map((s) => (
          <Button
            key={s.source}
            variant="outline"
            className="h-auto w-44 flex-col items-start gap-0 px-3 py-2 text-left"
            onClick={() => onPick(s.source)}
          >
            <span className="text-sm font-medium">{s.title}</span>
            <span className="text-xs font-normal text-muted-foreground">
              {s.detail}
            </span>
          </Button>
        ))}
      </div>
    </div>
  )
}

function StatusView({
  status,
  onClear,
  clearing,
  onImportAgain,
}: {
  status: ImportStatus
  onClear: () => void
  clearing: boolean
  onImportAgain: (source: Source) => void
}) {
  const queryClient = useQueryClient()
  const run = useMutation({
    mutationFn: () => unwrap(fetchClient.POST("/api/import/run")),
    onSuccess: (s) => queryClient.setQueryData(statusQuery().queryKey, s),
    onError: (e) =>
      toast.error(e instanceof ApiError ? e.message : "Couldn't import"),
  })
  const server = status.server
  const from = server
    ? `${server.name} (${server.product} ${server.version})`
    : "the server"
  const busy = status.state === "Fetching" || status.state === "Importing"
  const progress = status.progress

  return (
    <div className="flex flex-col gap-3" data-testid="import-status">
      <div className="flex flex-wrap items-center gap-2 text-xs">
        {busy && <Spinner className="size-3.5" />}
        <span className="font-medium">
          {status.state === "Fetching"
            ? `Fetching from ${from}…`
            : status.state === "Importing"
              ? "Importing…"
              : status.state === "Previewed"
                ? `Preview of the import from ${from}`
                : status.state === "Done"
                  ? `Imported from ${from}`
                  : "The import didn't work"}
        </span>
        {progress?.current && (
          <span className="text-muted-foreground">{progress.current}</span>
        )}
        {status.state === "Done" && status.finishedAt && (
          <span className="text-muted-foreground">
            {formatRelative(status.finishedAt)}
          </span>
        )}
      </div>
      {busy && (
        <Progress
          value={
            progress && progress.total > 0
              ? (progress.done / progress.total) * 100
              : null
          }
          className="h-1 max-w-xl"
        />
      )}
      {status.state === "Failed" && (
        <FieldError data-testid="import-error">{status.error}</FieldError>
      )}

      {status.users.length > 0 && (
        <ResultTable users={status.users} done={status.state === "Done"} />
      )}

      <div className="flex flex-wrap items-center gap-2">
        {status.state === "Previewed" && (
          <Button
            size="sm"
            disabled={run.isPending}
            onClick={() => run.mutate()}
          >
            {run.isPending ? (
              <Spinner data-icon="inline-start" />
            ) : (
              <Icon icon={ImportIcon} data-icon="inline-start" />
            )}
            Import
          </Button>
        )}
        {status.state === "Done" ? (
          <>
            <span className="text-xs text-muted-foreground">
              Import again from
            </span>
            {SOURCES.map((s) => (
              <Button
                key={s.source}
                size="sm"
                variant="outline"
                onClick={() => onImportAgain(s.source)}
              >
                {s.title}
              </Button>
            ))}
          </>
        ) : (
          status.state !== "Importing" && (
            <Button
              size="sm"
              variant={status.state === "Previewed" ? "ghost" : "outline"}
              disabled={clearing}
              onClick={onClear}
            >
              {status.state === "Fetching" ? "Stop" : "Start over"}
            </Button>
          )
        )}
      </div>

      {status.unmatched.length > 0 && (
        <UnmatchedList items={status.unmatched} />
      )}
    </div>
  )
}

function ResultTable({ users, done }: { users: UserResult[]; done: boolean }) {
  return (
    <div className="rounded-md border" data-testid="import-results">
      <Table>
        <TableHeader>
          <TableRow>
            <TableHead>Person</TableHead>
            <TableHead className="text-right">Matched</TableHead>
            <TableHead className="text-right">
              {done ? "Now played" : "Become played"}
            </TableHead>
            <TableHead className="text-right">Resume points</TableHead>
            <TableHead className="text-right">Favourites</TableHead>
            <TableHead
              className="text-right"
              title="Play counts, dates, a resume point cleared"
            >
              Updated
            </TableHead>
            <TableHead className="text-right">
              {done ? "Were the same" : "Already the same"}
            </TableHead>
            <TableHead className="text-right">Unmatched</TableHead>
          </TableRow>
        </TableHeader>
        <TableBody>
          {users.map((u) => (
            <TableRow key={`${u.sourceUserName}-${u.targetUserId}`}>
              <TableCell className="font-medium">
                {u.sourceUserName}
                {u.sourceUserName !== u.targetUserName && (
                  <span className="font-normal text-muted-foreground">
                    {" "}
                    → {u.targetUserName}
                  </span>
                )}
                {u.picture && (
                  <span className="font-normal text-muted-foreground">
                    {" "}
                    · {done ? "took" : "takes"} their picture
                  </span>
                )}
              </TableCell>
              <Num value={u.matched} of={u.items} />
              <Num value={u.newPlays} />
              <Num value={u.resumePoints} />
              <Num value={u.newFavorites} />
              <Num value={u.updated} />
              <Num value={u.same} />
              <Num value={u.unmatched} warn />
            </TableRow>
          ))}
        </TableBody>
      </Table>
    </div>
  )
}

function Num({
  value,
  of,
  warn,
}: {
  value: number
  of?: number
  warn?: boolean
}) {
  return (
    <TableCell
      className={`text-right tabular-nums ${value === 0 ? "text-muted-foreground" : warn ? "text-amber-600 dark:text-amber-400" : ""}`}
    >
      {value.toLocaleString()}
      {of !== undefined && (
        <span className="text-muted-foreground"> of {of.toLocaleString()}</span>
      )}
    </TableCell>
  )
}

const SHOWN = 200

function UnmatchedList({ items }: { items: Unmatched[] }) {
  const [all, setAll] = useState(false)
  const shown = all ? items : items.slice(0, SHOWN)
  return (
    <div className="flex flex-col gap-1.5" data-testid="import-unmatched">
      <p className="text-xs">
        <span className="font-medium">
          {plural(items.length, "item")} not found here
        </span>
        <span className="text-muted-foreground">
          {" "}
          · fix them with Identify or a rescan, then import again
        </span>
      </p>
      <div className="rounded-md border">
        <Table>
          <TableHeader>
            <TableRow>
              <TableHead>Title</TableHead>
              <TableHead>Person</TableHead>
              <TableHead>Why</TableHead>
              <TableHead>File there</TableHead>
            </TableRow>
          </TableHeader>
          <TableBody>
            {shown.map((u, i) => (
              <TableRow key={i}>
                <TableCell className="font-medium">{title(u)}</TableCell>
                <TableCell className="text-muted-foreground">
                  {u.sourceUserName}
                </TableCell>
                <TableCell className="text-muted-foreground">
                  {u.reason}
                </TableCell>
                <TableCell
                  className="max-w-80 truncate font-mono text-[0.6875rem] text-muted-foreground"
                  title={u.path ?? undefined}
                >
                  {u.path}
                </TableCell>
              </TableRow>
            ))}
          </TableBody>
        </Table>
      </div>
      {items.length > SHOWN && !all && (
        <Button
          size="sm"
          variant="ghost"
          className="self-start"
          onClick={() => setAll(true)}
        >
          Show all {items.length.toLocaleString()}
        </Button>
      )}
    </div>
  )
}

function title(u: Unmatched) {
  if (u.kind === "Episode") {
    const number =
      u.season != null && u.episode != null
        ? ` S${String(u.season).padStart(2, "0")}E${String(u.episode).padStart(2, "0")}`
        : ""
    return `${u.seriesTitle ?? "?"}${number} · ${u.title}`
  }
  return u.year ? `${u.title} (${u.year})` : u.title
}
