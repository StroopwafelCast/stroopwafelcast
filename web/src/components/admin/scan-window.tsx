import { useEffect, useState } from "react"
import { useMutation } from "@tanstack/react-query"
import { toast } from "sonner"
import { ApiError } from "@/api/client"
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
import {
  discardScan,
  forgetScan,
  keepScan,
  openScan,
  type ScanKind,
} from "@/lib/open-scan"

export type ScanState = {
  scanning: boolean
  /** Everything was looked at: what is ticked can be added. */
  complete: boolean
  progress?: { done: number; total: number; current?: string | null } | null
  problem?: string | null
  groups: PickGroup[]
  /** "5 stations: FM 4, DAB+ 4" */
  found: string
  /** Under the list, once everything was looked at. */
  note?: string
}

/**
 * A tuner's scan, in a dialog: what it finds as it finds it, to pick what to add. The scan runs only while the dialog is
 * open (its owner calls closeScan), but survives a reload.
 */
export function ScanWindow({
  kind,
  noun,
  tunerId,
  name,
  scan,
  error,
  stop,
  again,
  add,
  onAdded,
  onAdjust,
}: {
  kind: ScanKind
  noun: "station" | "channel"
  tunerId: string
  name?: string
  scan?: ScanState
  /** Of asking for the scan: with status 404, there is no list any more. */
  error: unknown
  stop: () => Promise<unknown>
  again: () => Promise<unknown>
  add: (keys: string[]) => Promise<unknown>
  onAdded: () => void
  /** Back to placing the antenna. */
  onAdjust?: () => void
}) {
  const [picked, setPicked] = useState<ReadonlySet<string>>(() => {
    const kept = openScan(kind)
    return new Set(kept?.id === tunerId ? kept.picked : [])
  })
  useEffect(() => {
    keepScan(kind, { id: tunerId, picked: [...picked] })
  }, [kind, tunerId, picked])

  const gone = error instanceof ApiError && error.status === 404
  const groups = (!gone && scan?.groups) || []
  const items = groups.flatMap((g) => g.items)
  const chosen = items.filter((i) => !i.added && picked.has(i.key))
  const complete = gone || !!scan?.complete
  const progress = scan?.progress
  const testId = `${kind}-scan`

  const stopping = useMutation({ mutationFn: stop })
  const scanning = useMutation({ mutationFn: again })
  const adjusting = useMutation({
    mutationFn: () => discardScan(kind, tunerId),
    onSuccess: onAdjust,
  })
  const adding = useMutation({
    mutationFn: () => add(chosen.map((i) => i.key)),
    onSuccess: () => {
      toast.success(`Added ${plural(chosen.length, noun)}`)
      forgetScan(kind)
      onAdded()
    },
  })
  const failed = adding.error ?? scanning.error ?? adjusting.error

  return (
    <>
      <DialogHeader>
        <DialogTitle>
          {complete ? `Add ${noun}s` : `Scanning ${name ?? ""}`}
        </DialogTitle>
        <DialogDescription
          className="tabular-nums"
          data-testid={complete ? `${testId}-done` : undefined}
        >
          {items.length > 0
            ? scan?.found
            : complete
              ? name
              : "This takes a few minutes."}
        </DialogDescription>
      </DialogHeader>
      {!gone && (!scan || scan.scanning) && (
        <div className="flex flex-col gap-2" data-testid={testId}>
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
      {items.length > 0 && (
        <ScanPicker groups={groups} picked={picked} onChange={setPicked} />
      )}
      {items.length > 0 && complete && scan?.note && (
        <p
          className="text-xs text-muted-foreground"
          data-testid={`${testId}-note`}
        >
          {scan.note}
        </p>
      )}
      {gone ? (
        <p className="text-xs text-muted-foreground">
          The scan is too long ago.
        </p>
      ) : (
        scan &&
        !scan.scanning &&
        (scan.problem || items.length === 0) && (
          <p
            className="text-xs text-destructive"
            data-testid={`${testId}-error`}
          >
            {scan.problem ?? `No ${noun}s found.`}
          </p>
        )
      )}
      {failed && (
        <FieldError>
          {(failed instanceof ApiError && failed.fieldError(`${noun}s`)) ||
            failed.message}
        </FieldError>
      )}
      <DialogFooter>
        {complete ? (
          <>
            {onAdjust && (
              <Button
                variant="ghost"
                onClick={() => adjusting.mutate()}
                disabled={adjusting.isPending || adding.isPending}
              >
                Adjust antenna
              </Button>
            )}
            {items.length === 0 && (
              <Button
                variant="outline"
                onClick={() => scanning.mutate()}
                disabled={scanning.isPending}
              >
                Scan again
              </Button>
            )}
          </>
        ) : (
          <Button
            variant="ghost"
            onClick={() => stopping.mutate()}
            disabled={stopping.isPending || !scan}
          >
            Stop
          </Button>
        )}
        {(items.length > 0 || !complete) && (
          <Button
            onClick={() => adding.mutate()}
            disabled={!complete || chosen.length === 0 || adding.isPending}
          >
            {adding.isPending && <Spinner data-icon="inline-start" />}
            {chosen.length > 0
              ? `Add ${plural(chosen.length, noun)}`
              : `Add ${noun}s`}
          </Button>
        )}
      </DialogFooter>
    </>
  )
}
