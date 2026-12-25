import { useMemo } from "react"
import { useQueryClient } from "@tanstack/react-query"
import { $api, fetchClient, unwrap } from "@/api/client"
import type { components } from "@/api/schema"
import { useNotices } from "@/components/auth/use-notices"
import { formatWhen } from "@/lib/format"

type NewSignIn = components["schemas"]["NewSignIn"]

function titleOf(all: NewSignIn[]) {
  const [first] = all
  const devices =
    all.length === 1 ? "on a new device" : `on ${all.length} new devices`
  if (all.every((s) => s.mine)) return `You signed in ${devices}`
  if (all.every((s) => s.person === first.person))
    return `${first.person} signed in ${devices}`
  return `${all.length} new sign-ins`
}

/**
 * For administrators, at the top right: someone signed in on a device that is new to them (docs/devices.md). One notice for
 * all of them, with the last one's details. The server leaves out what this very browser did. Closed once, it's gone on all
 * of this administrator's devices.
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
  const notices = useMemo(() => {
    if (!data) return undefined
    // The newest first. Its id is the notice's, so one more sign-in replaces the notice.
    const [last] = data
    if (!last) return []
    return [
      {
        id: last.id,
        title: titleOf(data),
        description: [
          last.device ?? "Unknown device",
          last.address,
          formatWhen(last.at),
        ].join(" · "),
        action: data.every((s) => s.mine)
          ? { label: "Devices…", onClick: onShowDevices }
          : { label: "Users", onClick: onShowUsers },
        onHandled: () => {
          // Not saved: the notice comes back on the next visit.
          void unwrap(
            fetchClient.POST("/api/auth/sign-ins/seen", {
              body: { ids: data.map((s) => s.id) },
            })
          )
            .then(() =>
              queryClient.invalidateQueries(
                $api.queryOptions("get", "/api/auth/sign-ins")
              )
            )
            .catch(() => undefined)
        },
      },
    ]
  }, [data, onShowDevices, onShowUsers, queryClient])
  useNotices("sign-in", notices)
  return null
}
