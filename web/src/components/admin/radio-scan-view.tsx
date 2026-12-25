import { useQuery, useQueryClient } from "@tanstack/react-query"
import { fetchClient, unwrap, type RadioFoundStation } from "@/api/client"
import { RADIO_PATHS, radioScanQuery, radioSourcesQuery } from "@/api/queries"
import type { PickGroup } from "@/components/admin/scan-picker"
import { ScanWindow } from "@/components/admin/scan-window"
import { plural } from "@/lib/format"

/** "11C · DAB+ · 14 stations", for the summary (its signal: bars, or the label in a plain title). */
export function ensembleText(e: {
  channel: string
  label: string
  stations: number
}) {
  return `${e.channel} · ${e.label} · ${plural(e.stations, "station")}`
}

const on = (s: RadioFoundStation, band: "Fm" | "Dab") =>
  s.receptions.filter((r) => r.band === band)

/**
 * DAB+ with the channels, then what is only on FM. In the order they were found while the scan runs, so that the list only
 * grows at its end; by name after it.
 */
function groupsOf(stations: RadioFoundStation[], sorted: boolean): PickGroup[] {
  const list = sorted
    ? [...stations].sort((a, b) => a.name.localeCompare(b.name))
    : stations
  const dab = list.filter((s) => on(s, "Dab").length > 0)
  const fm = list.filter((s) => on(s, "Dab").length === 0)
  const both = dab.some((s) => on(s, "Fm").length > 0)
  const labels = (s: RadioFoundStation, band: "Fm" | "Dab") =>
    on(s, band)
      .map((r) => r.label)
      .join(", ")
  const item = (s: RadioFoundStation, cells: string[]) => ({
    key: s.key,
    name: s.name,
    cells,
    added: s.added,
  })
  return [
    {
      key: "DAB+",
      title: "DAB+",
      columns: both ? ["Channel", "FM"] : ["Channel"],
      items: dab.map((s) => item(s, [labels(s, "Dab"), labels(s, "Fm")])),
    },
    {
      key: "FM",
      title: "FM",
      columns: ["Frequency"],
      items: fm.map((s) => item(s, [labels(s, "Fm")])),
    },
  ].filter((g) => g.items.length > 0)
}

/** "5 stations: FM 4, DAB+ 4 (3 on both)" */
function countText(stations: RadioFoundStation[]) {
  const fm = stations.filter((s) => on(s, "Fm").length > 0).length
  const dab = stations.filter((s) => on(s, "Dab").length > 0).length
  const both = fm + dab - stations.length
  return `${plural(stations.length, "station")}: FM ${fm}, DAB+ ${dab}${both > 0 ? ` (${both} on both)` : ""}`
}

/** The stations that the list leaves out: without this, nobody knows that a better place for the antenna gets more. */
function weakText(count: number) {
  if (count === 0) return undefined
  return count === 1
    ? "1 more station is too weak. Adjust the antenna to get it."
    : `${count} more stations are too weak. Adjust the antenna to get them.`
}

/** A tuner's scan: its stations as they are found, to pick the ones to add. */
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
  const queryClient = useQueryClient()
  const tuner = useQuery(radioSourcesQuery()).data?.tuners.find(
    (t) => t.id === tunerId
  )
  const scan = useQuery(radioScanQuery(tunerId))
  const path = { params: { path: { id: tunerId } } }
  return (
    <ScanWindow
      kind="radio"
      noun="station"
      tunerId={tunerId}
      name={tuner?.name}
      scan={
        scan.data && {
          ...scan.data,
          groups: groupsOf(scan.data.stations, scan.data.complete),
          found: countText(scan.data.stations),
          note: weakText(scan.data.tooWeak),
        }
      }
      error={scan.error}
      stop={() =>
        unwrap(fetchClient.POST("/api/radio/tuners/{id}/stop-scan", path))
      }
      again={async () => {
        await unwrap(fetchClient.POST("/api/radio/tuners/{id}/scan", path))
        await scan.refetch()
      }}
      add={(stations) =>
        unwrap(
          fetchClient.POST("/api/radio/tuners/{id}/scan/add", {
            ...path,
            body: { stations },
          })
        )
      }
      onAdded={() => {
        for (const p of RADIO_PATHS)
          void queryClient.invalidateQueries({ queryKey: ["get", p] })
        onClose()
      }}
      onAdjust={onAdjust}
    />
  )
}
