import type { ReactNode } from "react"
import { Link } from "@tanstack/react-router"
import { useMutation, useQueryClient } from "@tanstack/react-query"
import { toast } from "sonner"
import { $api, ApiError, fetchClient, unwrap, type Schemas } from "@/api/client"
import { Icon } from "@/components/icon"
import { Button } from "@/components/ui/button"
import {
  Select,
  SelectContent,
  SelectItem,
  SelectTrigger,
  SelectValue,
} from "@/components/ui/select"
import { Skeleton } from "@/components/ui/skeleton"
import {
  Table,
  TableBody,
  TableCell,
  TableHead,
  TableHeader,
  TableRow,
} from "@/components/ui/table"
import { formatBytes, formatDate, formatRelative } from "@/lib/format"
import { AlertIcon, DownloadIcon } from "@/lib/icons"
import { gpuLabel, hardwareOptionLabel } from "@/lib/transcoding"

type Storage = Schemas["SystemStorage"]

const WARN = "text-amber-600 dark:text-amber-400"

/** A titled box of label/value rows. */
function Facts({ title, children }: { title: string; children: ReactNode }) {
  return (
    <section className="rounded-md border">
      <h2 className="flex h-8 items-center border-b px-3 text-xs font-medium">
        {title}
      </h2>
      <dl className="grid grid-cols-[7.5rem_minmax(0,1fr)] gap-x-3 gap-y-1 px-3 py-2 text-xs">
        {children}
      </dl>
    </section>
  )
}

function Fact({ label, children }: { label: string; children: ReactNode }) {
  return (
    <>
      <dt className="text-muted-foreground">{label}</dt>
      <dd className="min-w-0 break-words">{children}</dd>
    </>
  )
}

function Problem({ children }: { children: ReactNode }) {
  return (
    <span className={`inline-flex items-center gap-1 ${WARN}`}>
      <Icon icon={AlertIcon} className="size-3 shrink-0" />
      {children}
    </span>
  )
}

const mono = "font-mono text-[0.6875rem]"

/** A choice of how video is converted, saved at once. */
function TranscodingSelect({
  setting,
  label,
  value,
  items,
}: {
  setting: "hardware" | "hdr"
  label: string
  value: string
  items: { value: string; label: string }[]
}) {
  const queryClient = useQueryClient()
  const save = useMutation({
    mutationFn: (choice: string) =>
      unwrap(
        fetchClient.PUT("/api/system/transcoding", {
          body: { [setting]: choice },
        })
      ),
    onSettled: () =>
      void queryClient.invalidateQueries({
        queryKey: ["get", "/api/system/status"],
      }),
    onError: (error) =>
      toast.error(
        error instanceof ApiError ? error.message : "Couldn't change it"
      ),
  })
  return (
    <Select
      items={items}
      value={save.isPending ? save.variables : value}
      onValueChange={(v) => v && save.mutate(v as string)}
      disabled={save.isPending}
    >
      <SelectTrigger
        className="w-52"
        aria-label={label}
        data-testid={
          setting === "hardware" ? "transcoding-choice" : "hdr-choice"
        }
      >
        <SelectValue />
      </SelectTrigger>
      <SelectContent>
        {items.map((i) => (
          <SelectItem key={i.value} value={i.value}>
            {i.label}
          </SelectItem>
        ))}
      </SelectContent>
    </Select>
  )
}

/** What converts video: Automatic, or one of what the server found (a GPU, the processor). */
function HardwareChoice({
  hardware,
}: {
  hardware: Schemas["TranscodingChoice"]
}) {
  const options = hardware.options
  if (!options || options.length < 2) return null
  return (
    <TranscodingSelect
      setting="hardware"
      label="Transcoding hardware"
      value={hardware.choice}
      items={[
        { value: "auto", label: "Automatic" },
        ...options.map((o) => ({ value: o.id, label: hardwareOptionLabel(o) })),
      ]}
    />
  )
}

/** Where Intel or AMD graphics convert HDR; Automatic says which of the two it is here. */
function HdrChoice({ hdr }: { hdr: Schemas["HdrChoice"] }) {
  return (
    <TranscodingSelect
      setting="hdr"
      label="HDR conversion"
      value={hdr.choice}
      items={[
        {
          value: "auto",
          label: `Automatic (${hdr.autoOnGraphics ? "graphics" : "processor"})`,
        },
        { value: "cpu", label: "Processor (better colours)" },
        { value: "graphics", label: "Graphics (faster)" },
      ]}
    />
  )
}

/** Is this install healthy: the app, its tools and devices, the disks it uses and what's in its data folder. */
export function StatusPanel() {
  const status = $api.useQuery("get", "/api/system/status", undefined, {
    refetchInterval: 10_000,
    refetchIntervalInBackground: false,
  })
  const storage = $api.useQuery("get", "/api/system/storage")

  const s = status.data
  return (
    <div className="flex flex-col gap-4 p-4">
      {!s ? (
        <div className="grid gap-4 lg:grid-cols-2">
          <Skeleton className="h-40" />
          <Skeleton className="h-40" />
        </div>
      ) : (
        <div className="grid items-start gap-4 lg:grid-cols-2">
          <Facts title="StroopwafelCast">
            <Fact label="Version">
              <span data-testid="status-version">
                {s.app.version}
                {s.app.commit && (
                  <span className="text-muted-foreground">
                    {" "}
                    · {s.app.commit}
                  </span>
                )}
              </span>
            </Fact>
            <Fact label="Started">
              <span title={new Date(s.app.startedAt).toLocaleString()}>
                {formatRelative(s.app.startedAt)}
              </span>
            </Fact>
            <Fact label="Log today">
              {s.log.warnings + s.log.errors === 0 ? (
                "No warnings or errors"
              ) : (
                <Link
                  to="/admin"
                  search={{
                    tab: "logs",
                    level: s.log.errors > 0 ? "errors" : "warnings",
                  }}
                  className={`hover:underline ${s.log.errors > 0 ? "text-destructive" : WARN}`}
                >
                  {[
                    s.log.errors > 0 &&
                      `${s.log.errors} ${s.log.errors === 1 ? "error" : "errors"}`,
                    s.log.warnings > 0 &&
                      `${s.log.warnings} ${s.log.warnings === 1 ? "warning" : "warnings"}`,
                  ]
                    .filter(Boolean)
                    .join(" · ")}
                </Link>
              )}
            </Fact>
            <Fact label="Data folder">
              <span className={mono}>{s.app.dataDir}</span>
            </Fact>
            <Fact label="Runs on">
              {s.app.os}
              {s.app.container && " · container"}
              {s.app.service && " · Windows service"}
            </Fact>
            <Fact label="Time zone">{s.app.timeZone}</Fact>
            <Fact label=".NET">{s.app.runtime}</Fact>
            <Fact label="Memory">
              {formatBytes(s.app.memoryBytes)} · {s.app.processors} CPUs
            </Fact>
          </Facts>
          <Facts title="Tools and devices">
            <Fact label="ffmpeg">
              {s.tools.ffmpegPath ? (
                <>
                  {s.tools.ffmpegVersion}{" "}
                  <span className={`text-muted-foreground ${mono}`}>
                    {s.tools.ffmpegPath}
                  </span>
                </>
              ) : (
                <Problem>Not found: nothing is converted</Problem>
              )}
            </Fact>
            {!s.tools.ffprobePath && (
              <Fact label="ffprobe">
                <Problem>Not found: files aren&apos;t probed</Problem>
              </Fact>
            )}
            <Fact label="Transcoding">
              <span
                className="flex flex-wrap items-center gap-x-2 gap-y-1"
                data-testid="status-transcoding"
              >
                {s.tools.transcoding.available && (
                  <HardwareChoice hardware={s.tools.hardware} />
                )}
                <span>
                  {!s.tools.transcoding.available
                    ? "Not available"
                    : (gpuLabel(
                        s.tools.transcoding.encoder,
                        s.tools.transcoding.device
                      ) ??
                      (s.tools.transcoding.encoder === "Cpu"
                        ? "On the CPU"
                        : "Checking the GPU…"))}
                  {s.tools.transcoding.available &&
                    s.tools.transcoding.max > 0 && (
                      <span className="text-muted-foreground">
                        {" "}
                        · {s.tools.transcoding.running} of{" "}
                        {s.tools.transcoding.max} running
                      </span>
                    )}
                </span>
              </span>
            </Fact>
            {s.tools.hardware.hdr && (
              <Fact label="HDR conversion">
                <HdrChoice hdr={s.tools.hardware.hdr} />
              </Fact>
            )}
            <Fact label="TMDB">
              {!s.tools.tmdb.configured ? (
                <Problem>
                  Off: no online metadata for movies and TV shows
                </Problem>
              ) : s.tools.tmdb.keyRejected ? (
                <Problem>
                  Rejected the API key: set another in Metadata fetching
                </Problem>
              ) : s.tools.tmdb.lastError ? (
                <Problem>
                  {s.tools.tmdb.lastError}
                  {s.tools.tmdb.lastErrorAt &&
                    ` (${formatRelative(s.tools.tmdb.lastErrorAt)})`}
                </Problem>
              ) : (
                "Connected"
              )}
            </Fact>
            {s.tools.dab && (
              <Fact label="welle-cli">
                {s.tools.welleCliPath ? (
                  <span className={mono}>{s.tools.welleCliPath}</span>
                ) : (
                  <Problem>{s.tools.welleCliProblem ?? "Not found"}</Problem>
                )}
              </Fact>
            )}
            {s.tvTuners && (
              <Fact label="TV tuners">
                {s.tvTuners.length === 0 ? (
                  <span className="text-muted-foreground">None connected</span>
                ) : (
                  s.tvTuners.map((d) => (
                    <div key={d.name}>
                      {d.name}
                      {d.error ? (
                        <>
                          {" "}
                          <Problem>{d.error}</Problem>
                        </>
                      ) : (
                        <span className="text-muted-foreground">
                          {" "}
                          · {d.tuners.join(", ")}
                        </span>
                      )}
                    </div>
                  ))
                )}
              </Fact>
            )}
            {s.radioSticks && (
              <Fact label="Radio tuners">
                {s.radioSticks.length === 0 ? (
                  <span className="text-muted-foreground">None connected</span>
                ) : (
                  s.radioSticks.map((d) => (
                    <div key={d.name}>
                      {d.name}
                      <span className="text-muted-foreground">
                        {" "}
                        · {d.state ?? "not in use"}
                      </span>
                    </div>
                  ))
                )}
              </Fact>
            )}
          </Facts>
        </div>
      )}

      {!storage.data ? (
        <Skeleton className="h-48" />
      ) : (
        <>
          <Disks disks={storage.data.disks} />
          <DataFolder data={storage.data.data} />
          {storage.data.backups.length > 0 && (
            <Backups backups={storage.data.backups} />
          )}
        </>
      )}
    </div>
  )
}

function Disks({ disks }: { disks: Storage["disks"] }) {
  return (
    <div className="rounded-md border">
      <Table>
        <TableHeader>
          <TableRow>
            <TableHead>Disk</TableHead>
            <TableHead className="w-64">Space</TableHead>
            <TableHead>On it</TableHead>
          </TableRow>
        </TableHeader>
        <TableBody>
          {disks.map((d) => {
            const used =
              d.totalBytes && d.freeBytes != null
                ? (d.totalBytes - d.freeBytes) / d.totalBytes
                : null
            const offline = d.uses.every((u) => u.offline)
            return (
              <TableRow key={`${d.mountPoint}-${d.uses[0]?.path}`}>
                <TableCell className="max-w-72">
                  <div className={`truncate ${mono}`} title={d.mountPoint}>
                    {d.mountPoint}
                  </div>
                  {d.type && (
                    <div className="text-[0.6875rem] text-muted-foreground">
                      {d.type}
                      {d.network && " · network share"}
                    </div>
                  )}
                </TableCell>
                <TableCell>
                  {used !== null ? (
                    <div className="flex flex-col gap-1">
                      <div className="h-1.5 w-full overflow-hidden rounded-full bg-muted">
                        <div
                          className={`h-full ${used > 0.9 ? "bg-destructive" : "bg-foreground/60"}`}
                          style={{ width: `${Math.round(used * 100)}%` }}
                        />
                      </div>
                      <span className="text-[0.6875rem] text-muted-foreground tabular-nums">
                        {formatBytes(d.freeBytes!)} free of{" "}
                        {formatBytes(d.totalBytes!)}
                      </span>
                    </div>
                  ) : offline ? (
                    <span className="text-muted-foreground">Offline</span>
                  ) : (
                    <Problem>Not reachable</Problem>
                  )}
                </TableCell>
                <TableCell className="text-muted-foreground">
                  {d.uses.map((u, i) => (
                    <span key={u.path} title={u.path}>
                      {i > 0 && ", "}
                      <span className={u.offline ? "line-through" : ""}>
                        {u.name}
                      </span>
                    </span>
                  ))}
                </TableCell>
              </TableRow>
            )
          })}
        </TableBody>
      </Table>
    </div>
  )
}

function DataFolder({ data }: { data: Storage["data"] }) {
  const queryClient = useQueryClient()
  const clear = useMutation({
    mutationFn: (key: string) =>
      unwrap(
        fetchClient.POST("/api/system/caches/{key}/clear", {
          params: { path: { key } },
        })
      ),
    onSuccess: (result) => {
      toast.success(`Freed ${formatBytes(result.freedBytes)}`)
      void queryClient.invalidateQueries({
        queryKey: ["get", "/api/system/storage"],
      })
    },
    onError: (error) =>
      toast.error(
        error instanceof ApiError ? error.message : "Couldn't clear it"
      ),
  })
  const total = data.reduce((sum, d) => sum + d.bytes, 0)
  return (
    <div className="rounded-md border">
      <Table>
        <TableHeader>
          <TableRow>
            <TableHead>In the data folder</TableHead>
            <TableHead className="w-24 text-right">Files</TableHead>
            <TableHead className="w-24 text-right">Size</TableHead>
            <TableHead className="w-20" />
          </TableRow>
        </TableHeader>
        <TableBody>
          {data
            .filter((d) => d.bytes > 0 || d.key === "database")
            .map((d) => (
              <TableRow key={d.key} data-testid={`data-${d.key}`}>
                <TableCell>{d.name}</TableCell>
                <TableCell className="text-right text-muted-foreground tabular-nums">
                  {d.files.toLocaleString()}
                </TableCell>
                <TableCell className="text-right tabular-nums">
                  {formatBytes(d.bytes)}
                </TableCell>
                <TableCell className="py-0.5 text-right">
                  {d.clearable && (
                    <Button
                      size="xs"
                      variant="outline"
                      disabled={d.bytes === 0 || clear.isPending}
                      onClick={() => clear.mutate(d.key)}
                    >
                      Clear
                    </Button>
                  )}
                </TableCell>
              </TableRow>
            ))}
          <TableRow className="hover:bg-transparent">
            <TableCell className="font-medium">Total</TableCell>
            <TableCell />
            <TableCell className="text-right font-medium tabular-nums">
              {formatBytes(total)}
            </TableCell>
            <TableCell />
          </TableRow>
        </TableBody>
      </Table>
    </div>
  )
}

function Backups({ backups }: { backups: Storage["backups"] }) {
  return (
    <div className="rounded-md border">
      <Table>
        <TableHeader>
          <TableRow>
            <TableHead>Database backups</TableHead>
            <TableHead className="w-24 text-right">Size</TableHead>
            <TableHead className="w-20" />
          </TableRow>
        </TableHeader>
        <TableBody>
          {backups.map((b) => (
            <TableRow key={b.name}>
              <TableCell title={new Date(b.madeAt).toLocaleString()}>
                {formatDate(b.madeAt)}
              </TableCell>
              <TableCell className="text-right tabular-nums">
                {formatBytes(b.bytes)}
              </TableCell>
              <TableCell className="py-0.5 text-right">
                <Button
                  size="icon-xs"
                  variant="ghost"
                  aria-label="Download"
                  nativeButton={false}
                  render={
                    <a
                      href={`/api/system/backups/${encodeURIComponent(b.name)}`}
                      download
                    />
                  }
                >
                  <Icon icon={DownloadIcon} />
                </Button>
              </TableCell>
            </TableRow>
          ))}
        </TableBody>
      </Table>
    </div>
  )
}
