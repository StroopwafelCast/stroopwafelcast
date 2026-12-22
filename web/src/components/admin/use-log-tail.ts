import { useCallback, useEffect, useRef, useState } from "react"
import { fetchClient, unwrap } from "@/api/client"
import type { LogEntry } from "./logs-filter"

/** What the page keeps of a file while it grows; the oldest go first, but never while someone reads back. */
const MAX_ENTRIES = 20_000
const FOLLOW_MS = 2000

type Tail = {
  name: string
  entries: LogEntry[]
  /** The first kept entry's offset: more before it when above 0. */
  start: number
  /** Where the next read starts. */
  end: number
}

function read(name: string, query: { from?: number; to?: number }) {
  return unwrap(
    fetchClient.GET("/api/system/logs/{name}", {
      params: { path: { name }, query },
    })
  )
}

/**
 * A log file's last entries, and every 2 s (only while the page is visible) what's been written since. `loadEarlier` adds the entries before the first one.
 */
export function useLogTail(name: string | undefined, mayDrop: () => boolean) {
  const [tail, setTail] = useState<Tail | null>(null)
  const [failure, setFailure] = useState<{
    name: string
    error: Error
  } | null>(null)
  const [loadingEarlier, setLoadingEarlier] = useState(false)
  const tailRef = useRef(tail)
  const mayDropRef = useRef(mayDrop)
  useEffect(() => {
    tailRef.current = tail
    mayDropRef.current = mayDrop
  })
  const busy = useRef(false)

  // A new file: start over at its end.
  useEffect(() => {
    if (!name) return
    let current = true
    read(name, {}).then(
      (page) =>
        current &&
        setTail({
          name,
          entries: page.entries,
          start: page.start,
          end: page.end,
        }),
      (error: Error) => current && setFailure({ name, error })
    )
    return () => {
      current = false
    }
  }, [name])

  useEffect(() => {
    if (!name) return
    const poll = async () => {
      const at = tailRef.current
      if (busy.current || !at || at.name !== name || document.hidden) return
      busy.current = true
      try {
        const page = await read(name, { from: at.end })
        setFailure(null)
        const drop = mayDropRef.current()
        setTail((t) => {
          if (!t || t.name !== name || t.end !== at.end) return t
          if (page.entries.length === 0 && page.end === t.end) return t
          // A file read from its start again (replaced) replaces what's here.
          const restarted = page.start < at.end && page.entries.length > 0
          let entries = restarted
            ? page.entries
            : t.entries.concat(page.entries)
          if (drop && entries.length > MAX_ENTRIES)
            entries = entries.slice(entries.length - MAX_ENTRIES)
          return {
            name,
            entries,
            start: entries[0]?.offset ?? (restarted ? page.start : t.start),
            end: page.end,
          }
        })
      } catch (error) {
        setFailure({ name, error: error as Error })
      } finally {
        busy.current = false
      }
    }
    const timer = setInterval(() => void poll(), FOLLOW_MS)
    const visible = () => !document.hidden && void poll()
    document.addEventListener("visibilitychange", visible)
    return () => {
      clearInterval(timer)
      document.removeEventListener("visibilitychange", visible)
    }
  }, [name])

  const loadEarlier = useCallback(async () => {
    const at = tailRef.current
    if (!at || at.start <= 0 || loadingEarlier) return
    setLoadingEarlier(true)
    try {
      const page = await read(at.name, { to: at.start })
      setTail((t) =>
        t && t.name === at.name && t.start === at.start
          ? {
              ...t,
              entries: page.entries.concat(t.entries),
              start: page.start,
            }
          : t
      )
    } catch (error) {
      setFailure({ name: at.name, error: error as Error })
    } finally {
      setLoadingEarlier(false)
    }
  }, [loadingEarlier])

  const current = tail && tail.name === name ? tail : null
  return {
    entries: current?.entries,
    hasEarlier: (current?.start ?? 0) > 0,
    error: failure && failure.name === name ? failure.error : null,
    loadEarlier,
    loadingEarlier,
  }
}
