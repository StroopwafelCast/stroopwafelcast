import { useState } from "react"
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query"
import { createFileRoute, useNavigate } from "@tanstack/react-router"
import { toast } from "sonner"
import { ApiError, fetchClient, unwrap } from "@/api/client"
import { playlistQuery } from "@/api/queries"
import { movedOrder } from "@/components/admin/sortable-rows"
import { Icon } from "@/components/icon"
import { useMusic } from "@/components/music/music-player"
import {
  invalidatePlaylists,
  PlaylistCover,
  usePlaylists,
} from "@/components/music/playlists"
import {
  PlaylistTrackList,
  totalSeconds,
  TrackListHeader,
} from "@/components/music/track-list"
import {
  AlertDialog,
  AlertDialogAction,
  AlertDialogCancel,
  AlertDialogContent,
  AlertDialogFooter,
  AlertDialogHeader,
  AlertDialogTitle,
} from "@/components/ui/alert-dialog"
import { Badge } from "@/components/ui/badge"
import { Button } from "@/components/ui/button"
import {
  DropdownMenu,
  DropdownMenuContent,
  DropdownMenuItem,
  DropdownMenuTrigger,
} from "@/components/ui/dropdown-menu"
import { Skeleton } from "@/components/ui/skeleton"
import { formatRuntime, plural } from "@/lib/format"
import {
  DeleteIcon,
  EditIcon,
  MoreIcon,
  PlayIcon,
  ShuffleIcon,
} from "@/lib/icons"

export const Route = createFileRoute("/_app/music/playlists/$playlistId")({
  loader: ({ context, params }) => {
    void context.queryClient.prefetchQuery(playlistQuery(params.playlistId))
  },
  component: PlaylistPage,
})

const COLUMNS = { number: "index", album: true, plays: true } as const

/** A playlist: its covers, name and whose it is, Play/Shuffle, and its songs; its owner orders, renames, shares and deletes it. */
function PlaylistPage() {
  const { playlistId } = Route.useParams()
  const query = useQuery(playlistQuery(playlistId))
  const queryClient = useQueryClient()
  const navigate = useNavigate()
  const music = useMusic()
  const actions = usePlaylists()
  const [deleting, setDeleting] = useState(false)
  const key = playlistQuery(playlistId).queryKey
  type Detail = NonNullable<typeof query.data>

  // The new order (or one taken out): shown at once, then saved.
  const order = useMutation({
    mutationFn: (entryIds: string[]) =>
      unwrap(
        fetchClient.PUT("/api/playlists/{id}/entries", {
          params: { path: { id: playlistId } },
          body: { entryIds },
        })
      ),
    onMutate: async (entryIds) => {
      await queryClient.cancelQueries({ queryKey: key })
      queryClient.setQueryData(key, (d: Detail | undefined) =>
        d
          ? {
              ...d,
              entries: entryIds
                .map((id) => d.entries.find((e) => e.entryId === id)!)
                .filter(Boolean),
            }
          : d
      )
    },
    onError: (e) =>
      toast.error(
        e instanceof ApiError ? e.message : "Couldn't save the playlist"
      ),
    onSettled: () => void invalidatePlaylists(queryClient),
  })
  const remove = useMutation({
    mutationFn: () =>
      unwrap(
        fetchClient.DELETE("/api/playlists/{id}", {
          params: { path: { id: playlistId } },
        })
      ),
    onSuccess: () => {
      void invalidatePlaylists(queryClient)
      void navigate({ to: "/music/playlists" })
    },
    onError: (e) =>
      toast.error(
        e instanceof ApiError ? e.message : "Couldn't delete the playlist"
      ),
  })

  if (query.isPending)
    return (
      <div className="flex gap-4 p-4">
        <Skeleton className="size-40 shrink-0" />
        <Skeleton className="mt-10 h-6 w-1/3" />
      </div>
    )
  if (!query.data)
    return (
      <p className="p-4 text-xs text-muted-foreground">
        This playlist isn't here (any more).
      </p>
    )
  const { playlist, entries } = query.data
  const tracks = entries.map((e) => e.track)
  const ids = entries.map((e) => e.entryId)
  const whose =
    playlist.ownership === "Folder"
      ? "Music folder"
      : playlist.ownership === "Shared"
        ? `Shared by ${playlist.owner}`
        : playlist.shared
          ? "Shared"
          : null
  return (
    <div className="flex flex-col gap-6 pb-6">
      <div className="flex flex-col gap-4 px-4 pt-4 sm:flex-row sm:items-end">
        <PlaylistCover
          covers={playlist.covers}
          name={playlist.name}
          width={192}
          className="w-40 rounded-md shadow-lg sm:w-48"
        />
        <div className="flex min-w-0 flex-col gap-1.5">
          <p className="text-[0.6875rem] font-medium text-muted-foreground">
            Playlist
          </p>
          <h1
            className="text-xl font-semibold text-balance sm:text-2xl"
            data-testid="playlist-title"
          >
            {playlist.name}
          </h1>
          <p className="flex items-center gap-1.5 text-xs text-muted-foreground">
            {whose && <Badge variant="secondary">{whose}</Badge>}
            {[
              plural(entries.length, "song"),
              entries.length
                ? formatRuntime(totalSeconds(tracks) * 10_000_000)
                : null,
            ]
              .filter(Boolean)
              .join(" · ")}
          </p>
          <div className="mt-1 flex items-center gap-2">
            <Button
              size="lg"
              onClick={() => music.play(tracks)}
              // TV mode: the page starts here.
              data-tv-autofocus
              disabled={!tracks.length}
              data-testid="playlist-play"
            >
              <Icon icon={PlayIcon} data-icon="inline-start" />
              Play
            </Button>
            <Button
              size="lg"
              variant="outline"
              onClick={() => music.play(tracks, null, { shuffle: true })}
              disabled={!tracks.length}
            >
              <Icon icon={ShuffleIcon} data-icon="inline-start" />
              Shuffle
            </Button>
            {playlist.canEdit && (
              <DropdownMenu>
                <DropdownMenuTrigger
                  render={
                    <Button
                      size="icon-lg"
                      variant="outline"
                      aria-label="More actions"
                    />
                  }
                >
                  <Icon icon={MoreIcon} />
                </DropdownMenuTrigger>
                <DropdownMenuContent align="start" className="w-48">
                  <DropdownMenuItem onClick={() => actions.edit(playlist)}>
                    <Icon icon={EditIcon} />
                    Rename or share…
                  </DropdownMenuItem>
                  <DropdownMenuItem
                    variant="destructive"
                    onClick={() => setDeleting(true)}
                  >
                    <Icon icon={DeleteIcon} />
                    Delete playlist
                  </DropdownMenuItem>
                </DropdownMenuContent>
              </DropdownMenu>
            )}
          </div>
        </div>
      </div>
      {entries.length > 0 && (
        <div>
          <TrackListHeader
            columns={playlist.canEdit ? { ...COLUMNS, handle: true } : COLUMNS}
          />
          <PlaylistTrackList
            entries={entries.map((e) => ({ key: e.entryId, track: e.track }))}
            columns={COLUMNS}
            onMove={
              playlist.canEdit
                ? (id, after) =>
                    order.mutate(
                      movedOrder(
                        ids.map((i) => ({ id: i })),
                        id,
                        after
                      ).map((r) => r.id)
                    )
                : undefined
            }
            onRemove={
              playlist.canEdit
                ? (id) => order.mutate(ids.filter((i) => i !== id))
                : undefined
            }
          />
        </div>
      )}
      <AlertDialog open={deleting} onOpenChange={setDeleting}>
        <AlertDialogContent>
          <AlertDialogHeader>
            <AlertDialogTitle>Delete {playlist.name}?</AlertDialogTitle>
          </AlertDialogHeader>
          <AlertDialogFooter>
            <AlertDialogCancel>Cancel</AlertDialogCancel>
            <AlertDialogAction
              variant="destructive"
              onClick={() => remove.mutate()}
            >
              Delete
            </AlertDialogAction>
          </AlertDialogFooter>
        </AlertDialogContent>
      </AlertDialog>
    </div>
  )
}
