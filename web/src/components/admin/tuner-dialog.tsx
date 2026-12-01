import { useState } from "react"
import { useMutation, useQuery } from "@tanstack/react-query"
import { toast } from "sonner"
import {
  ApiError,
  fetchClient,
  unwrap,
  type LiveTuner,
  type TunerDevice,
} from "@/api/client"
import { liveSourcesQuery, tunerDevicesQuery } from "@/api/queries"
import { Icon } from "@/components/icon"
import { Badge } from "@/components/ui/badge"
import { Button } from "@/components/ui/button"
import {
  Dialog,
  DialogClose,
  DialogContent,
  DialogDescription,
  DialogFooter,
  DialogHeader,
  DialogTitle,
} from "@/components/ui/dialog"
import {
  Field,
  FieldDescription,
  FieldError,
  FieldGroup,
  FieldLabel,
} from "@/components/ui/field"
import { Input } from "@/components/ui/input"
import { Progress } from "@/components/ui/progress"
import { Spinner } from "@/components/ui/spinner"
import { plural } from "@/lib/format"
import { TunerIcon } from "@/lib/icons"
import { cn } from "@/lib/utils"

/** "−48 dBm · 27 dB": strength, then quality (C/N). */
export function signalText(
  dbm: number | null | undefined,
  percent: number | null | undefined,
  cnr: number | null | undefined
) {
  const parts = [
    dbm != null
      ? `${Math.round(dbm).toString().replace("-", "−")} dBm`
      : percent != null
        ? `${Math.round(percent)} %`
        : null,
    cnr != null ? `${cnr.toFixed(0)} dB` : null,
  ].filter(Boolean)
  return parts.join(" · ")
}

/** "antenna and cable" from the delivery systems a device supports. */
function receives(device: TunerDevice) {
  const kinds = [
    device.systems.some((s) => s === "DvbT" || s === "DvbT2")
      ? "antenna"
      : null,
    device.systems.includes("DvbC") ? "cable" : null,
  ].filter(Boolean)
  return kinds.length === 2 ? "antenna and cable" : (kinds[0] ?? "")
}

/** A short default name: "Hauppauge WinTV-dualHD" → "WinTV-dualHD". */
function defaultName(device: TunerDevice) {
  return device.name.replace(/^Hauppauge\s+/i, "").slice(0, 128)
}

/**
 * Adds a TV tuner: the devices on the server (looked for every 3 s, so a stick plugged in now shows up), a name, then
 * the scan as it goes (frequency, channels found with their signal) and what it found. Closing early keeps the scan
 * going; the tuner's row shows it. With `tuner`, renames it.
 */
export function TunerDialog({
  open,
  onOpenChange,
  tuner,
  onChanged,
}: {
  open: boolean
  onOpenChange: (open: boolean) => void
  tuner?: LiveTuner
  onChanged: () => void
}) {
  return (
    <Dialog open={open} onOpenChange={onOpenChange}>
      <DialogContent className="sm:max-w-lg">
        {open &&
          (tuner ? (
            <RenameForm tuner={tuner} onDone={onChanged} />
          ) : (
            <AddFlow
              onChanged={onChanged}
              onClose={() => onOpenChange(false)}
            />
          ))}
      </DialogContent>
    </Dialog>
  )
}

function RenameForm({
  tuner,
  onDone,
}: {
  tuner: LiveTuner
  onDone: () => void
}) {
  const [name, setName] = useState(tuner.name)
  const save = useMutation({
    mutationFn: () =>
      unwrap(
        fetchClient.PUT("/api/livetv/tuners/{id}", {
          params: { path: { id: tuner.id } },
          body: { name, deviceKey: null },
        })
      ),
    onSuccess: () => {
      toast.success("Saved")
      onDone()
    },
  })
  const error = save.error instanceof ApiError ? save.error : null
  return (
    <form
      onSubmit={(e) => {
        e.preventDefault()
        save.mutate()
      }}
      className="contents"
    >
      <DialogHeader>
        <DialogTitle>Rename {tuner.name}</DialogTitle>
        <DialogDescription>{tuner.deviceName}</DialogDescription>
      </DialogHeader>
      <FieldGroup>
        <Field data-invalid={!!error?.fieldError("name") || undefined}>
          <FieldLabel htmlFor="tuner-name">Name</FieldLabel>
          <Input
            id="tuner-name"
            value={name}
            onChange={(e) => setName(e.target.value)}
            required
            autoFocus
          />
          <FieldError>{error?.fieldError("name")}</FieldError>
        </Field>
      </FieldGroup>
      <DialogFooter>
        <DialogClose render={<Button type="button" variant="ghost" />}>
          Cancel
        </DialogClose>
        <Button type="submit" disabled={save.isPending}>
          {save.isPending && <Spinner data-icon="inline-start" />}
          Save
        </Button>
      </DialogFooter>
    </form>
  )
}

function AddFlow({
  onChanged,
  onClose,
}: {
  onChanged: () => void
  onClose: () => void
}) {
  const [added, setAdded] = useState<string | null>(null)
  return added ? (
    <ScanView tunerId={added} onClose={onClose} />
  ) : (
    <PickDevice
      onAdded={(id) => {
        setAdded(id)
        onChanged()
      }}
    />
  )
}

function PickDevice({ onAdded }: { onAdded: (id: string) => void }) {
  const devices = useQuery(tunerDevicesQuery())
  const [picked, setPicked] = useState<string | null>(null)
  const [name, setName] = useState("")
  const list = devices.data ?? []
  const free = list.filter((d) => !d.sourceId && !d.error)
  const device =
    list.find((d) => d.key === picked) ?? (free.length === 1 ? free[0] : null)
  const add = useMutation({
    mutationFn: () =>
      unwrap(
        fetchClient.POST("/api/livetv/tuners", {
          body: {
            name: name.trim() || (device ? defaultName(device) : ""),
            deviceKey: device?.key ?? null,
          },
        })
      ),
    onSuccess: (tuner) => onAdded(tuner.id),
  })
  const error = add.error instanceof ApiError ? add.error : null

  return (
    <form
      className="contents"
      onSubmit={(e) => {
        e.preventDefault()
        if (device) add.mutate()
      }}
    >
      <DialogHeader>
        <DialogTitle>Add TV tuner</DialogTitle>
        <DialogDescription>
          A DVB stick on this server (such as a Hauppauge WinTV).
          StroopwafelCast scans it for free-to-air channels; their guide comes
          from the broadcast.
        </DialogDescription>
      </DialogHeader>
      <FieldGroup>
        <Field>
          <FieldLabel>Device</FieldLabel>
          {devices.isPending ? (
            <p className="flex items-center gap-1.5 text-xs text-muted-foreground">
              <Spinner className="size-3" /> Looking for tuners…
            </p>
          ) : list.length === 0 ? (
            <div
              className="flex items-center gap-2 rounded-md border border-dashed p-3 text-xs text-muted-foreground"
              data-testid="no-tuners"
            >
              <Spinner className="size-3" />
              No TV tuner found. Plug in a DVB stick; StroopwafelCast looks
              every few seconds.
            </div>
          ) : (
            <div
              className="flex flex-col gap-1"
              role="radiogroup"
              aria-label="Device"
            >
              {list.map((d) => {
                const disabled = !!d.sourceId || !!d.error
                const selected = device?.key === d.key
                return (
                  <button
                    key={d.key}
                    type="button"
                    role="radio"
                    aria-checked={selected}
                    disabled={disabled}
                    onClick={() => setPicked(d.key)}
                    className={cn(
                      "flex items-center gap-3 rounded-md border px-3 py-2 text-left transition-colors",
                      selected
                        ? "border-primary bg-primary/5"
                        : "hover:bg-muted/50",
                      disabled && "cursor-not-allowed opacity-60"
                    )}
                  >
                    <Icon
                      icon={TunerIcon}
                      className="size-4 shrink-0 text-muted-foreground"
                    />
                    <span className="flex min-w-0 flex-1 flex-col">
                      <span className="truncate text-xs font-medium">
                        {d.name}
                      </span>
                      <span className="truncate text-[0.6875rem] text-muted-foreground">
                        {d.error ??
                          `${plural(d.tuners, "tuner")} · ${receives(d)}`}
                      </span>
                    </span>
                    {d.sourceId && <Badge variant="outline">Added</Badge>}
                  </button>
                )
              })}
            </div>
          )}
          {error?.fieldError("deviceKey") && (
            <FieldError>{error.fieldError("deviceKey")}</FieldError>
          )}
        </Field>
        <Field data-invalid={!!error?.fieldError("name") || undefined}>
          <FieldLabel htmlFor="tuner-name">Name</FieldLabel>
          <Input
            id="tuner-name"
            value={name}
            onChange={(e) => setName(e.target.value)}
          />
          <FieldDescription>
            Receives antenna TV (DVB-T and DVB-T2). An active antenna needs its
            own power: the stick doesn't power it.
          </FieldDescription>
          <FieldError>{error?.fieldError("name")}</FieldError>
        </Field>
        {error && !error.problem?.errors && (
          <FieldError>{error.message}</FieldError>
        )}
      </FieldGroup>
      <DialogFooter>
        <DialogClose render={<Button type="button" variant="ghost" />}>
          Cancel
        </DialogClose>
        <Button type="submit" disabled={!device || add.isPending}>
          {add.isPending && <Spinner data-icon="inline-start" />}
          Add and scan
        </Button>
      </DialogFooter>
    </form>
  )
}

/** The scan as it goes, then what it found. */
function ScanView({
  tunerId,
  onClose,
}: {
  tunerId: string
  onClose: () => void
}) {
  const sources = useQuery({ ...liveSourcesQuery(), refetchInterval: 1000 })
  const tuner = sources.data?.tuners.find((t) => t.id === tunerId)
  const stop = useMutation({
    mutationFn: () =>
      unwrap(
        fetchClient.POST("/api/livetv/tuners/{id}/stop-scan", {
          params: { path: { id: tunerId } },
        })
      ),
  })
  const scanning = !tuner || tuner.scanning
  const progress = tuner?.progress
  const found = progress?.found ?? []
  const summary = tuner?.summary

  return (
    <>
      <DialogHeader>
        <DialogTitle>
          {scanning ? `Scanning ${tuner?.name ?? ""}` : `${tuner?.name}: done`}
        </DialogTitle>
        <DialogDescription>
          {scanning
            ? "Trying every antenna channel. This takes about a minute; you can close this, the scan goes on."
            : "The channels are in Live TV, with the guide from the broadcast."}
        </DialogDescription>
      </DialogHeader>
      {scanning ? (
        <div className="flex flex-col gap-3" data-testid="tuner-scan">
          <Progress
            value={
              progress && progress.total > 0
                ? (progress.done / progress.total) * 100
                : null
            }
            className="h-1"
          />
          <p className="flex items-center gap-1.5 text-xs text-muted-foreground tabular-nums">
            <Spinner className="size-3" />
            {progress?.current ?? "Getting the tuners ready…"}
            {progress && progress.total > 0 && (
              <span className="ml-auto">
                {progress.done} of {progress.total}
              </span>
            )}
          </p>
          <FoundList
            rows={found.map((f) => ({
              name: f.name,
              frequency: f.frequency,
              signal: signalText(f.signalDbm, f.signalPercent, f.cnrDb),
            }))}
          />
        </div>
      ) : (
        <div className="flex flex-col gap-3" data-testid="tuner-scan-done">
          {summary && summary.channels > 0 ? (
            <>
              <p className="text-xs">
                Found {plural(summary.channels, "channel")} on{" "}
                {summary.muxes
                  .map((m) => m.label.replace(/^UHF \d+ · /, ""))
                  .join(", ")}
                {summary.encrypted > 0 &&
                  ` · ${plural(summary.encrypted, "encrypted channel")} skipped`}
                {summary.radio > 0 &&
                  ` · ${plural(summary.radio, "radio station")} skipped`}
              </p>
              <FoundList
                rows={summary.muxes.map((m) => ({
                  name: `${plural(m.channels, "channel")}${m.network ? ` · ${m.network}` : ""}`,
                  frequency: m.label,
                  signal: signalText(m.signalDbm, m.signalPercent, m.cnrDb),
                }))}
              />
            </>
          ) : (
            <p
              className="text-xs text-destructive"
              data-testid="tuner-scan-error"
            >
              {tuner?.lastError ?? "No channels found."}
            </p>
          )}
        </div>
      )}
      <DialogFooter>
        {scanning ? (
          <>
            <Button
              variant="ghost"
              onClick={() => stop.mutate()}
              disabled={stop.isPending}
            >
              Stop
            </Button>
            <Button variant="outline" onClick={onClose}>
              Hide
            </Button>
          </>
        ) : (
          <Button onClick={onClose}>Done</Button>
        )}
      </DialogFooter>
    </>
  )
}

function FoundList({
  rows,
}: {
  rows: { name: string; frequency: string; signal: string }[]
}) {
  if (rows.length === 0) return null
  return (
    <ul className="flex max-h-48 flex-col overflow-y-auto rounded-md border text-xs">
      {rows.map((r, i) => (
        <li
          key={`${r.frequency}-${r.name}-${i}`}
          className="flex items-center gap-2 border-b px-3 py-1 last:border-b-0"
          data-testid="tuner-found"
        >
          <span className="min-w-0 flex-1 truncate font-medium">{r.name}</span>
          <span className="shrink-0 text-muted-foreground tabular-nums">
            {r.frequency}
          </span>
          {r.signal && (
            <span className="w-28 shrink-0 text-right text-muted-foreground tabular-nums">
              {r.signal}
            </span>
          )}
        </li>
      ))}
    </ul>
  )
}
