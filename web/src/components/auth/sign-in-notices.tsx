import { useMemo } from "react"
import { useQueryClient } from "@tanstack/react-query"
import { $api, fetchClient, unwrap } from "@/api/client"
import { useNotices } from "@/components/auth/use-notices"
import { formatWhen } from "@/lib/format"

/**
 * For administrators, at the top right: someone signed in on a device that is new to them (docs/devices.md). The server
 * leaves out what this very browser did. Closed once, it's gone on all of this administrator's devices.
 */
export function SignInNotices({
  onShowDevices,
  onShowUsers,
}: {
  onShowDevices: () => void
  onShowUsers: () => void
}) {
  const queryClient = useQueryClient()
  const { data } = $api.useQuery("get", "/api/auth/sign-ins", undefined, {
    refetchInterval: 5000,
    refetchIntervalInBackground: false,
  })
  const notices = useMemo(
    () =>
      data?.map((s) => ({
        id: s.id,
        title: s.mine
          ? "You signed in on a new device"
          : `${s.person} signed in on a new device`,
        description: [s.device ?? "Unknown device", s.address, formatWhen(s.at)]
          .filter(Boolean)
          .join(" · "),
        action: s.mine
          ? { label: "Devices…", onClick: onShowDevices }
          : { label: "Users", onClick: onShowUsers },
        onHandled: () => {
          // Not saved: the notice comes back on the next visit.
          void unwrap(
            fetchClient.POST("/api/auth/sign-ins/{id}/seen", {
              params: { path: { id: s.id } },
            })
          )
            .then(() =>
              queryClient.invalidateQueries(
                $api.queryOptions("get", "/api/auth/sign-ins")
              )
            )
            .catch(() => undefined)
        },
      })),
    [data, onShowDevices, onShowUsers, queryClient]
  )
  useNotices("sign-in", notices)
  return null
}
