import { useEffect, useEffectEvent, useRef } from "react"
import { useLocation } from "@tanstack/react-router"
import { toast } from "sonner"
import { $api } from "@/api/client"
import { useTv } from "@/lib/tv/tv-mode"

/** Closed or clicked: such a notice stays away for as long as its device waits, also after a visit to the player. */
const handled = new Set<string>()
/** Being taken away by the page itself, which isn't handling it. */
const leaving = new Set<string>()

function takeAway(id: string) {
  leaving.add(id)
  toast.dismiss(id)
}

/**
 * "A device wants to connect", at the top right, while a device on this network shows a sign-in code
 * (docs/sign-in-with-a-code.md). It opens the dialog at that device, to sign it in or deny it.
 */
export function DeviceNotices({
  onSignIn,
}: {
  onSignIn: (code: string) => void
}) {
  const tv = useTv()
  const onLinkPage = useLocation({ select: (l) => l.pathname === "/link" })
  const waiting = $api.useQuery("get", "/api/auth/codes", undefined, {
    enabled: !onLinkPage,
    // Quicker while there's a notice, so it goes soon after its device.
    refetchInterval: (q) => (q.state.data?.length ? 2000 : 5000),
    refetchIntervalInBackground: false,
  })
  const shown = useRef(new Set<string>())
  const signIn = useEffectEvent(onSignIn)

  const devices = onLinkPage ? undefined : waiting.data
  useEffect(() => {
    if (!devices) return
    const now = new Set<string>()
    for (const d of devices) {
      const id = `device:${d.code}`
      now.add(id)
      if (shown.current.has(id) || handled.has(id)) continue
      shown.current.add(id)
      leaving.delete(id)
      toast("A device wants to connect", {
        id,
        description: [d.device ?? "Unknown device", d.address]
          .filter(Boolean)
          .join(" · "),
        position: "top-right",
        duration: Infinity,
        // A controller gets a button for it: the little cross in the corner is for a mouse.
        closeButton: !tv,
        cancel: tv
          ? { label: "Close", onClick: () => handled.add(id) }
          : undefined,
        onDismiss: () => {
          if (!leaving.delete(id)) handled.add(id)
        },
        action: {
          label: "Sign in…",
          onClick: () => {
            handled.add(id)
            signIn(d.code)
          },
        },
      })
    }
    for (const id of shown.current)
      if (!now.has(id)) {
        shown.current.delete(id)
        takeAway(id)
      }
    for (const id of handled) if (!now.has(id)) handled.delete(id)
  }, [devices, tv])

  // Away with the menu: signing in, the player, signing out.
  useEffect(() => {
    const ids = shown.current
    return () => {
      for (const id of ids) takeAway(id)
      ids.clear()
    }
  }, [onLinkPage])

  return null
}
