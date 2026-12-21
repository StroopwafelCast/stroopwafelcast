import { createFileRoute } from "@tanstack/react-router"
import { playbackQuery } from "@/api/queries"
import { Player } from "@/components/player/player"
import { RATES } from "@/components/player/speed-menu"

/** `title` ("0:121"): a Blu-ray's video besides the film, from the item page's extras. */
type Search = { t?: number; fileId?: string; rate?: number; title?: string }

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
    title:
      typeof search.title === "string" && /^0:\d+$/.test(search.title)
        ? search.title
        : undefined,
  }),
  loaderDeps: ({ search }) => ({ fileId: search.fileId, title: search.title }),
  loader: ({ context, params, deps }) => {
    void context.queryClient.prefetchQuery(
      playbackQuery(params.itemId, deps.fileId, deps.title)
    )
  },
  component: PlayPage,
})

function PlayPage() {
  const { itemId } = Route.useParams()
  const { t, fileId, rate, title } = Route.useSearch()
  return (
    <Player
      key={`${itemId}:${title ?? ""}`}
      itemId={itemId}
      startAt={t ?? 0}
      startRate={rate}
      fileId={fileId}
      title={title}
    />
  )
}
