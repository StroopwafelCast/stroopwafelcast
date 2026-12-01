import type { AlbumSummary } from "@/api/client"
import { ScrollRow } from "@/components/media/scroll-row"
import { AlbumCard } from "@/components/music/music-cards"
import { useCardScale } from "@/lib/tv/tv-mode"

const WIDTH = 144

/** A titled row of album covers (More by, an artist's singles, Home's newest albums). */
export function AlbumRow({
  title,
  albums,
  withArtist = true,
}: {
  title: string
  albums: AlbumSummary[]
  withArtist?: boolean
}) {
  const width = WIDTH * useCardScale()
  if (!albums.length) return null
  return (
    <section className="flex flex-col gap-2" aria-label={title}>
      <h2 className="text-xs font-semibold">{title}</h2>
      <ScrollRow label={title}>
        {albums.map((album) => (
          <li key={album.id} className="shrink-0" style={{ width }}>
            <AlbumCard album={album} width={width} withArtist={withArtist} />
          </li>
        ))}
      </ScrollRow>
    </section>
  )
}
