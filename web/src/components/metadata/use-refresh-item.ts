import {
  useMutation,
  useQueryClient,
  type QueryClient,
} from "@tanstack/react-query"
import { toast } from "sonner"
import { ApiError, fetchClient, unwrap } from "@/api/client"

/** After Identify/Refresh: items, item pages, Home, people, search and Needs attention may all have changed. */
export function invalidateItems(queryClient: QueryClient) {
  return queryClient.invalidateQueries({
    predicate: (q) => {
      const path = q.queryKey[1]
      return (
        typeof path === "string" &&
        (path === "/api/items" ||
          path === "/api/items/{id}" ||
          path === "/api/home" ||
          path === "/api/people/{id}" ||
          path === "/api/search" ||
          path === "/api/issues")
      )
    },
  })
}

/** The server's message for a failed query (openapi-react-query throws the problem body, not an Error). */
export function problemMessage(error: unknown, fallback: string) {
  if (error instanceof Error) return error.message
  if (error && typeof error === "object" && "title" in error)
    return String((error as { title: unknown }).title)
  return fallback
}

/** Fetches an item from TMDB again (or searches when it isn't matched). */
export function useRefreshItem(itemId: string) {
  const queryClient = useQueryClient()
  return useMutation({
    mutationFn: () =>
      unwrap(
        fetchClient.POST("/api/items/{id}/refresh", {
          params: { path: { id: itemId } },
        })
      ),
    onSuccess: () => {
      void invalidateItems(queryClient)
      toast.success("Refreshed from TMDB")
    },
    onError: (error) =>
      toast.error(
        error instanceof ApiError ? error.message : "Couldn't refresh it"
      ),
  })
}
