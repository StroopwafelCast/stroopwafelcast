import { useState, type ReactElement } from "react"
import { useNavigate, useRouter } from "@tanstack/react-router"
import type { ItemKind } from "@/api/client"
import { CollectionsDialog } from "@/components/collections/collections"
import { Icon } from "@/components/icon"
import { useFetches } from "@/components/media/use-fetches"
import { useUserData } from "@/components/media/use-user-data"
import { IdentifyDialog } from "@/components/metadata/identify-dialog"
import { useRefreshItem } from "@/components/metadata/use-refresh-item"
import {
  ContextMenu,
  ContextMenuContent,
  ContextMenuItem,
  ContextMenuSeparator,
  ContextMenuTrigger,
} from "@/components/ui/context-menu"
import {
  CheckCircleIcon,
  CollectionIcon,
  FavouriteIcon,
  NewTabIcon,
  PlayIcon,
  RefreshIcon,
  SearchIcon,
  UnplayedIcon,
} from "@/lib/icons"
import { formatClock, ticksToSeconds } from "@/lib/format"
import { useMe } from "@/lib/use-me"

type MenuTarget = {
  id: string
  libraryId?: string
  title: string
  kind: ItemKind
  played: boolean
  isFavorite: boolean
  positionTicks?: number | null
  /** A show's or season's played episodes. */
  playedCount?: number | null
}

/**
 * Right-click (long-press on touch) menu for a movie, show, season or episode wherever it's shown: played, favourite,
 * and for admins Identify, Refresh and a film's collections. `children` is the element it opens on (a card's link, a
 * table row); it's rendered as is, with the menu's props merged in. `extra` adds items at the end (a collection's page:
 * "Remove from this collection").
 */
export function ItemContextMenu({
  item,
  children,
  extra,
}: {
  item: MenuTarget
  children: ReactElement
  extra?: React.ReactNode
}) {
  const me = useMe()
  // The dialogs outlive the menu (which closes on click), so their state lives here.
  const [identifying, setIdentifying] = useState(false)
  const [collecting, setCollecting] = useState(false)
  return (
    <>
      <ContextMenu>
        <ContextMenuTrigger render={children} />
        <ContextMenuContent className="w-52">
          <ItemMenuItems
            item={item}
            isAdmin={me.isAdmin}
            onIdentify={() => setIdentifying(true)}
            onCollections={() => setCollecting(true)}
          />
          {extra && (
            <>
              <ContextMenuSeparator />
              {extra}
            </>
          )}
        </ContextMenuContent>
      </ContextMenu>
      {identifying && (
        <IdentifyDialog itemId={item.id} open onOpenChange={setIdentifying} />
      )}
      {collecting && (
        <CollectionsDialog item={item} open onOpenChange={setCollecting} />
      )}
    </>
  )
}

/** Started but not played: a resume point, or some of a show's or season's episodes played. Such an item offers both
 * Mark played and Mark unplayed (which clears the resume point or the episodes). */
export function partlyWatched(item: {
  played: boolean
  positionTicks?: number | null
  playedCount?: number | null
}) {
  return !item.played && (!!item.positionTicks || !!item.playedCount)
}

/** Mounted only while the menu is open, so a grid of cards doesn't hold a mutation per card. */
function ItemMenuItems({
  item,
  isAdmin,
  onIdentify,
  onCollections,
}: {
  item: MenuTarget
  isAdmin: boolean
  onIdentify: () => void
  onCollections: () => void
}) {
  const userData = useUserData(item.id)
  const refresh = useRefreshItem(item.id)
  const router = useRouter()
  const navigate = useNavigate()
  const canPlay =
    item.kind === "Movie" ||
    item.kind === "Episode" ||
    item.kind === "Extra" ||
    item.kind === "Recording"
  const playable = item.kind !== "Extra"
  const favourable =
    item.kind === "Movie" || item.kind === "Series" || item.kind === "Episode"
  // Identify and Refresh ask TMDB: not for a library that doesn't fetch from the internet.
  const fetches = useFetches(item.libraryId)
  const identifiable =
    (item.kind === "Movie" || item.kind === "Series") && fetches

  const play = (t?: number) =>
    void navigate({
      to: "/play/$itemId",
      params: { itemId: item.id },
      search: t ? { t } : {},
    })

  return (
    <>
      {canPlay && (
        <>
          <ContextMenuItem
            onClick={() =>
              play(
                item.positionTicks
                  ? Math.floor(ticksToSeconds(item.positionTicks))
                  : undefined
              )
            }
          >
            <Icon icon={PlayIcon} />
            {item.positionTicks
              ? `Resume ${formatClock(ticksToSeconds(item.positionTicks))}`
              : "Play"}
          </ContextMenuItem>
          {!!item.positionTicks && (
            <ContextMenuItem onClick={() => play()}>
              <Icon icon={PlayIcon} />
              Play from start
            </ContextMenuItem>
          )}
          <ContextMenuSeparator />
        </>
      )}
      {playable && !item.played && (
        <ContextMenuItem onClick={() => userData.mutate({ played: true })}>
          <Icon icon={CheckCircleIcon} />
          Mark played
        </ContextMenuItem>
      )}
      {playable && (item.played || partlyWatched(item)) && (
        <ContextMenuItem onClick={() => userData.mutate({ played: false })}>
          <Icon icon={UnplayedIcon} />
          Mark unplayed
        </ContextMenuItem>
      )}
      {favourable && (
        <ContextMenuItem
          onClick={() => userData.mutate({ isFavorite: !item.isFavorite })}
        >
          <Icon
            icon={FavouriteIcon}
            // The highlighted item recolours everything inside it, down to the icon's paths (their outline is
            // currentColor); a favourite's heart stays red.
            className={
              item.isFavorite
                ? "fill-red-500 text-red-500! **:text-red-500!"
                : undefined
            }
          />
          {item.isFavorite ? "Remove from favourites" : "Add to favourites"}
        </ContextMenuItem>
      )}
      {isAdmin && identifiable && (
        <>
          <ContextMenuSeparator />
          <ContextMenuItem onClick={onIdentify}>
            <Icon icon={SearchIcon} />
            Identify…
          </ContextMenuItem>
          <ContextMenuItem onClick={() => refresh.mutate()}>
            <Icon icon={RefreshIcon} />
            Refresh metadata
          </ContextMenuItem>
          {item.kind === "Movie" && (
            <ContextMenuItem onClick={onCollections}>
              <Icon icon={CollectionIcon} />
              Collections…
            </ContextMenuItem>
          )}
        </>
      )}
      <ContextMenuSeparator />
      {/* Right-click replaces the browser's own menu on these links, so keep its most used entry. */}
      <ContextMenuItem
        onClick={() =>
          window.open(
            router.buildLocation({
              to: "/items/$itemId",
              params: { itemId: item.id },
            }).href,
            "_blank",
            "noopener"
          )
        }
      >
        <Icon icon={NewTabIcon} />
        Open in new tab
      </ContextMenuItem>
    </>
  )
}
