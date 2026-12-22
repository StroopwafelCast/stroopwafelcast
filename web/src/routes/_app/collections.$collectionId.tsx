import { useState } from "react"
import { useQuery } from "@tanstack/react-query"
import { createFileRoute, Link, useRouter } from "@tanstack/react-router"
import type { ItemSummary } from "@/api/client"
import { collectionQuery } from "@/api/queries"
import {
  AddFilmsDialog,
  EditCollectionDialog,
  useCollectionEdits,
} from "@/components/collections/collections"
import { Icon } from "@/components/icon"
import { ItemContextMenu } from "@/components/media/item-context-menu"
import { PlaceholderArt } from "@/components/media/placeholder-art"
import { resumeSearch } from "@/components/media/play-buttons"
import { PosterCard, posterState } from "@/components/media/poster-card"
import {
  AlertDialog,
  AlertDialogAction,
  AlertDialogCancel,
  AlertDialogContent,
  AlertDialogDescription,
  AlertDialogFooter,
  AlertDialogHeader,
  AlertDialogTitle,
} from "@/components/ui/alert-dialog"
import { Button } from "@/components/ui/button"
import { ContextMenuItem } from "@/components/ui/context-menu"
import { Skeleton } from "@/components/ui/skeleton"
import { useCardScale } from "@/lib/tv/tv-mode"
import { GRID_SIZES, useGridSize } from "@/lib/grid-size"
import { AddIcon, CloseIcon, DeleteIcon, EditIcon, PlayIcon } from "@/lib/icons"
import { imageSrcSet, imageUrl } from "@/lib/images"
import { useMe } from "@/lib/use-me"
import { cn } from "@/lib/utils"

export const Route = createFileRoute("/_app/collections/$collectionId")({
  loader: ({ context, params }) => {
    void context.queryClient.prefetchQuery(collectionQuery(params.collectionId))
  },
  component: CollectionPage,
})

/**
 * A collection: its poster, overview and how many of its films are here ("3 of 9"), Play for the first one not
 * watched yet (by release), and the films as a poster grid. Admins add films, take them out, rename and delete it.
 */
function CollectionPage() {
  const { collectionId } = Route.useParams()
  const collection = useQuery(collectionQuery(collectionId))
  const me = useMe()
  const router = useRouter()
  const edits = useCollectionEdits()
  const [size] = useGridSize()
  const scale = useCardScale()
  const width = GRID_SIZES[size] * scale
  const [adding, setAdding] = useState(false)
  const [renaming, setRenaming] = useState(false)
  const [deleting, setDeleting] = useState(false)

  if (collection.isPending)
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
  if (!collection.data)
    return <p className="p-4 text-xs text-muted-foreground">Not found.</p>
  const c = collection.data
  const custom = c.tmdbId == null
  const next = c.items.find((i) => !i.played) ?? c.items[0]
  const count =
    c.partCount && c.partCount > c.items.length
      ? `${c.items.length} of ${c.partCount} movies`
      : `${c.items.length} ${c.items.length === 1 ? "movie" : "movies"}`
  const leave = () => {
    if (router.history.canGoBack()) router.history.back()
    else void router.navigate({ to: "/" })
  }
  const remove = (item: ItemSummary) =>
    edits.remove.mutate(
      { id: c.id, itemId: item.id },
      { onSuccess: (r) => r.gone && leave() }
    )

  return (
    <div className="flex flex-col gap-6 p-4 pb-8">
      <div className="flex gap-4">
        <div className="aspect-2/3 w-36 shrink-0 self-start overflow-hidden rounded-md bg-muted shadow-lg ring-1 ring-foreground/10 sm:w-48">
          {c.poster ? (
            <img
              src={imageUrl(c.poster, 192)}
              srcSet={imageSrcSet(c.poster, 192)}
              alt=""
              className="size-full object-cover"
            />
          ) : (
            <PlaceholderArt title={c.name} />
          )}
        </div>
        <div className="flex min-w-0 flex-1 flex-col gap-1.5 pt-1">
          <h1 className="text-xl font-semibold tracking-tight">{c.name}</h1>
          <p className="text-xs text-muted-foreground">{count}</p>
          <div className="flex flex-wrap items-center gap-1.5">
            {next && (
              <Button
                className="w-fit"
                render={
                  <Link
                    to="/play/$itemId"
                    params={{ itemId: next.id }}
                    search={resumeSearch(next.positionTicks)}
                  />
                }
                nativeButton={false}
              >
                <Icon icon={PlayIcon} data-icon="inline-start" />
                {next.positionTicks ? "Resume" : "Play"} {next.title}
              </Button>
            )}
            {me.isAdmin && (
              <>
                <Button variant="outline" onClick={() => setAdding(true)}>
                  <Icon icon={AddIcon} data-icon="inline-start" />
                  Add movies
                </Button>
                <Button
                  size="icon"
                  variant="ghost"
                  aria-label="Edit the collection"
                  title="Edit: name, description, image"
                  onClick={() => setRenaming(true)}
                >
                  <Icon icon={EditIcon} />
                </Button>
                <Button
                  size="icon"
                  variant="ghost"
                  aria-label="Delete the collection"
                  title="Delete the collection"
                  onClick={() => setDeleting(true)}
                >
                  <Icon icon={DeleteIcon} />
                </Button>
              </>
            )}
          </div>
          {c.overview && (
            <p className="max-w-3xl text-xs/relaxed">{c.overview}</p>
          )}
          {c.tmdbId != null && (
            <a
              href={`https://www.themoviedb.org/collection/${c.tmdbId}`}
              target="_blank"
              rel="noreferrer"
              className="w-fit text-[0.6875rem] text-muted-foreground hover:text-foreground"
            >
              TMDB {c.tmdbId}
            </a>
          )}
        </div>
      </div>
      <div
        className="grid gap-x-3 gap-y-4"
        style={{
          gridTemplateColumns: `repeat(auto-fill, minmax(${width}px, 1fr))`,
        }}
        data-testid="collection-films"
      >
        {c.items.map((item) => (
          <div key={item.id} className="group/film relative">
            <ItemContextMenu
              item={item}
              extra={
                me.isAdmin && (
                  <ContextMenuItem onClick={() => remove(item)}>
                    <Icon icon={CloseIcon} />
                    Remove from this collection
                  </ContextMenuItem>
                )
              }
            >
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
                      ? imageUrl(item.primary, width * 1.4)
                      : undefined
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
            {me.isAdmin && (
              // Outside the link: on hover, always on touch screens.
              <Button
                size="icon-xs"
                variant="secondary"
                aria-label={`Remove ${item.title} from this collection`}
                title="Remove from this collection"
                onClick={() => remove(item)}
                className={cn(
                  "absolute top-1.5 left-1.5 opacity-0 shadow group-hover/film:opacity-100 focus-visible:opacity-100 pointer-coarse:opacity-100"
                )}
              >
                <Icon icon={CloseIcon} />
              </Button>
            )}
          </div>
        ))}
      </div>

      {me.isAdmin && (
        <>
          <AddFilmsDialog
            collection={c}
            inIt={c.items.map((i) => i.id)}
            open={adding}
            onOpenChange={setAdding}
          />
          <EditCollectionDialog
            collection={c}
            open={renaming}
            onOpenChange={setRenaming}
          />
          <AlertDialog open={deleting} onOpenChange={setDeleting}>
            <AlertDialogContent size="sm">
              <AlertDialogHeader>
                <AlertDialogTitle>Delete {c.name}?</AlertDialogTitle>
                <AlertDialogDescription>
                  {custom
                    ? "The collection goes; its movies stay in the library."
                    : "Every movie is taken out of this TMDB collection, and stays out (also when its library adds movies automatically). The movies stay in the library."}
                </AlertDialogDescription>
              </AlertDialogHeader>
              <AlertDialogFooter>
                <AlertDialogCancel>Cancel</AlertDialogCancel>
                <AlertDialogAction
                  variant="destructive"
                  onClick={() =>
                    edits.delete.mutate(c.id, { onSuccess: leave })
                  }
                >
                  Delete
                </AlertDialogAction>
              </AlertDialogFooter>
            </AlertDialogContent>
          </AlertDialog>
        </>
      )}
    </div>
  )
}
