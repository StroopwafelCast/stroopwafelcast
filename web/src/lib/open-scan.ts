/**
 * The scan whose list this browser tab has open, with what is ticked: a phone that locked, or a page that was loaded again,
 * gets it back. Closing the list throws it away, here and on the server.
 */
export type OpenScan = { id: string; picked: string[] }
type Kind = "radio"

const key = (kind: Kind) => `stroopwafelcast.scan.${kind}`

export function openScan(kind: Kind): OpenScan | null {
  try {
    return JSON.parse(sessionStorage.getItem(key(kind)) ?? "null") as OpenScan
  } catch {
    return null // private browsing without storage
  }
}

export function keepScan(kind: Kind, scan: OpenScan) {
  try {
    sessionStorage.setItem(key(kind), JSON.stringify(scan))
  } catch {
    // It only matters after a reload.
  }
}

export function forgetScan(kind: Kind) {
  try {
    sessionStorage.removeItem(key(kind))
  } catch {
    // Nothing was kept.
  }
}
