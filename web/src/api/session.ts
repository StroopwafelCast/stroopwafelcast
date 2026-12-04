import { queryOptions, type QueryClient } from "@tanstack/react-query"
import { fetchClient, type Me } from "./client"

/** Current user, or null when not signed in. Never throws for 401. */
export const meQuery = queryOptions({
  queryKey: ["session", "me"],
  queryFn: async (): Promise<Me | null> => {
    const { data, response } = await fetchClient.GET("/api/auth/me")
    if (response.status === 401) return null
    if (!response.ok)
      throw new Error(`Failed to load session (${response.status})`)
    return data ?? null
  },
  staleTime: 5 * 60_000,
})

export const setupStatusQuery = queryOptions({
  queryKey: ["setup", "status"],
  queryFn: async () => {
    const { data, response } = await fetchClient.GET("/api/setup/status")
    if (!response.ok || !data)
      throw new Error(`Failed to load setup status (${response.status})`)
    return data
  },
  staleTime: Infinity,
})

/** Drops everything a user loaded (lists, pages, their played/favourite state); keeps the session and setup state. */
export function clearUserData(queryClient: QueryClient) {
  queryClient.removeQueries({
    predicate: (q) => q.queryKey[0] !== "session" && q.queryKey[0] !== "setup",
  })
}

export function setSession(queryClient: QueryClient, me: Me | null) {
  const previous = queryClient.getQueryData(meQuery.queryKey)
  if (me && previous && previous.id !== me.id) clearUserData(queryClient)
  queryClient.setQueryData(meQuery.queryKey, me)
  // Someone is signed in, so setup is done; what else the status says (this device at home, codes) stays.
  if (me)
    queryClient.setQueryData(
      setupStatusQuery.queryKey,
      (status) => status && { ...status, isSetupComplete: true }
    )
}
