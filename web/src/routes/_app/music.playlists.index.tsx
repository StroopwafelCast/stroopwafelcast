import { useQuery } from "@tanstack/react-query"
import { createFileRoute, Link } from "@tanstack/react-router"
import { playlistsQuery } from "@/api/queries"
import { Icon } from "@/components/icon"
import { PlaylistCover, usePlaylists } from "@/components/music/playlists"
import { Button } from "@/components/ui/button"
import {
  Empty,
  EmptyContent,
  EmptyHeader,
  EmptyMedia,
  EmptyTitle,
} from "@/components/ui/empty"
import { Skeleton } from "@/components/ui/skeleton"
import { plural } from "@/lib/format"
import { useCardScale } from "@/lib/tv/tv-mode"
import { GRID_SIZES, useGridSize } from "@/lib/grid-size"
import { AddIcon, PlaylistIcon } from "@/lib/icons"

export const Route = createFileRoute("/_app/music/playlists/")({
  loader: ({ context }) => {
    void context.queryClient.prefetchQuery(playlistsQuery())
  },
  component: PlaylistsPage,
})

/** Your playlists, the ones others share, and the music folder's: covers in a grid, New playlist. */
function PlaylistsPage() {
  const playlists = useQuery(playlistsQuery())
  const actions = usePlaylists()
  const [size] = useGridSize()
  const scale = useCardScale()
  const width = GRID_SIZES[size] * scale
  return (
    <div className="flex flex-col">
      <div className="flex h-10 shrink-0 items-center gap-2 border-b px-4">
        <h1 className="text-sm font-semibold">Playlists</h1>
        <div className="ml-auto">
          <Button
            size="sm"
            variant="outline"
            onClick={() => actions.create([])}
            data-testid="new-playlist"
          >
            <Icon icon={AddIcon} data-icon="inline-start" />
            New playlist
          </Button>
        </div>
      </div>
      {playlists.isPending ? (
        <div className="grid grid-cols-[repeat(auto-fill,minmax(10rem,1fr))] gap-x-3 gap-y-4 p-4">
          {Array.from({ length: 6 }, (_, i) => (
            <Skeleton key={i} className="aspect-square w-full" />
          ))}
        </div>
      ) : !playlists.data?.length ? (
        <Empty className="py-16">
          <EmptyHeader>
            <EmptyMedia variant="icon">
              <Icon icon={PlaylistIcon} />
            </EmptyMedia>
            <EmptyTitle>No playlists yet</EmptyTitle>
          </EmptyHeader>
          <EmptyContent>
            <Button
              size="sm"
              variant="outline"
              onClick={() => actions.create([])}
            >
              New playlist
            </Button>
          </EmptyContent>
        </Empty>
      ) : (
        <div
          className="grid gap-x-3 gap-y-4 p-4"
          style={{
            gridTemplateColumns: `repeat(auto-fill, minmax(${width}px, 1fr))`,
          }}
        >
          {playlists.data.map((p) => (
            <Link
              key={p.id}
              to="/music/playlists/$playlistId"
              params={{ playlistId: p.id }}
              className="group/poster flex min-w-0 flex-col gap-1 rounded-md outline-none focus-visible:ring-2 focus-visible:ring-ring"
              data-testid="playlist-card"
            >
              <PlaylistCover
                covers={p.covers}
                name={p.name}
                width={width}
                className="w-full rounded-md ring-1 ring-foreground/5 group-hover/poster:ring-2 group-hover/poster:ring-ring"
              />
              <div className="min-w-0 px-0.5">
                <p className="truncate text-xs font-medium">{p.name}</p>
                <p className="truncate text-[0.6875rem] text-muted-foreground">
                  {[
                    p.ownership === "Own"
                      ? p.shared
                        ? "Shared"
                        : null
                      : p.ownership === "Folder"
                        ? "Music folder"
                        : p.owner,
                    plural(p.trackCount, "song"),
                  ]
                    .filter(Boolean)
                    .join(" · ")}
                </p>
              </div>
            </Link>
          ))}
        </div>
      )}
    </div>
  )
}
