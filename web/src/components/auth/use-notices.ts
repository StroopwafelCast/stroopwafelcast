import { useEffect, useEffectEvent, useRef } from "react"
import { toast } from "sonner"
import { useTv } from "@/lib/tv/tv-mode"

/** Closed or clicked: such a notice stays away for as long as the server lists it, also after a visit to the player. */
const handled = new Set<string>()
/** Being taken away by the page itself, which isn't handling it. */
const leaving = new Set<string>()

export interface Notice {
  id: string
  title: string
  description: string
  action?: { label: string; onClick: () => void }
  /** Closed or clicked by the person. */
  onHandled?: () => void
}

function takeAway(id: string) {
  leaving.add(id)
  toast.dismiss(id)
}

/**
 * Keeps notices at the top right while `notices` has them (none while undefined). `kind` starts their ids, so each
 * caller looks after its own.
 */
export function useNotices(kind: string, notices: Notice[] | undefined) {
  const tv = useTv()
  const shown = useRef(new Set<string>())

  const handle = useEffectEvent((id: string, notice: Notice) => {
    if (handled.has(id)) return
    handled.add(id)
    notice.onHandled?.()
  })

  useEffect(() => {
    if (!notices) {
      for (const id of shown.current) takeAway(id)
      shown.current.clear()
      return
    }
    const now = new Set<string>()
    for (const notice of notices) {
      const id = `${kind}:${notice.id}`
      now.add(id)
      if (shown.current.has(id) || handled.has(id)) continue
      shown.current.add(id)
      leaving.delete(id)
      const { action } = notice
      toast(notice.title, {
        id,
        description: notice.description,
        position: "top-right",
        duration: Infinity,
        // A controller gets a button for it: the little cross in the corner is for a mouse.
        closeButton: !tv,
        cancel: tv
          ? { label: "Close", onClick: () => handle(id, notice) }
          : undefined,
        onDismiss: () => {
          if (!leaving.delete(id)) handle(id, notice)
        },
        action: action && {
          label: action.label,
          onClick: () => {
            handle(id, notice)
            action.onClick()
          },
        },
      })
    }
    for (const id of shown.current)
      if (!now.has(id)) {
        shown.current.delete(id)
        takeAway(id)
      }
    for (const id of handled)
      if (id.startsWith(`${kind}:`) && !now.has(id)) handled.delete(id)
  }, [kind, notices, tv])

  // Away with the menu: signing in, the player, signing out.
  useEffect(() => {
    const ids = shown.current
    return () => {
      for (const id of ids) takeAway(id)
      ids.clear()
    }
  }, [])
}
