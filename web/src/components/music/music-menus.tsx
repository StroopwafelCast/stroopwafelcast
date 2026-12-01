import type { ReactElement, ReactNode } from "react"
import { useQueryClient } from "@tanstack/react-query"
import { useNavigate } from "@tanstack/react-router"
import type { TrackSummary } from "@/api/client"
import { albumQuery, artistQuery } from "@/api/queries"
import { Icon } from "@/components/icon"
import { useUserData } from "@/components/media/use-user-data"
import { useMusic } from "@/components/music/music-player"
import { AddToPlaylistMenu, type SubKit } from "@/components/music/playlists"
import { Button } from "@/components/ui/button"
import {
  ContextMenu,
  ContextMenuContent,
  ContextMenuItem,
  ContextMenuSeparator,
  ContextMenuSub,
  ContextMenuSubContent,
  ContextMenuSubTrigger,
  ContextMenuTrigger,
} from "@/components/ui/context-menu"
import {
  DropdownMenu,
  DropdownMenuContent,
  DropdownMenuItem,
  DropdownMenuSeparator,
  DropdownMenuSub,
  DropdownMenuSubContent,
  DropdownMenuSubTrigger,
  DropdownMenuTrigger,
} from "@/components/ui/dropdown-menu"
import {
  AddToQueueIcon,
  AlbumIcon,
  ArtistIcon,
  FavouriteIcon,
  MoreIcon,
  PlayIcon,
  PlayNextIcon,
  ShuffleIcon,
} from "@/lib/icons"

/** The two kinds of menu the same items go into: right-click / long-press, and the ⋯ button. */
type Kit = SubKit

/** Items a menu adds at its end (a playlist page: Remove from this playlist), made with the menu's own item. */
export type MenuExtra = (item: Kit["Item"]) => ReactNode
const CONTEXT: Kit = {
  Item: ContextMenuItem,
  Separator: ContextMenuSeparator,
  Sub: ContextMenuSub,
  SubTrigger: ContextMenuSubTrigger,
  SubContent: ContextMenuSubContent,
}
const DROPDOWN: Kit = {
  Item: DropdownMenuItem,
  Separator: DropdownMenuSeparator,
  Sub: DropdownMenuSub,
  SubTrigger: DropdownMenuSubTrigger,
  SubContent: DropdownMenuSubContent,
}

/** What a menu is about: songs it plays (got when needed: an album card's songs are fetched on click). */
export type MusicTarget =
  | { kind: "track"; track: TrackSummary; list: TrackSummary[]; index: number }
  | {
      kind: "album"
      id: string
      title: string
      isFavorite: boolean
      artist: { id: string; name: string }
    }
  | { kind: "artist"; id: string; name: string; isFavorite: boolean }

function Heart({ on }: { on: boolean }) {
  // The highlighted item recolours what's in it; a favourite's heart stays red.
  return (
    <Icon
      icon={FavouriteIcon}
      className={on ? "fill-red-500 text-red-500! **:text-red-500!" : undefined}
    />
  )
}

/** Mounted only while a menu is open, so a grid of cards doesn't hold a mutation each. */
function MenuItems({
  target,
  kit,
  extra,
}: {
  target: MusicTarget
  kit: Kit
  extra?: MenuExtra
}) {
  const { Item, Separator } = kit
  const music = useMusic()
  const navigate = useNavigate()
  const queryClient = useQueryClient()
  const id = target.kind === "track" ? target.track.id : target.id
  const userData = useUserData(id)
  const favorite =
    target.kind === "track" ? target.track.isFavorite : target.isFavorite

  const songs = async (): Promise<TrackSummary[]> => {
    if (target.kind === "track") return [target.track]
    if (target.kind === "album")
      return (await queryClient.fetchQuery(albumQuery(target.id))).tracks
    return (await queryClient.fetchQuery(artistQuery(target.id))).tracks
  }

  return (
    <>
      <Item
        onClick={() => {
          if (target.kind === "track") music.play(target.list, target.index)
          else void songs().then((t) => music.play(t))
        }}
      >
        <Icon icon={PlayIcon} />
        Play
      </Item>
      {target.kind !== "track" && (
        <Item
          onClick={() =>
            void songs().then((t) => music.play(t, null, { shuffle: true }))
          }
        >
          <Icon icon={ShuffleIcon} />
          Shuffle
        </Item>
      )}
      <Item onClick={() => void songs().then(music.playNext)}>
        <Icon icon={PlayNextIcon} />
        Play next
      </Item>
      <Item onClick={() => void songs().then(music.addToQueue)}>
        <Icon icon={AddToQueueIcon} />
        Add to queue
      </Item>
      <AddToPlaylistMenu kit={kit} songs={songs} />
      <Separator />
      {target.kind === "track" && (
        <Item
          onClick={() =>
            void navigate({
              to: "/music/albums/$albumId",
              params: { albumId: target.track.albumId },
            })
          }
        >
          <Icon icon={AlbumIcon} />
          Go to album
        </Item>
      )}
      {target.kind === "track" &&
        target.track.artists.map((a) => (
          <Item
            key={a.id}
            onClick={() =>
              void navigate({
                to: "/music/artists/$artistId",
                params: { artistId: a.id },
              })
            }
          >
            <Icon icon={ArtistIcon} />
            {target.track.artists.length > 1
              ? `Go to ${a.name}`
              : "Go to artist"}
          </Item>
        ))}
      {target.kind === "album" && (
        <Item
          onClick={() =>
            void navigate({
              to: "/music/artists/$artistId",
              params: { artistId: target.artist.id },
            })
          }
        >
          <Icon icon={ArtistIcon} />
          Go to artist
        </Item>
      )}
      <Item onClick={() => userData.mutate({ isFavorite: !favorite })}>
        <Heart on={favorite} />
        {favorite ? "Remove from favourites" : "Add to favourites"}
      </Item>
      {extra && (
        <>
          <Separator />
          {extra(Item)}
        </>
      )}
    </>
  )
}

/**
 * Right-click (long-press on touch) menu for a song, album or artist wherever it's shown: play, play next, add to
 * the queue, go to its album or artist, favourite. `children` is the element it opens on, rendered as is.
 */
export function MusicContextMenu({
  target,
  children,
  extra,
}: {
  target: MusicTarget
  children: ReactElement
  extra?: MenuExtra
}) {
  return (
    <ContextMenu>
      <ContextMenuTrigger render={children} />
      <ContextMenuContent className="w-52">
        <MenuItems target={target} kit={CONTEXT} extra={extra} />
      </ContextMenuContent>
    </ContextMenu>
  )
}

/** The same menu behind a ⋯ button (rows, album and artist pages). */
export function MusicMoreMenu({
  target,
  extra,
  size = "icon-sm",
  className,
}: {
  target: MusicTarget
  extra?: MenuExtra
  size?: "icon-sm" | "icon-lg"
  className?: string
}) {
  return (
    <DropdownMenu>
      <DropdownMenuTrigger
        render={
          <Button
            variant={size === "icon-lg" ? "outline" : "ghost"}
            size={size}
            aria-label="More actions"
            className={className}
          />
        }
      >
        <Icon icon={MoreIcon} />
      </DropdownMenuTrigger>
      <DropdownMenuContent align="end" className="w-52">
        <MenuItems target={target} kit={DROPDOWN} extra={extra} />
      </DropdownMenuContent>
    </DropdownMenu>
  )
}
