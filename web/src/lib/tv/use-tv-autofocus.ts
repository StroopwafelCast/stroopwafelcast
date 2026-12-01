import { useEffect, useRef } from "react"
import { useTv } from "./tv-mode"

/**
 * In TV mode, focuses the element when it appears if nothing else has focus (Skip intro, Up next's Play now): one
 * press of A takes it. Elsewhere it does nothing.
 */
export function useTvAutoFocus<T extends HTMLElement>() {
  const ref = useRef<T>(null)
  const tv = useTv()
  useEffect(() => {
    if (!tv) return
    const active = document.activeElement
    if (!active || active === document.body || !active.isConnected)
      ref.current?.focus({ preventScroll: true })
  }, [tv])
  return ref
}
