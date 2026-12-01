import { useMutation, useQueryClient, type Query } from "@tanstack/react-query"
import { toast } from "sonner"
import { ApiError, fetchClient, unwrap } from "@/api/client"
import { USER_DATA_PATHS } from "@/api/queries"

type Change = {
  played?: boolean
  isFavorite?: boolean
  /** A resume point from the player (null: none). */
  positionTicks?: number | null
  progress?: number | null
}

const MUTATION_KEY = ["user-data"] as const

function holdsUserData(query: Query) {
  const path = query.queryKey[1]
  return (
    typeof path === "string" &&
    (USER_DATA_PATHS as readonly string[]).includes(path)
  )
}

/**
 * Played/favourite for one item, applied to every cached list and page at once (optimistic), then confirmed by the
 * server. Clicks on the same item run in order; when the last one settles, everything is refetched so derived
 * counts (a season's unplayed episodes) are exact again.
 */
export function useUserData(itemId: string) {
  const queryClient = useQueryClient()
  return useMutation({
    mutationKey: MUTATION_KEY,
    scope: { id: `user-data:${itemId}` },
    mutationFn: (change: Change) =>
      unwrap(
        fetchClient.PUT("/api/items/{id}/user-data", {
          params: { path: { id: itemId } },
          body: {
            played: change.played ?? null,
            isFavorite: change.isFavorite ?? null,
          },
        })
      ),
    onMutate: async (change) => {
      await queryClient.cancelQueries({ predicate: holdsUserData })
      const snapshot = queryClient.getQueriesData({ predicate: holdsUserData })
      queryClient.setQueriesData({ predicate: holdsUserData }, (data) =>
        patch(data, itemId, change, false)
      )
      return { snapshot }
    },
    onError: (error, _change, context) => {
      for (const [key, data] of context?.snapshot ?? [])
        queryClient.setQueryData(key, data)
      toast.error(
        error instanceof ApiError ? error.message : "Couldn't save that"
      )
    },
    onSettled: () => {
      if (queryClient.isMutating({ mutationKey: MUTATION_KEY }) <= 1)
        void queryClient.invalidateQueries({ predicate: holdsUserData })
    },
  })
}

/**
 * Returns `value` with the change applied to every object whose id matches (a list row, a page, a season), and, for
 * played on a series or season, to the seasons and episodes inside it. Unchanged branches keep their identity.
 */
function patch(
  value: unknown,
  id: string,
  change: Change,
  inside: boolean
): unknown {
  if (Array.isArray(value)) {
    let changed = false
    const next = value.map((v) => {
      const n = patch(v, id, change, inside)
      if (n !== v) changed = true
      return n
    })
    return changed ? next : value
  }
  if (!value || typeof value !== "object") return value

  const obj = value as Record<string, unknown>
  // A list row or page of it (music has favourites but no played state).
  const hit = obj.id === id && ("played" in obj || "isFavorite" in obj)
  const cascade =
    inside ||
    (hit &&
      change.played !== undefined &&
      !("kind" in obj && obj.kind === "Episode"))
  let next: Record<string, unknown> | null = null
  for (const [key, v] of Object.entries(obj)) {
    const n = patch(v, id, change, hit ? cascade : inside)
    if (n !== v) {
      next ??= { ...obj }
      next[key] = n
    }
  }
  if (hit) {
    next ??= { ...obj }
    apply(next, change)
  } else if (
    inside &&
    change.played !== undefined &&
    "played" in obj &&
    (obj.kind === "Episode" || "episodes" in obj)
  ) {
    next ??= { ...obj }
    apply(next, { played: change.played })
  }
  return next ?? value
}

/** Puts a change into every cached list and page that shows the item (no request; the player reports progress itself). */
export function patchUserData(
  queryClient: ReturnType<typeof useQueryClient>,
  itemId: string,
  change: Change
) {
  queryClient.setQueriesData({ predicate: holdsUserData }, (data) =>
    patch(data, itemId, change, false)
  )
}

function apply(obj: Record<string, unknown>, change: Change) {
  if (change.isFavorite !== undefined) obj.isFavorite = change.isFavorite
  if (change.positionTicks !== undefined && "positionTicks" in obj) {
    obj.positionTicks = change.positionTicks
    obj.progress = change.progress ?? null
  }
  if (change.played === undefined) return
  obj.played = change.played
  // Marking played or unplayed clears the resume point (the server does the same).
  if (change.positionTicks === undefined && "positionTicks" in obj) {
    obj.positionTicks = null
    obj.progress = null
  }
  if (
    typeof obj.unplayedCount === "number" &&
    typeof obj.playedCount === "number"
  ) {
    const total = obj.unplayedCount + obj.playedCount
    obj.unplayedCount = change.played ? 0 : total
    obj.playedCount = change.played ? total : 0
  }
}
