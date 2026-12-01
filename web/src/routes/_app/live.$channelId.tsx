import { createFileRoute } from "@tanstack/react-router"
import { liveChannelsQuery } from "@/api/queries"
import { LivePlayer } from "@/components/live/live-player"

type Search = { group?: string }

export const Route = createFileRoute("/_app/live/$channelId")({
  staticData: { fullscreen: true },
  // The group it was opened from (Favourites, a playlist group): channel up/down stays in it.
  validateSearch: (search: Record<string, unknown>): Search => ({
    group: typeof search.group === "string" ? search.group : undefined,
  }),
  loader: ({ context }) => {
    void context.queryClient.prefetchQuery(liveChannelsQuery())
  },
  component: LivePage,
})

/** No key on the channel: changing channel keeps the same player and <video> (a phone keeps its permission to play). */
function LivePage() {
  const { channelId } = Route.useParams()
  const { group } = Route.useSearch()
  return <LivePlayer channelId={channelId} group={group} />
}
