import {
  useMutation,
  useQueryClient,
  type QueryClient,
} from "@tanstack/react-query"
import { toast } from "sonner"
import { fetchClient, unwrap } from "@/api/client"
import { Icon } from "@/components/icon"
import { problemMessage } from "@/components/metadata/use-refresh-item"
import { Button } from "@/components/ui/button"
import { FavouriteIcon } from "@/lib/icons"
import { cn } from "@/lib/utils"

type Starred = { id: string; favorite: boolean }

/** Sets `favorite` on the one with this id in a cached list (or a guide's `channels`), leaving everything else. */
function patch(data: unknown, id: string, favorite: boolean): unknown {
  const mark = (list: Starred[]) =>
    list.map((x) => (x.id === id ? { ...x, favorite } : x))
  if (Array.isArray(data)) return mark(data as Starred[])
  if (data && typeof data === "object" && "channels" in data)
    return {
      ...data,
      channels: mark((data as { channels: Starred[] }).channels),
    }
  return data
}

/**
 * Starring a channel or station, for this user: shown at once in every cached list, put back with a message when the
 * server says no, and fetched again after the last change.
 */
function useFavorite(
  paths: readonly string[],
  send: (id: string, favorite: boolean) => Promise<unknown>,
  what: string
) {
  const queryClient = useQueryClient()
  const matches = (key: readonly unknown[]) =>
    key[0] === "get" && paths.includes(String(key[1]))
  return useMutation({
    mutationFn: ({ id, favorite }: { id: string; favorite: boolean }) =>
      send(id, favorite),
    onMutate: async ({ id, favorite }) => {
      await queryClient.cancelQueries({
        predicate: (q) => matches(q.queryKey),
      })
      const before = queryClient.getQueriesData({
        predicate: (q) => matches(q.queryKey),
      })
      queryClient.setQueriesData(
        { predicate: (q) => matches(q.queryKey) },
        (data: unknown) => patch(data, id, favorite)
      )
      return { before }
    },
    onError: (e, _vars, context) => {
      context?.before.forEach(([key, data]) =>
        queryClient.setQueryData(key, data)
      )
      toast.error(problemMessage(e, `Couldn't change the favourite ${what}`))
    },
    onSettled: () => refetch(queryClient, matches),
  })
}

function refetch(
  queryClient: QueryClient,
  matches: (key: readonly unknown[]) => boolean
) {
  if (queryClient.isMutating() > 1) return
  void queryClient.invalidateQueries({ predicate: (q) => matches(q.queryKey) })
}

const CHANNEL_PATHS = ["/api/livetv/channels", "/api/livetv/guide"] as const
const STATION_PATHS = ["/api/radio/stations"] as const

export function useFavoriteChannel() {
  return useFavorite(
    CHANNEL_PATHS,
    (id, favorite) =>
      unwrap(
        fetchClient.PUT("/api/livetv/channels/{id}/favorite", {
          params: { path: { id } },
          body: { favorite },
        })
      ),
    "channel"
  )
}

export function useFavoriteStation() {
  return useFavorite(
    STATION_PATHS,
    (id, favorite) =>
      unwrap(
        fetchClient.PUT("/api/radio/stations/{id}/favorite", {
          params: { path: { id } },
          body: { favorite },
        })
      ),
    "station"
  )
}

/** The heart that adds a channel or station to this user's favourites (filled red when it's one), as for films. */
export function FavoriteButton({
  favorite,
  name,
  onToggle,
  size = "icon",
  className,
}: {
  favorite: boolean
  name: string
  onToggle: () => void
  size?: "icon" | "icon-sm" | "icon-lg"
  className?: string
}) {
  const label = favorite
    ? `Remove ${name} from favourites`
    : `Add ${name} to favourites`
  return (
    <Button
      size={size}
      variant="ghost"
      aria-label={label}
      aria-pressed={favorite}
      title={favorite ? "Remove from favourites" : "Add to favourites"}
      onClick={(e) => {
        e.preventDefault() // inside a link (a channel row, a station tile)
        e.stopPropagation()
        onToggle()
      }}
      className={cn(!favorite && "text-muted-foreground", className)}
    >
      <Icon
        icon={FavouriteIcon}
        className={favorite ? "fill-current text-red-500" : undefined}
      />
    </Button>
  )
}
