import type { Library } from "@/api/client"
import { Icon } from "@/components/icon"
import { Badge } from "@/components/ui/badge"
import { Button } from "@/components/ui/button"
import { Spinner } from "@/components/ui/spinner"
import { DeleteIcon, MoviesIcon, MusicIcon, ShowsIcon } from "@/lib/icons"
import { pathSegments } from "@/lib/paths"

/** Long mount paths (gvfs!) don't fit: show the tail, keep the full path in the tooltip. */
export function shortPath(path: string) {
  const parts = pathSegments(path)
  const separator = path.includes("\\") ? "\\" : "/"
  return parts.length > 3
    ? `…${separator}${parts.slice(-2).join(separator)}`
    : path
}

export function libraryTypeLabel(type: Library["type"]) {
  return type === "Shows" ? "TV shows" : type === "Music" ? "Music" : "Movies"
}

/** Compact list of libraries with a remove button per row (setup wizard). */
export function LibraryList({
  libraries,
  onRemove,
  removingId,
}: {
  libraries: Library[]
  onRemove: (library: Library) => void
  removingId?: string
}) {
  return (
    <ul className="flex flex-col divide-y rounded-md border">
      {libraries.map((l) => (
        <li key={l.id} className="flex items-center gap-2.5 px-2.5 py-2">
          <div className="flex size-7 shrink-0 items-center justify-center rounded-md bg-muted text-muted-foreground">
            <Icon
              icon={
                l.type === "Shows"
                  ? ShowsIcon
                  : l.type === "Music"
                    ? MusicIcon
                    : MoviesIcon
              }
            />
          </div>
          <div className="flex min-w-0 flex-1 flex-col gap-0.5">
            <div className="flex items-center gap-1.5">
              <span className="truncate font-medium">{l.name}</span>
              <Badge variant="secondary">{libraryTypeLabel(l.type)}</Badge>
            </div>
            {l.paths.map((p) => (
              <span
                key={p}
                title={p}
                className="truncate font-mono text-[0.6875rem] text-muted-foreground"
              >
                {shortPath(p)}
              </span>
            ))}
          </div>
          <Button
            type="button"
            variant="ghost"
            size="icon-sm"
            aria-label={`Remove ${l.name}`}
            disabled={removingId === l.id}
            onClick={() => onRemove(l)}
          >
            {removingId === l.id ? <Spinner /> : <Icon icon={DeleteIcon} />}
          </Button>
        </li>
      ))}
    </ul>
  )
}
