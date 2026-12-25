import { fetchClient, unwrap } from "@/api/client"

/**
 * The scan whose list this browser tab has open, with what is ticked: a phone that locked, or a page that was loaded again,
 * gets it back. Closing the list throws it away, here and on the server.
 */
export type OpenScan = { id: string; picked: string[] }
export type ScanKind = "radio" | "tv"

const key = (kind: ScanKind) => `stroopwafelcast.scan.${kind}`

export function openScan(kind: ScanKind): OpenScan | null {
  try {
    return JSON.parse(sessionStorage.getItem(key(kind)) ?? "null") as OpenScan
  } catch {
    return null // private browsing without storage
  }
}

export function keepScan(kind: ScanKind, scan: OpenScan) {
  try {
    sessionStorage.setItem(key(kind), JSON.stringify(scan))
  } catch {
    // It only matters after a reload.
  }
}

export function forgetScan(kind: ScanKind) {
  try {
    sessionStorage.removeItem(key(kind))
  } catch {
    // Nothing was kept.
  }
}

/** A running scan stops, and what it found is gone. */
export function discardScan(kind: ScanKind, id: string) {
  forgetScan(kind)
  const path = { params: { path: { id } } }
  return unwrap(
    kind === "radio"
      ? fetchClient.DELETE("/api/radio/tuners/{id}/scan", path)
      : fetchClient.DELETE("/api/livetv/tuners/{id}/scan", path)
  )
}

/** The window with the list was closed. */
export function closeScan(kind: ScanKind) {
  const scan = openScan(kind)
  if (scan) void discardScan(kind, scan.id).catch(() => {})
}
