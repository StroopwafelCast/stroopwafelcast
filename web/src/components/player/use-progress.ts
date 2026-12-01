import { useEffect, useRef } from "react"
import { useQueryClient } from "@tanstack/react-query"
import { fetchClient } from "@/api/client"
import { USER_DATA_PATHS } from "@/api/queries"
import { patchUserData } from "@/components/media/use-user-data"
import { secondsToTicks } from "@/lib/format"

/**
 * Tells the server where playback is: every 10 s while playing, on pause, after a seek, and when leaving (closing the
 * tab uses a keepalive request). The server turns it into a resume point or "played"; the answer goes into every
 * cached list. After the end has been reported nothing more is sent, so a late tick can't bring the resume point back.
 */
export function useProgress(
  itemId: string,
  position: () => number,
  playing: boolean,
  /** False for what keeps no resume point (extras, and a disc's extras and menus' titles). */
  enabled = true
) {
  const queryClient = useQueryClient()
  const ended = useRef(false)
  const last = useRef<number | null>(null)
  const positionRef = useRef(position)
  useEffect(() => {
    positionRef.current = position
  })

  const report = async (end = false) => {
    if (ended.current || !enabled) return
    const seconds = positionRef.current()
    if (!end && last.current !== null && Math.abs(seconds - last.current) < 1)
      return
    last.current = seconds
    if (end) ended.current = true
    const { data } = await fetchClient.POST("/api/playback/progress", {
      body: { itemId, positionTicks: secondsToTicks(seconds), ended: end },
    })
    if (data)
      patchUserData(queryClient, itemId, {
        played: data.played || undefined,
        positionTicks: data.positionTicks,
        progress: data.progress,
      })
  }

  const reportRef = useRef(report)
  useEffect(() => {
    reportRef.current = report
  })

  // Every 10 s while playing; once more when it pauses.
  useEffect(() => {
    if (!playing) {
      void reportRef.current()
      return
    }
    const timer = setInterval(() => void reportRef.current(), 10_000)
    return () => clearInterval(timer)
  }, [playing])

  // Closing the tab or switching away: a request that outlives the page.
  useEffect(() => {
    const beacon = () => {
      if (ended.current || !enabled) return
      void fetch("/api/playback/progress", {
        method: "POST",
        keepalive: true,
        headers: {
          "Content-Type": "application/json",
          "X-StroopwafelCast-Request": "1",
        },
        body: JSON.stringify({
          itemId,
          positionTicks: secondsToTicks(positionRef.current()),
          ended: false,
        }),
      }).catch(() => {})
    }
    const hidden = () => document.visibilityState === "hidden" && beacon()
    window.addEventListener("pagehide", beacon)
    document.addEventListener("visibilitychange", hidden)
    return () => {
      window.removeEventListener("pagehide", beacon)
      document.removeEventListener("visibilitychange", hidden)
    }
  }, [itemId, enabled])

  // Leaving the player some other way (next episode, a link): report, then refresh what shows progress.
  useEffect(
    () => () => {
      void reportRef.current().finally(() =>
        queryClient.invalidateQueries({
          predicate: (q) =>
            (USER_DATA_PATHS as readonly string[]).includes(
              String(q.queryKey[1])
            ),
        })
      )
    },
    [queryClient]
  )

  return {
    report: (end = false) => reportRef.current(end),
    /** After a seek: report once things settle. */
    seeked: () => {
      last.current = null
    },
  }
}
