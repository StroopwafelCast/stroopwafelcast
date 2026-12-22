import { useMemo } from "react"
import { useLocation } from "@tanstack/react-router"
import { $api } from "@/api/client"
import { useNotices } from "@/components/auth/use-notices"

/**
 * "A device wants to connect", at the top right, while a device on this network shows a sign-in code
 * (docs/sign-in-with-a-code.md). It opens the dialog at that device, to sign it in or deny it.
 */
export function DeviceNotices({
  onSignIn,
}: {
  onSignIn: (code: string) => void
}) {
  const onLinkPage = useLocation({ select: (l) => l.pathname === "/link" })
  const waiting = $api.useQuery("get", "/api/auth/codes", undefined, {
    enabled: !onLinkPage,
    // Quicker while there's a notice, so it goes soon after its device.
    refetchInterval: (q) => (q.state.data?.length ? 2000 : 5000),
    refetchIntervalInBackground: false,
  })
  const devices = onLinkPage ? undefined : waiting.data
  const notices = useMemo(
    () =>
      devices?.map((d) => ({
        id: d.code,
        title: "A device wants to connect",
        description: [d.device ?? "Unknown device", d.address]
          .filter(Boolean)
          .join(" · "),
        action: { label: "Sign in…", onClick: () => onSignIn(d.code) },
      })),
    [devices, onSignIn]
  )
  useNotices("device", notices)
  return null
}
