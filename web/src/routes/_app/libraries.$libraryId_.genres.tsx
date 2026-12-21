import { useMemo } from "react"
import { useQuery } from "@tanstack/react-query"
import { createFileRoute, Link } from "@tanstack/react-router"
import { $api, type ItemSummary } from "@/api/client"
import { itemsQuery } from "@/api/queries"
import { ItemContextMenu } from "@/components/media/item-context-menu"
import { PosterCard, posterState } from "@/components/media/poster-card"
import { ScrollRow } from "@/components/media/scroll-row"
import { Skeleton } from "@/components/ui/skeleton"
import { useCardScale } from "@/lib/tv/tv-mode"
import { imageSrcSet, imageUrl } from "@/lib/images"
import { plural } from "@/lib/format"

export const Route = createFileRoute("/_app/libraries/$libraryId_/genres")({
  loader: ({ context, params }) => {
    void context.queryClient.prefetchQuery(
      itemsQuery(params.libraryId, "title", "asc")
    )
  },
  component: GenresPage,
})

/** Width of a poster in the rows. */
const CARD = 144
/** A row shows this many; its heading opens the rest. */
const PER_ROW = 24

/**
 * A library's genres, a row each (A–Z): unwatched films first, the best rated first. A row's heading opens the library
 * filtered to that genre. From the library's list (the one its page loads), so no extra request.
 */
function GenresPage() {
  const scale = useCardScale()
  const { libraryId } = Route.useParams()
  const libraries = $api.useQuery("get", "/api/libraries")
  const library = libraries.data?.find((l) => l.id === libraryId)
  const items = useQuery(itemsQuery(libraryId, "title", "asc"))
  const noun = library?.type === "Shows" ? "show" : "movie"

  const genres = useMemo(() => {
    const byGenre = new Map<string, ItemSummary[]>()
    for (const item of items.data ?? [])
      for (const genre of new Set(item.genres))
        byGenre.set(genre, [...(byGenre.get(genre) ?? []), item])
    return [...byGenre.entries()]
      .sort(([a], [b]) => a.localeCompare(b))
      .map(([genre, list]) => ({
        genre,
        count: list.length,
        items: [...list]
          .sort(
            (a, b) =>
              Number(a.played) - Number(b.played) ||
              (b.communityRating ?? 0) - (a.communityRating ?? 0)
          )
          .slice(0, PER_ROW),
      }))
  }, [items.data])

  return (
    <div className="flex flex-col">
      <div className="flex h-10 shrink-0 items-center gap-2 border-b px-4">
        <h1 className="truncate text-sm font-semibold">
          {library?.name ?? "Library"} · Genres
        </h1>
      </div>
      <div className="flex flex-col gap-6 p-4 pb-8" data-testid="genre-rows">
        {items.isPending ? (
          Array.from({ length: 3 }, (_, i) => (
            <div key={i} className="flex flex-col gap-2">
              <Skeleton className="h-3 w-32" />
              <div className="flex gap-3 overflow-hidden">
                {Array.from({ length: 8 }, (_, j) => (
                  <Skeleton
                    key={j}
                    className="aspect-2/3 shrink-0"
                    style={{ width: CARD * scale }}
                  />
                ))}
              </div>
            </div>
          ))
        ) : genres.length === 0 ? (
          <p className="text-xs text-muted-foreground">
            No genres yet: they come with the metadata from TMDB or NFO files.
          </p>
        ) : (
          genres.map((g) => (
            <section
              key={g.genre}
              className="flex flex-col gap-2"
              aria-label={g.genre}
            >
              <h2 className="text-xs font-semibold">
                <Link
                  to="/libraries/$libraryId"
                  params={{ libraryId }}
                  search={{ genres: [g.genre] }}
                  className="hover:underline"
                >
                  {g.genre}{" "}
                  <span className="font-normal text-muted-foreground">
                    · {plural(g.count, noun)} ›
                  </span>
                </Link>
              </h2>
              <ScrollRow label={g.genre}>
                {g.items.map((item) => (
                  <li
                    key={item.id}
                    className="shrink-0"
                    style={{ width: CARD * scale }}
                  >
                    <ItemContextMenu item={item}>
                      <Link
                        to="/items/$itemId"
                        params={{ itemId: item.id }}
                        className="block rounded-md outline-none focus-visible:ring-2 focus-visible:ring-ring"
                      >
                        <PosterCard
                          title={item.title}
                          subtitle={item.year ? String(item.year) : undefined}
                          imageUrl={
                            item.primary
                              ? imageUrl(item.primary, CARD * scale)
                              : undefined
                          }
                          imageSrcSet={
                            item.primary
                              ? imageSrcSet(item.primary, CARD * scale)
                              : undefined
                          }
                          {...posterState(item)}
                        />
                      </Link>
                    </ItemContextMenu>
                  </li>
                ))}
              </ScrollRow>
            </section>
          ))
        )}
      </div>
    </div>
  )
}
