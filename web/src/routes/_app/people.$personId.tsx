import { useLayoutEffect, useRef, useState } from "react"
import { useQuery } from "@tanstack/react-query"
import { createFileRoute, Link } from "@tanstack/react-router"
import type { Schemas } from "@/api/client"
import { personQuery } from "@/api/queries"
import { ItemContextMenu } from "@/components/media/item-context-menu"
import { PlaceholderArt } from "@/components/media/placeholder-art"
import { PosterCard, posterState } from "@/components/media/poster-card"
import { Skeleton } from "@/components/ui/skeleton"
import { formatDay } from "@/lib/format"
import { useCardScale } from "@/lib/tv/tv-mode"
import { GRID_SIZES, useGridSize } from "@/lib/grid-size"
import { imageSrcSet, imageUrl } from "@/lib/images"
import { cn } from "@/lib/utils"

type PersonCredit = Schemas["PersonCredit"]

export const Route = createFileRoute("/_app/people/$personId")({
  loader: ({ context, params }) => {
    void context.queryClient.prefetchQuery(personQuery(params.personId))
  },
  component: PersonPage,
})

function PersonPage() {
  const { personId } = Route.useParams()
  const person = useQuery(personQuery(personId))

  if (person.isPending)
    return (
      <div className="flex gap-4 p-4">
        <Skeleton className="aspect-2/3 w-36 shrink-0 sm:w-48" />
        <div className="flex flex-1 flex-col gap-2 pt-1">
          <Skeleton className="h-6 w-48" />
          <Skeleton className="h-3 w-64" />
          <Skeleton className="h-16 w-full max-w-3xl" />
        </div>
      </div>
    )
  if (!person.data)
    return <p className="p-4 text-xs text-muted-foreground">Not found.</p>
  const p = person.data

  const life = [
    p.birthday &&
      `Born ${formatDay(p.birthday)}${p.birthplace ? ` in ${p.birthplace}` : ""}`,
    p.deathday && `Died ${formatDay(p.deathday)}`,
  ].filter(Boolean)
  const movies = p.credits.filter((c) => c.item.kind === "Movie")
  const shows = p.credits.filter((c) => c.item.kind === "Series")

  return (
    <div className="flex flex-col gap-6 p-4 pb-8">
      <div className="flex gap-4">
        <div className="aspect-2/3 w-36 shrink-0 self-start overflow-hidden rounded-md bg-muted shadow-lg ring-1 ring-foreground/10 sm:w-48">
          {p.image ? (
            <img
              src={imageUrl(p.image, 192)}
              srcSet={imageSrcSet(p.image, 192)}
              alt=""
              className="size-full object-cover"
            />
          ) : (
            <PlaceholderArt title={p.name} />
          )}
        </div>
        <div className="flex min-w-0 flex-1 flex-col gap-1.5 pt-1">
          <h1 className="text-xl font-semibold tracking-tight">{p.name}</h1>
          {life.length > 0 && (
            <p className="text-xs text-muted-foreground">{life.join(" · ")}</p>
          )}
          {p.biography && <Biography text={p.biography} />}
          <a
            href={`https://www.themoviedb.org/person/${p.tmdbId}`}
            target="_blank"
            rel="noreferrer"
            className="w-fit text-[0.6875rem] text-muted-foreground hover:text-foreground"
          >
            TMDB {p.tmdbId}
          </a>
        </div>
      </div>
      {movies.length > 0 && <CreditGrid title="Movies" credits={movies} />}
      {shows.length > 0 && <CreditGrid title="Shows" credits={shows} />}
    </div>
  )
}

/** Six lines, with "More" when there's more. */
function Biography({ text }: { text: string }) {
  const ref = useRef<HTMLParagraphElement>(null)
  const [open, setOpen] = useState(false)
  const [clamped, setClamped] = useState(false)
  useLayoutEffect(() => {
    const el = ref.current
    if (el) setClamped(el.scrollHeight > el.clientHeight + 1)
  }, [text])
  return (
    <div className="flex max-w-3xl flex-col items-start gap-0.5">
      <p
        ref={ref}
        className={cn(
          "text-xs/relaxed whitespace-pre-line",
          !open && "line-clamp-6"
        )}
      >
        {text}
      </p>
      {(clamped || open) && (
        <button
          type="button"
          className="text-[0.6875rem] text-muted-foreground hover:text-foreground"
          onClick={() => setOpen(!open)}
        >
          {open ? "Less" : "More"}
        </button>
      )}
    </div>
  )
}

function CreditGrid({
  title,
  credits,
}: {
  title: string
  credits: PersonCredit[]
}) {
  const [size] = useGridSize()
  const scale = useCardScale()
  const width = GRID_SIZES[size] * scale
  return (
    <section className="flex flex-col gap-2">
      <h2 className="text-xs font-semibold">
        {title}{" "}
        <span className="font-normal text-muted-foreground tabular-nums">
          {credits.length}
        </span>
      </h2>
      <div
        className="grid gap-x-3 gap-y-4"
        style={{
          gridTemplateColumns: `repeat(auto-fill, minmax(${width}px, 1fr))`,
        }}
      >
        {credits.map(({ item, roles }) => (
          <ItemContextMenu key={item.id} item={item}>
            <Link
              to="/items/$itemId"
              params={{ itemId: item.id }}
              className="rounded-md outline-none focus-visible:ring-2 focus-visible:ring-ring"
            >
              <PosterCard
                title={item.title}
                subtitle={[item.year, roles.join(", ")]
                  .filter(Boolean)
                  .join(" · ")}
                imageUrl={
                  item.primary ? imageUrl(item.primary, width * 1.4) : undefined
                }
                imageSrcSet={
                  item.primary
                    ? imageSrcSet(item.primary, width * 1.4)
                    : undefined
                }
                {...posterState(item)}
              />
            </Link>
          </ItemContextMenu>
        ))}
      </div>
    </section>
  )
}
