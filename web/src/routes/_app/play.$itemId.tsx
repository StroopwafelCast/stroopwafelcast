import { createFileRoute } from "@tanstack/react-router"
import { playbackQuery } from "@/api/queries"
import { Player } from "@/components/player/player"
import { RATES } from "@/components/player/speed-menu"

type Search = { t?: number; fileId?: string; rate?: number }

export const Route = createFileRoute("/_app/play/$itemId")({
  staticData: { fullscreen: true },
  validateSearch: (search: Record<string, unknown>): Search => ({
    t: typeof search.t === "number" && search.t > 0 ? search.t : undefined,
    fileId: typeof search.fileId === "string" ? search.fileId : undefined,
    rate:
      typeof search.rate === "number" &&
      search.rate !== 1 &&
      RATES.includes(search.rate)
        ? search.rate
        : undefined,
  }),
  loaderDeps: ({ search }) => ({ fileId: search.fileId }),
  loader: ({ context, params, deps }) => {
    void context.queryClient.prefetchQuery(
      playbackQuery(params.itemId, deps.fileId)
    )
  },
  component: PlayPage,
})

function PlayPage() {
  const { itemId } = Route.useParams()
  const { t, fileId, rate } = Route.useSearch()
  return (
    <Player
      key={itemId}
      itemId={itemId}
      startAt={t ?? 0}
      startRate={rate}
      fileId={fileId}
    />
  )
}
