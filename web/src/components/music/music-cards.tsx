import { Link } from "@tanstack/react-router"
import type { AlbumSummary, ArtistSummary } from "@/api/client"
import { Icon } from "@/components/icon"
import { ArtistPicture, Cover } from "@/components/music/cover"
import { MusicContextMenu } from "@/components/music/music-menus"
import { FavouriteIcon } from "@/lib/icons"
import { plural } from "@/lib/format"

/** "ABBA · 1974", "Single · 2019", or the year alone on an artist's page. */
export function albumSubtitle(album: AlbumSummary, withArtist = true) {
  return [
    withArtist ? album.artist.name : album.type === "Album" ? null : album.type,
    album.year,
  ]
    .filter(Boolean)
    .join(" · ")
}

function Heart() {
  return (
    <span title="Favourite" className="absolute top-1 right-1 flex">
      <Icon
        icon={FavouriteIcon}
        className="size-4.5 fill-red-500 text-red-700 drop-shadow-[0_1px_1px_rgb(0_0_0/0.35)]"
        strokeWidth={1.75}
      />
    </span>
  )
}

/** A square cover with the title and artist below; opens the album, right-click for its menu. */
export function AlbumCard({
  album,
  width,
  withArtist = true,
}: {
  album: AlbumSummary
  width: number
  withArtist?: boolean
}) {
  return (
    <MusicContextMenu
      target={{
        kind: "album",
        id: album.id,
        title: album.title,
        isFavorite: album.isFavorite,
        artist: album.artist,
      }}
    >
      <Link
        to="/music/albums/$albumId"
        params={{ albumId: album.id }}
        className="group/poster flex min-w-0 flex-col gap-1 rounded-md outline-none focus-visible:ring-2 focus-visible:ring-ring"
        data-testid="album-card"
      >
        <div className="relative rounded-md ring-1 ring-foreground/5 group-hover/poster:ring-2 group-hover/poster:ring-ring">
          <Cover
            image={album.cover}
            title={album.title}
            width={width}
            className="w-full rounded-md"
            showTitle
          />
          {album.isFavorite && <Heart />}
        </div>
        <div className="min-w-0 px-0.5">
          <p className="truncate text-xs font-medium" title={album.title}>
            {album.title}
          </p>
          <p className="truncate text-[0.6875rem] text-muted-foreground">
            {albumSubtitle(album, withArtist)}
          </p>
        </div>
      </Link>
    </MusicContextMenu>
  )
}

/** A round picture with the name below; opens the artist. */
export function ArtistCard({
  artist,
  width,
}: {
  artist: ArtistSummary
  width: number
}) {
  return (
    <MusicContextMenu
      target={{
        kind: "artist",
        id: artist.id,
        name: artist.name,
        isFavorite: artist.isFavorite,
      }}
    >
      <Link
        to="/music/artists/$artistId"
        params={{ artistId: artist.id }}
        className="group/poster flex min-w-0 flex-col items-center gap-1.5 rounded-md outline-none focus-visible:ring-2 focus-visible:ring-ring"
        data-testid="artist-card"
      >
        <div className="relative w-full">
          <ArtistPicture
            image={artist.image}
            width={width}
            className="w-full ring-1 ring-foreground/5 group-hover/poster:ring-2 group-hover/poster:ring-ring"
          />
          {artist.isFavorite && <Heart />}
        </div>
        <div className="w-full min-w-0 px-0.5 text-center">
          <p className="truncate text-xs font-medium" title={artist.name}>
            {artist.name}
          </p>
          <p className="truncate text-[0.6875rem] text-muted-foreground">
            {artist.albumCount
              ? plural(artist.albumCount, "album")
              : plural(artist.trackCount, "song")}
          </p>
        </div>
      </Link>
    </MusicContextMenu>
  )
}
