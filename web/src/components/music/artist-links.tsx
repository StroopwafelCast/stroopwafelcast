import { Fragment } from "react"
import { Link } from "@tanstack/react-router"
import { cn } from "@/lib/utils"

/** A song's artists, each a link to their page, comma-separated. */
export function ArtistLinks({
  artists,
  className,
  onNavigate,
}: {
  artists: { id: string; name: string }[]
  className?: string
  onNavigate?: () => void
}) {
  return (
    <span className={cn("min-w-0", className)}>
      {artists.map((a, i) => (
        <Fragment key={a.id}>
          {i > 0 && ", "}
          <Link
            to="/music/artists/$artistId"
            params={{ artistId: a.id }}
            className="hover:text-foreground hover:underline"
            onClick={onNavigate}
          >
            {a.name}
          </Link>
        </Fragment>
      ))}
    </span>
  )
}
