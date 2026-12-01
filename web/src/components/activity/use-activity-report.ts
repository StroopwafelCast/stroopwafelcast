import { useEffect, useRef } from "react"
import type { Schemas } from "@/api/client"

type Kind = Schemas["ActivityKind"]
type Method = NonNullable<Schemas["ActivityMethod"]>

export type ActivityState = {
  /** The player's own id (a film player's stream session). */
  player: string
  kind: Kind
  itemId?: string | null
  channelId?: string | null
  stationId?: string | null
  paused: boolean
  /** Read when a report goes out (ticks into the film or song). */
  position?: () => number | null
  method?: () => Method | null | undefined
}

const HEARTBEAT_MS = 15_000

function send(state: ActivityState, stopped = false) {
  // keepalive: the last report goes out while the page closes.
  void fetch("/api/activity", {
    method: "POST",
    keepalive: true,
    headers: {
      "Content-Type": "application/json",
      "X-StroopwafelCast-Request": "1",
    },
    body: JSON.stringify({
      player: state.player,
      kind: state.kind,
      itemId: state.itemId ?? null,
      channelId: state.channelId ?? null,
      stationId: state.stationId ?? null,
      positionTicks: stopped ? null : (state.position?.() ?? null),
      paused: state.paused,
      method: stopped ? null : (state.method?.() ?? null),
      stopped,
    }),
  }).catch(() => {})
}

/**
 * Tells the server what this player plays (Administration → System → Activity): at once and on every change of what
 * or paused, every 15 s while it's open (paused too), and that it stopped when it closes. `null`: nothing playing.
 */
export function useActivityReport(state: ActivityState | null) {
  const latest = useRef(state)
  /** The last state while something played: what "stopped" reports (cleanups run before this render's effects). */
  const lastPlaying = useRef(state)
  useEffect(() => {
    latest.current = state
    if (state) lastPlaying.current = state
  })

  const key = state
    ? [
        state.player,
        state.kind,
        state.itemId,
        state.channelId,
        state.stationId,
        state.paused,
      ].join("|")
    : null
  useEffect(() => {
    if (key && latest.current) send(latest.current)
  }, [key])

  const player = state?.player
  const active = state !== null
  useEffect(() => {
    if (!active) return
    const beat = () => latest.current && send(latest.current)
    const timer = setInterval(beat, HEARTBEAT_MS)
    const visible = () => !document.hidden && beat()
    const leave = () => latest.current && send(latest.current, true)
    document.addEventListener("visibilitychange", visible)
    window.addEventListener("pagehide", leave)
    return () => {
      clearInterval(timer)
      document.removeEventListener("visibilitychange", visible)
      window.removeEventListener("pagehide", leave)
      if (lastPlaying.current) send(lastPlaying.current, true)
    }
  }, [active, player])
}
