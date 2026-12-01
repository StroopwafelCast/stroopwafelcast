import {
  createContext,
  use,
  useCallback,
  useMemo,
  useState,
  type ComponentType,
  type ReactNode,
} from "react"
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query"
import { useNavigate } from "@tanstack/react-router"
import { toast } from "sonner"
import {
  ApiError,
  fetchClient,
  unwrap,
  type ImageRef,
  type PlaylistSummary,
  type TrackSummary,
} from "@/api/client"
import { PLAYLIST_PATHS, playlistsQuery } from "@/api/queries"
import { Icon } from "@/components/icon"
import { PlaceholderArt } from "@/components/media/placeholder-art"
import { Button } from "@/components/ui/button"
import {
  Dialog,
  DialogContent,
  DialogDescription,
  DialogHeader,
  DialogTitle,
} from "@/components/ui/dialog"
import { Field, FieldLabel } from "@/components/ui/field"
import { Input } from "@/components/ui/input"
import { Spinner } from "@/components/ui/spinner"
import { Switch } from "@/components/ui/switch"
import { AddIcon, PlaylistIcon } from "@/lib/icons"
import { imageSrcSet, imageUrl } from "@/lib/images"
import { cn } from "@/lib/utils"

/** A playlist's picture: its first four albums' covers in a square (one cover with fewer), else a gradient. */
export function PlaylistCover({
  covers,
  name,
  width,
  className,
}: {
  covers: ImageRef[]
  name: string
  width: number
  className?: string
}) {
  const four = covers.length >= 4
  return (
    <div
      className={cn(
        "relative grid aspect-square shrink-0 overflow-hidden rounded-sm bg-muted",
        four && "grid-cols-2",
        className
      )}
    >
      {covers.length === 0 ? (
        <PlaceholderArt title={name} showTitle={false} />
      ) : (
        covers
          .slice(0, four ? 4 : 1)
          .map((c) => (
            <img
              key={c.id}
              src={imageUrl(c, four ? width / 2 : width)}
              srcSet={imageSrcSet(c, four ? width / 2 : width)}
              alt=""
              loading="lazy"
              decoding="async"
              className="size-full object-cover"
            />
          ))
      )}
    </div>
  )
}

export function invalidatePlaylists(
  queryClient: ReturnType<typeof useQueryClient>
) {
  return queryClient.invalidateQueries({
    predicate: (q) =>
      typeof q.queryKey[1] === "string" &&
      (PLAYLIST_PATHS as readonly string[]).includes(q.queryKey[1]),
  })
}

function message(error: unknown, fallback: string) {
  return error instanceof ApiError ? error.message : fallback
}

type PlaylistActions = {
  /** Puts songs at the end of one of the user's playlists (leaving out what's in it), with a toast saying how it went. */
  addTo: (
    playlist: { id: string; name: string },
    tracks: TrackSummary[]
  ) => void
  /** Asks for a name and makes a playlist of these songs (none: an empty one). */
  create: (tracks: TrackSummary[]) => void
  /** Renames a playlist and shares it or not. */
  edit: (playlist: PlaylistSummary) => void
}

const PlaylistContext = createContext<PlaylistActions | null>(null)

export function usePlaylists() {
  const actions = use(PlaylistContext)
  if (!actions) throw new Error("usePlaylists outside PlaylistActionsProvider")
  return actions
}

/** The playlist dialogs (they outlive the menus that open them) and what the menus call. */
export function PlaylistActionsProvider({ children }: { children: ReactNode }) {
  const queryClient = useQueryClient()
  const [creating, setCreating] = useState<TrackSummary[] | null>(null)
  const [editing, setEditing] = useState<PlaylistSummary | null>(null)
  const addTo = useCallback<PlaylistActions["addTo"]>(
    (playlist, tracks) => {
      void unwrap(
        fetchClient.POST("/api/playlists/{id}/tracks", {
          params: { path: { id: playlist.id } },
          body: { trackIds: tracks.map((t) => t.id) },
        })
      )
        .then((result) => {
          if (result.added === 0) toast(`Already in ${playlist.name}`)
          else
            toast.success(
              result.added === 1
                ? `Added ${tracks.length === 1 ? tracks[0].title : "1 song"} to ${playlist.name}`
                : `Added ${result.added} songs to ${playlist.name}`
            )
          void invalidatePlaylists(queryClient)
        })
        .catch((e: unknown) =>
          toast.error(message(e, "Couldn't add to the playlist"))
        )
    },
    [queryClient]
  )
  const actions = useMemo<PlaylistActions>(
    () => ({
      addTo,
      create: (tracks) => setCreating(tracks),
      edit: (p) => setEditing(p),
    }),
    [addTo]
  )
  return (
    <PlaylistContext value={actions}>
      {children}
      <NameDialog
        key={creating ? "new" : editing?.id}
        open={!!creating || !!editing}
        playlist={editing}
        tracks={creating ?? []}
        onDone={() => {
          setCreating(null)
          setEditing(null)
        }}
      />
    </PlaylistContext>
  )
}

/** New playlist (a name; it holds the songs it was made with) or an existing one's name and sharing. */
function NameDialog({
  open,
  playlist,
  tracks,
  onDone,
}: {
  open: boolean
  playlist: PlaylistSummary | null
  tracks: TrackSummary[]
  onDone: () => void
}) {
  const queryClient = useQueryClient()
  const navigate = useNavigate()
  const [name, setName] = useState(playlist?.name ?? "")
  const [shared, setShared] = useState(playlist?.shared ?? false)
  const save = useMutation({
    mutationFn: () =>
      playlist
        ? unwrap(
            fetchClient.PUT("/api/playlists/{id}", {
              params: { path: { id: playlist.id } },
              body: { name: name.trim(), shared },
            })
          )
        : unwrap(
            fetchClient.POST("/api/playlists", {
              body: { name: name.trim(), trackIds: tracks.map((t) => t.id) },
            })
          ),
    onSuccess: (saved) => {
      void invalidatePlaylists(queryClient)
      onDone()
      if (!playlist) {
        toast.success(
          tracks.length
            ? `Made ${saved.name} with ${tracks.length === 1 ? "1 song" : `${tracks.length} songs`}`
            : `Made ${saved.name}`
        )
        void navigate({
          to: "/music/playlists/$playlistId",
          params: { playlistId: saved.id },
        })
      }
    },
    onError: (e) => toast.error(message(e, "Couldn't save the playlist")),
  })
  return (
    <Dialog open={open} onOpenChange={(o) => !o && onDone()}>
      <DialogContent className="sm:max-w-sm">
        <form
          className="flex flex-col gap-4"
          onSubmit={(e) => {
            e.preventDefault()
            if (name.trim()) save.mutate()
          }}
        >
          <DialogHeader>
            <DialogTitle>
              {playlist ? "Edit playlist" : "New playlist"}
            </DialogTitle>
            {!playlist && tracks.length > 0 && (
              <DialogDescription>
                {tracks.length === 1
                  ? tracks[0].title
                  : `${tracks.length} songs`}
              </DialogDescription>
            )}
          </DialogHeader>
          <Field>
            <FieldLabel htmlFor="playlist-name">Name</FieldLabel>
            <Input
              id="playlist-name"
              value={name}
              onChange={(e) => setName(e.target.value)}
              autoFocus
              required
              maxLength={256}
            />
          </Field>
          {playlist && (
            <Field orientation="horizontal">
              <Switch
                id="playlist-shared"
                checked={shared}
                onCheckedChange={setShared}
              />
              <FieldLabel htmlFor="playlist-shared" className="font-normal">
                Shared with everyone
              </FieldLabel>
            </Field>
          )}
          <div className="flex justify-end">
            <Button
              type="submit"
              disabled={save.isPending || !name.trim()}
              data-testid="playlist-save"
            >
              {save.isPending && <Spinner data-icon="inline-start" />}
              {playlist ? "Save" : "Make playlist"}
            </Button>
          </div>
        </form>
      </DialogContent>
    </Dialog>
  )
}

/** The menu kit a submenu goes into (right-click or ⋯). */
export type SubKit = {
  Item: ComponentType<{ onClick?: () => void; children: ReactNode }>
  Separator: ComponentType
  Sub: ComponentType<{ children: ReactNode }>
  SubTrigger: ComponentType<{ children: ReactNode }>
  SubContent: ComponentType<{ className?: string; children: ReactNode }>
}

/** "Add to playlist" ▸ New playlist…, then the user's own playlists (latest changed first). */
export function AddToPlaylistMenu({
  kit,
  songs,
}: {
  kit: SubKit
  songs: () => Promise<TrackSummary[]>
}) {
  const { Item, Separator, Sub, SubTrigger, SubContent } = kit
  const playlists = useQuery(playlistsQuery())
  const actions = usePlaylists()
  const own = playlists.data?.filter((p) => p.canEdit) ?? []
  return (
    <Sub>
      <SubTrigger>
        <Icon icon={PlaylistIcon} />
        Add to playlist
      </SubTrigger>
      <SubContent className="max-h-80 w-52 overflow-y-auto">
        <Item onClick={() => void songs().then(actions.create)}>
          <Icon icon={AddIcon} />
          New playlist…
        </Item>
        {own.length > 0 && <Separator />}
        {own.map((p) => (
          <Item
            key={p.id}
            onClick={() => void songs().then((t) => actions.addTo(p, t))}
          >
            <span className="truncate">{p.name}</span>
          </Item>
        ))}
      </SubContent>
    </Sub>
  )
}
