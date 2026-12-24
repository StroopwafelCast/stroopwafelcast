import { useEffect, useState } from "react"
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query"
import { toast } from "sonner"
import {
  ApiError,
  fetchClient,
  unwrap,
  type RadioFoundStation,
} from "@/api/client"
import { RADIO_PATHS, radioScanQuery, radioSourcesQuery } from "@/api/queries"
import { type PickGroup, ScanPicker } from "@/components/admin/scan-picker"
import { Button } from "@/components/ui/button"
import {
  DialogDescription,
  DialogFooter,
  DialogHeader,
  DialogTitle,
} from "@/components/ui/dialog"
import { FieldError } from "@/components/ui/field"
import { Progress } from "@/components/ui/progress"
import { Spinner } from "@/components/ui/spinner"
import { plural } from "@/lib/format"
import { forgetScan, keepScan, openScan } from "@/lib/open-scan"

/** "11C · DAB+ · 14 stations", for the summary (its signal: bars, or the label in a plain title). */
export function ensembleText(e: {
  channel: string
  label: string
  stations: number
}) {
  return `${e.channel} · ${e.label} · ${plural(e.stations, "station")}`
}

/** By DAB+ channel, in the order they were found, then what is only on FM. */
function groupsOf(stations: RadioFoundStation[]): PickGroup[] {
  const groups = new Map<string, PickGroup>()
  const fm: PickGroup = { key: "FM", title: "FM", items: [] }
  for (const s of stations) {
    const home = s.receptions.find((r) => r.band === "Dab")
    let group = fm
    if (home) {
      const made: PickGroup = groups.get(home.label) ?? {
        key: home.label,
        title: [home.label, home.ensembleLabel].filter(Boolean).join(" · "),
        signal: home.signal,
        items: [],
      }
      groups.set(home.label, made)
      group = made
    }
    group.items.push({
      key: s.key,
      name: s.name,
      badges: [
        ...(s.noSound ? ["No sound"] : []),
        ...s.receptions.filter((r) => r !== home).map((r) => r.label),
      ],
      added: s.added,
    })
  }
  return [...groups.values(), ...(fm.items.length > 0 ? [fm] : [])]
}

/** "5 stations: FM 4, DAB+ 4 (3 on both)" */
function countText(stations: RadioFoundStation[]) {
  const on = (s: RadioFoundStation, band: "Fm" | "Dab") =>
    s.receptions.some((r) => r.band === band)
  const fm = stations.filter((s) => on(s, "Fm")).length
  const dab = stations.filter((s) => on(s, "Dab")).length
  const both = fm + dab - stations.length
  return `${plural(stations.length, "station")}: FM ${fm}, DAB+ ${dab}${both > 0 ? ` (${both} on both)` : ""}`
}

/** Closing the list: a running scan stops, and what it found is gone. */
export function discardRadioScan(tunerId: string) {
  forgetScan("radio")
  return unwrap(
    fetchClient.DELETE("/api/radio/tuners/{id}/scan", {
      params: { path: { id: tunerId } },
    })
  )
}

/** A tuner's scan: its stations as they are found, to pick the ones to add. */
export function ScanView({
  tunerId,
  onClose,
  onAdjust,
}: {
  tunerId: string
  /** Closes the window, which discards the list; after adding there is none. */
  onClose: () => void
  /** Back to placing the antenna. */
  onAdjust: () => void
}) {
  const queryClient = useQueryClient()
  const tuner = useQuery(radioSourcesQuery()).data?.tuners.find(
    (t) => t.id === tunerId
  )
  const scan = useQuery(radioScanQuery(tunerId))
  const [picked, setPicked] = useState<ReadonlySet<string>>(() => {
    const kept = openScan("radio")
    return new Set(kept?.id === tunerId ? kept.picked : [])
  })
  useEffect(() => {
    keepScan("radio", { id: tunerId, picked: [...picked] })
  }, [tunerId, picked])

  const path = { params: { path: { id: tunerId } } }
  const stop = useMutation({
    mutationFn: () =>
      unwrap(fetchClient.POST("/api/radio/tuners/{id}/stop-scan", path)),
  })
  const again = useMutation({
    mutationFn: () =>
      unwrap(fetchClient.POST("/api/radio/tuners/{id}/scan", path)),
    onSuccess: () => scan.refetch(),
  })
  const adjust = useMutation({
    mutationFn: () => discardRadioScan(tunerId),
    onSuccess: onAdjust,
  })

  const gone = scan.error instanceof ApiError && scan.error.status === 404
  const stations = (!gone && scan.data?.stations) || []
  const chosen = stations.filter((s) => !s.added && picked.has(s.key))
  const complete = gone || !!scan.data?.complete
  const progress = scan.data?.progress

  const add = useMutation({
    mutationFn: () =>
      unwrap(
        fetchClient.POST("/api/radio/tuners/{id}/scan/add", {
          ...path,
          body: { stations: chosen.map((s) => s.key) },
        })
      ),
    onSuccess: () => {
      toast.success(`Added ${plural(chosen.length, "station")}`)
      forgetScan("radio")
      for (const p of RADIO_PATHS)
        void queryClient.invalidateQueries({ queryKey: ["get", p] })
      onClose()
    },
  })
  const error = [add.error, again.error, adjust.error].find(Boolean)

  return (
    <>
      <DialogHeader>
        <DialogTitle>
          {complete ? "Add stations" : `Scanning ${tuner?.name ?? ""}`}
        </DialogTitle>
        <DialogDescription
          className="tabular-nums"
          data-testid={complete ? "radio-scan-done" : undefined}
        >
          {stations.length > 0
            ? countText(stations)
            : complete
              ? tuner?.name
              : "This takes a few minutes."}
        </DialogDescription>
      </DialogHeader>
      {!gone && (!scan.data || scan.data.scanning) && (
        <div className="flex flex-col gap-2" data-testid="radio-scan">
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
          </p>
        </div>
      )}
      {stations.length > 0 && (
        <ScanPicker
          groups={groupsOf(stations)}
          picked={picked}
          onChange={setPicked}
        />
      )}
      {gone ? (
        <p className="text-xs text-muted-foreground">
          The scan is too long ago.
        </p>
      ) : (
        scan.data &&
        !scan.data.scanning &&
        (scan.data.problem || stations.length === 0) && (
          <p
            className="text-xs text-destructive"
            data-testid="radio-scan-error"
          >
            {scan.data.problem ?? "No stations found."}
          </p>
        )
      )}
      {error && (
        <FieldError>
          {(error instanceof ApiError && error.fieldError("stations")) ||
            error.message}
        </FieldError>
      )}
      <DialogFooter>
        {complete ? (
          <>
            <Button
              variant="ghost"
              onClick={() => adjust.mutate()}
              disabled={adjust.isPending || add.isPending}
            >
              Adjust antenna
            </Button>
            {stations.length === 0 && (
              <Button
                variant="outline"
                onClick={() => again.mutate()}
                disabled={again.isPending}
              >
                Scan again
              </Button>
            )}
          </>
        ) : (
          <Button
            variant="ghost"
            onClick={() => stop.mutate()}
            disabled={stop.isPending || !scan.data}
          >
            Stop
          </Button>
        )}
        {(stations.length > 0 || !complete) && (
          <Button
            onClick={() => add.mutate()}
            disabled={!complete || chosen.length === 0 || add.isPending}
          >
            {add.isPending && <Spinner data-icon="inline-start" />}
            {chosen.length > 0
              ? `Add ${plural(chosen.length, "station")}`
              : "Add stations"}
          </Button>
        )}
      </DialogFooter>
    </>
  )
}
