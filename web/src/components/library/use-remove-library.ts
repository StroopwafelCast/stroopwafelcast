import { useMutation, useQueryClient } from "@tanstack/react-query"
import { fetchClient, unwrap } from "@/api/client"

/** Removes a library from StroopwafelCast. Nothing on disk is touched. */
export function useRemoveLibrary() {
  const queryClient = useQueryClient()
  return useMutation({
    mutationFn: (id: string) =>
      unwrap(
        fetchClient.DELETE("/api/libraries/{id}", {
          params: { path: { id } },
        })
      ),
    onSettled: () =>
      queryClient.invalidateQueries({ queryKey: ["get", "/api/libraries"] }),
  })
}
