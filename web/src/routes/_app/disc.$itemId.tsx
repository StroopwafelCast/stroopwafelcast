import { createFileRoute } from "@tanstack/react-router"
import { playbackQuery } from "@/api/queries"
import { DiscPlayer } from "@/components/disc/disc-player"

type Search = { t?: number; fileId?: string; title?: string }

/**
 * A DVD (M14): Play on a disc film comes here and plays the film, from `t` (Resume); the Disc menu button opens its menus.
 * `title` ("1:3") plays one of the disc's titles from the item page's extras.
 */
export const Route = createFileRoute("/_app/disc/$itemId")({
  staticData: { fullscreen: true },
  validateSearch: (search: Record<string, unknown>): Search => ({
    t: typeof search.t === "number" && search.t > 0 ? search.t : undefined,
    fileId: typeof search.fileId === "string" ? search.fileId : undefined,
    title:
      typeof search.title === "string" && /^\d+:\d+$/.test(search.title)
        ? search.title
        : undefined,
  }),
  loaderDeps: ({ search }) => ({ fileId: search.fileId }),
  loader: ({ context, params, deps }) => {
    void context.queryClient.prefetchQuery(
      playbackQuery(params.itemId, deps.fileId)
    )
  },
  component: DiscPage,
})

function DiscPage() {
  const { itemId } = Route.useParams()
  const { t, fileId, title } = Route.useSearch()
  return (
    <DiscPlayer
      key={`${itemId}:${title ?? ""}`}
      itemId={itemId}
      fileId={fileId}
      startAt={t ?? 0}
      title={title}
    />
  )
}
