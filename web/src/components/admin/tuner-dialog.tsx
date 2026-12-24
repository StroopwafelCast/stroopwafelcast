import { useState } from "react"
import { useMutation, useQuery } from "@tanstack/react-query"
import { toast } from "sonner"
import {
  ApiError,
  fetchClient,
  unwrap,
  type LiveTuner,
  type TunerDevice,
  type TunerFoundChannel,
} from "@/api/client"
import {
  liveSourcesQuery,
  tunerDevicesQuery,
  tunerScanQuery,
} from "@/api/queries"
import type { PickGroup } from "@/components/admin/scan-picker"
import { ScanWindow } from "@/components/admin/scan-window"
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
import { Spinner } from "@/components/ui/spinner"
import { plural } from "@/lib/format"
import { TunerIcon } from "@/lib/icons"
import { closeScan } from "@/lib/open-scan"
import { cn } from "@/lib/utils"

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
 * the scan, to pick channels from. With `tuner`, renames it, or with `scan` too, shows a scan of it that was started. A
 * scan runs only while this is open.
 */
export function TunerDialog({
  open,
  onOpenChange,
  tuner,
  scan,
  onChanged,
}: {
  open: boolean
  onOpenChange: (open: boolean) => void
  tuner?: LiveTuner
  scan?: boolean
  onChanged: () => void
}) {
  const [added, setAdded] = useState<string | null>(null)
  const scanned = scan ? tuner?.id : added
  const close = () => {
    setAdded(null)
    onOpenChange(false)
  }
  return (
    <Dialog
      open={open}
      // A click beside it must not throw a scan away.
      disablePointerDismissal={!!scanned}
      onOpenChange={(o) => {
        if (o) return
        closeScan("tv")
        close()
      }}
    >
      <DialogContent className="sm:max-w-lg">
        {open &&
          (scanned ? (
            <ScanView
              tunerId={scanned}
              onAdded={() => {
                onChanged()
                close()
              }}
            />
          ) : tuner ? (
            <RenameForm
              tuner={tuner}
              onDone={() => {
                onChanged()
                close()
              }}
            />
          ) : (
            <PickDevice
              onAdded={(id) => {
                setAdded(id)
                onChanged()
              }}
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

/** By multiplex, in the order they were found; the channels by number. */
function groupsOf(channels: TunerFoundChannel[]): PickGroup[] {
  const groups = new Map<string, PickGroup>()
  for (const c of channels) {
    const group = groups.get(c.frequency) ?? {
      key: c.frequency,
      title: c.frequency,
      signal: c.signal,
      items: [],
    }
    groups.set(c.frequency, group)
    group.items.push({
      key: c.key,
      name: c.name,
      number: c.number,
      added: c.added,
    })
  }
  return [...groups.values()]
}

/** A tuner's scan: its channels as they are found, to pick the ones to add. */
function ScanView({
  tunerId,
  onAdded,
}: {
  tunerId: string
  onAdded: () => void
}) {
  const tuner = useQuery(liveSourcesQuery()).data?.tuners.find(
    (t) => t.id === tunerId
  )
  const scan = useQuery(tunerScanQuery(tunerId))
  const path = { params: { path: { id: tunerId } } }
  return (
    <ScanWindow
      kind="tv"
      noun="channel"
      tunerId={tunerId}
      name={tuner?.name}
      scan={
        scan.data && {
          ...scan.data,
          groups: groupsOf(scan.data.channels),
          found: [
            plural(scan.data.channels.length, "channel"),
            scan.data.encrypted > 0 &&
              `${plural(scan.data.encrypted, "encrypted channel")} skipped`,
            scan.data.radio > 0 &&
              `${plural(scan.data.radio, "radio station")} skipped`,
          ]
            .filter(Boolean)
            .join(" · "),
        }
      }
      error={scan.error}
      stop={() =>
        unwrap(fetchClient.POST("/api/livetv/tuners/{id}/stop-scan", path))
      }
      again={async () => {
        await unwrap(fetchClient.POST("/api/livetv/tuners/{id}/scan", path))
        await scan.refetch()
      }}
      add={(channels) =>
        unwrap(
          fetchClient.POST("/api/livetv/tuners/{id}/scan/add", {
            ...path,
            body: { channels },
          })
        )
      }
      onAdded={onAdded}
    />
  )
}
