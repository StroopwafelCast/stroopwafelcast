import { useMutation, useQuery } from "@tanstack/react-query"
import { fetchClient, unwrap } from "@/api/client"
import { radioSourcesQuery } from "@/api/queries"
import { SignalBars } from "@/components/live/signal-bars"
import { Button } from "@/components/ui/button"
import {
  DialogDescription,
  DialogFooter,
  DialogHeader,
  DialogTitle,
} from "@/components/ui/dialog"
import { Progress } from "@/components/ui/progress"
import { Spinner } from "@/components/ui/spinner"
import { plural } from "@/lib/format"

/** "11C · DAB+ · 14 stations", for the summary (its signal: bars, or the label in a plain title). */
export function ensembleText(e: {
  channel: string
  label: string
  stations: number
}) {
  return `${e.channel} · ${e.label} · ${plural(e.stations, "station")}`
}

/** A tuner's scan: live progress, then what it found. */
export function ScanView({
  tunerId,
  onClose,
  onAdjust,
}: {
  tunerId: string
  onClose: () => void
  /** Back to placing the antenna. */
  onAdjust: () => void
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
            ? "This takes a few minutes. You can close this, the scan goes on."
            : summary?.stations
              ? "The stations are in Radio."
              : null}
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
          <>
            <Button variant="ghost" onClick={onAdjust}>
              Adjust antenna
            </Button>
            <Button onClick={onClose}>Done</Button>
          </>
        )}
      </DialogFooter>
    </>
  )
}
