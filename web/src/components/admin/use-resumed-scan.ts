import { useEffect, useState } from "react"
import { useQuery } from "@tanstack/react-query"
import { radioScanQuery, tunerScanQuery } from "@/api/queries"
import { forgetScan, openScan, type ScanKind } from "@/lib/open-scan"

/**
 * The tuner whose scan this tab had open before it was loaded again, when the server still has its list; and what to call
 * once its window closes.
 */
export function useResumedScan(kind: ScanKind, busy: boolean) {
  const [id, setId] = useState(() => openScan(kind)?.id ?? null)
  const enabled = !!id && !busy
  const radio = useQuery({
    ...radioScanQuery(id ?? ""),
    enabled: enabled && kind === "radio",
  })
  const tv = useQuery({
    ...tunerScanQuery(id ?? ""),
    enabled: enabled && kind === "tv",
  })
  const scan = kind === "radio" ? radio : tv
  useEffect(() => {
    if (scan.isError) forgetScan(kind)
  }, [scan.isError, kind])
  return [scan.data ? id : null, () => setId(null)] as const
}
