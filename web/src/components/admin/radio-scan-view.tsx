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
          groups: groupsOf(scan.data.stations),
          found: countText(scan.data.stations),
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
