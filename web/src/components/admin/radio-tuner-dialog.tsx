import { useState } from "react"
import { useMutation, useQuery } from "@tanstack/react-query"
import { toast } from "sonner"
import { ApiError, fetchClient, unwrap, type RadioTuner } from "@/api/client"
import { radioDevicesQuery, radioSourcesQuery } from "@/api/queries"
import { Icon } from "@/components/icon"
import { Badge } from "@/components/ui/badge"
import { Button } from "@/components/ui/button"
import { Checkbox } from "@/components/ui/checkbox"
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
import { SignalBars } from "@/components/live/signal-bars"
import { plural } from "@/lib/format"
import { RadioIcon } from "@/lib/icons"
import { cn } from "@/lib/utils"

/**
 * Administration → Radio → Add ▾ → Radio tuner: pick an RTL-SDR stick, FM and/or DAB+, then the scan (live progress,
 * a summary). With `tuner`: rename it or change its bands (a change of bands scans again).
 */
export function RadioTunerDialog({
  open,
  tuner,
  onClose,
}: {
  open: boolean
  tuner?: RadioTuner
  onClose: () => void
}) {
  const [scanning, setScanning] = useState<string | null>(null)
  const close = () => {
    setScanning(null)
    onClose()
  }
  return (
    <Dialog open={open} onOpenChange={(o) => !o && close()}>
      <DialogContent className="sm:max-w-md">
        {scanning ? (
          <ScanView tunerId={scanning} onClose={close} />
        ) : tuner ? (
          <EditForm tuner={tuner} onDone={close} />
        ) : (
          open && <PickDevice onAdded={setScanning} />
        )}
      </DialogContent>
    </Dialog>
  )
}

function Bands({
  fm,
  dab,
  onFm,
  onDab,
  dabProblem,
}: {
  fm: boolean
  dab: boolean
  onFm: (v: boolean) => void
  onDab: (v: boolean) => void
  dabProblem?: string | null
}) {
  return (
    <Field>
      <FieldLabel>Bands</FieldLabel>
      <div className="flex gap-4 text-xs">
        <label className="flex items-center gap-1.5">
          <Checkbox checked={fm} onCheckedChange={(v) => onFm(!!v)} />
          FM
        </label>
        <label className="flex items-center gap-1.5">
          <Checkbox checked={dab} onCheckedChange={(v) => onDab(!!v)} />
          DAB+
        </label>
      </div>
      <FieldDescription>
        {dabProblem ??
          "A station on both (the same code) becomes one station: it plays DAB+ when that comes in well, FM otherwise."}
      </FieldDescription>
    </Field>
  )
}

function PickDevice({ onAdded }: { onAdded: (id: string) => void }) {
  const devices = useQuery(radioDevicesQuery())
  const [picked, setPicked] = useState<string | null>(null)
  const [name, setName] = useState("")
  const [fm, setFm] = useState(true)
  const [dab, setDab] = useState(true)
  const list = devices.data?.devices ?? []
  const free = list.filter((d) => !d.added)
  const device =
    list.find((d) => d.key === picked) ?? (free.length === 1 ? free[0] : null)
  const add = useMutation({
    mutationFn: () =>
      unwrap(
        fetchClient.POST("/api/radio/tuners", {
          body: {
            name: name.trim() || "RTL-SDR",
            deviceKey: device?.key ?? null,
            fm,
            dab,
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
        <DialogTitle>Add radio tuner</DialogTitle>
        <DialogDescription>
          An RTL-SDR stick on this server. StroopwafelCast scans FM (with the
          stations&apos; names from RDS) and DAB+, and plays them itself.
        </DialogDescription>
      </DialogHeader>
      <FieldGroup>
        <Field>
          <FieldLabel>Device</FieldLabel>
          {devices.isPending ? (
            <p className="flex items-center gap-1.5 text-xs text-muted-foreground">
              <Spinner className="size-3" /> Looking for RTL-SDR sticks…
            </p>
          ) : list.length === 0 ? (
            <div
              className="flex items-center gap-2 rounded-md border border-dashed p-3 text-xs text-muted-foreground"
              data-testid="no-radio-tuners"
            >
              <Spinner className="size-3 shrink-0" />
              {devices.data?.problem ??
                "No RTL-SDR found. Plug one in; StroopwafelCast looks every few seconds."}
            </div>
          ) : (
            <div
              className="flex flex-col gap-1"
              role="radiogroup"
              aria-label="Device"
            >
              {list.map((d) => {
                const selected = device?.key === d.key
                return (
                  <button
                    key={d.key}
                    type="button"
                    role="radio"
                    aria-checked={selected}
                    disabled={d.added}
                    onClick={() => setPicked(d.key)}
                    className={cn(
                      "flex items-center gap-3 rounded-md border px-3 py-2 text-left transition-colors",
                      selected
                        ? "border-primary bg-primary/5"
                        : "hover:bg-muted/50",
                      d.added && "cursor-not-allowed opacity-60"
                    )}
                  >
                    <Icon
                      icon={RadioIcon}
                      className="size-4 shrink-0 text-muted-foreground"
                    />
                    <span className="truncate text-xs font-medium">
                      {d.name}
                    </span>
                    {d.added && (
                      <Badge variant="outline" className="ml-auto">
                        Added
                      </Badge>
                    )}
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
          <FieldLabel htmlFor="radio-tuner-name">Name</FieldLabel>
          <Input
            id="radio-tuner-name"
            value={name}
            onChange={(e) => setName(e.target.value)}
          />
          <FieldError>{error?.fieldError("name")}</FieldError>
        </Field>
        <Bands
          fm={fm}
          dab={dab}
          onFm={setFm}
          onDab={setDab}
          dabProblem={devices.data?.dabProblem}
        />
        {error?.fieldError("dab") && (
          <FieldError>{error.fieldError("dab")}</FieldError>
        )}
        {error && !error.problem?.errors && (
          <FieldError>{error.message}</FieldError>
        )}
      </FieldGroup>
      <DialogFooter>
        <DialogClose render={<Button type="button" variant="ghost" />}>
          Cancel
        </DialogClose>
        <Button
          type="submit"
          disabled={!device || (!fm && !dab) || add.isPending}
        >
          {add.isPending && <Spinner data-icon="inline-start" />}
          Add and scan
        </Button>
      </DialogFooter>
    </form>
  )
}

function EditForm({
  tuner,
  onDone,
}: {
  tuner: RadioTuner
  onDone: () => void
}) {
  const [name, setName] = useState(tuner.name)
  const [fm, setFm] = useState(tuner.fm)
  const [dab, setDab] = useState(tuner.dab)
  const save = useMutation({
    mutationFn: () =>
      unwrap(
        fetchClient.PUT("/api/radio/tuners/{id}", {
          params: { path: { id: tuner.id } },
          body: { name, deviceKey: null, fm, dab },
        })
      ),
    onSuccess: () => {
      toast.success(
        fm !== tuner.fm || dab !== tuner.dab
          ? "Saved; scanning again…"
          : "Saved"
      )
      onDone()
    },
  })
  const error = save.error instanceof ApiError ? save.error : null
  return (
    <form
      className="contents"
      onSubmit={(e) => {
        e.preventDefault()
        save.mutate()
      }}
    >
      <DialogHeader>
        <DialogTitle>Edit {tuner.name}</DialogTitle>
        <DialogDescription>{tuner.deviceName}</DialogDescription>
      </DialogHeader>
      <FieldGroup>
        <Field data-invalid={!!error?.fieldError("name") || undefined}>
          <FieldLabel htmlFor="radio-tuner-rename">Name</FieldLabel>
          <Input
            id="radio-tuner-rename"
            value={name}
            onChange={(e) => setName(e.target.value)}
            required
          />
          <FieldError>{error?.fieldError("name")}</FieldError>
        </Field>
        <Bands fm={fm} dab={dab} onFm={setFm} onDab={setDab} />
        {error?.fieldError("dab") && (
          <FieldError>{error.fieldError("dab")}</FieldError>
        )}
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

/** "11C · DAB+ · 14 stations", for the summary (its signal: bars, or the label in a plain title). */
export function ensembleText(e: {
  channel: string
  label: string
  stations: number
}) {
  return `${e.channel} · ${e.label} · ${plural(e.stations, "station")}`
}

function ScanView({
  tunerId,
  onClose,
}: {
  tunerId: string
  onClose: () => void
}) {
  const sources = useQuery({ ...radioSourcesQuery(), refetchInterval: 1000 })
  const tuner = sources.data?.tuners.find((t) => t.id === tunerId)
  const stop = useMutation({
    mutationFn: () =>
      unwrap(
        fetchClient.POST("/api/radio/tuners/{id}/stop-scan", {
          params: { path: { id: tunerId } },
        })
      ),
  })
  const scanning = !tuner || tuner.scanning
  const progress = tuner?.progress
  const summary = tuner?.summary

  return (
    <>
      <DialogHeader>
        <DialogTitle>
          {scanning ? `Scanning ${tuner?.name ?? ""}` : `${tuner?.name}: done`}
        </DialogTitle>
        <DialogDescription>
          {scanning
            ? "Listening to FM and every DAB+ channel. This takes a few minutes; you can close this, the scan goes on."
            : "The stations are in Radio."}
        </DialogDescription>
      </DialogHeader>
      {scanning ? (
        <div className="flex flex-col gap-3" data-testid="radio-scan">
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
            {progress?.current ?? "Getting the tuner ready…"}
            {!!progress?.found && (
              <span className="ml-auto">
                {plural(progress.found, "station")} found
              </span>
            )}
          </p>
        </div>
      ) : (
        <div
          className="flex flex-col gap-2 text-xs"
          data-testid="radio-scan-done"
        >
          {summary && summary.stations > 0 ? (
            <>
              <p>
                Found {plural(summary.stations, "station")}: FM {summary.fm},
                DAB+ {summary.dab}
                {summary.both > 0 && ` (${summary.both} on both)`}.
              </p>
              {summary.ensembles.length > 0 && (
                <ul className="flex flex-col gap-0.5 text-muted-foreground">
                  {summary.ensembles.map((e) => (
                    <li key={e.channel} className="flex items-center gap-1.5">
                      {ensembleText(e)}
                      {e.signal && <SignalBars level={e.signal} size="sm" />}
                    </li>
                  ))}
                </ul>
              )}
              {tuner?.lastError && (
                <p className="text-muted-foreground">{tuner.lastError}</p>
              )}
            </>
          ) : (
            <p className="text-destructive" data-testid="radio-scan-error">
              {tuner?.lastError ?? "No stations found."}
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
