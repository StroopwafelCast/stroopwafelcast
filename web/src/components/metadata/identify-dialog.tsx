import { useState } from "react"
import { useMutation, useQueryClient } from "@tanstack/react-query"
import { toast } from "sonner"
import {
  $api,
  ApiError,
  fetchClient,
  unwrap,
  type IdentifyCandidate,
} from "@/api/client"
import {
  invalidateItems,
  problemMessage,
} from "@/components/metadata/use-refresh-item"
import { Badge } from "@/components/ui/badge"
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
import { Skeleton } from "@/components/ui/skeleton"
import { Spinner } from "@/components/ui/spinner"

type Query = { name?: string; year?: number; imdbId?: string; tmdbId?: number }

/**
 * Jellyfin-style Identify: search TMDB by name + year, an IMDb id or a TMDB id (a pasted IMDb/TMDB link works in the
 * name field too), then pick the right entry. The pick is kept by later scans.
 */
export function IdentifyDialog({
  itemId,
  open,
  onOpenChange,
}: {
  itemId: string
  open: boolean
  onOpenChange: (open: boolean) => void
}) {
  return (
    <Dialog open={open} onOpenChange={onOpenChange}>
      <DialogContent className="sm:max-w-xl">
        {/* Mounted only while open, so every open starts from the item. */}
        {open && (
          <IdentifyForm itemId={itemId} onDone={() => onOpenChange(false)} />
        )}
      </DialogContent>
    </Dialog>
  )
}

function IdentifyForm({
  itemId,
  onDone,
}: {
  itemId: string
  onDone: () => void
}) {
  const queryClient = useQueryClient()
  const item = $api.useQuery("get", "/api/items/{id}", {
    params: { path: { id: itemId } },
  })
  const [form, setForm] = useState<{
    name?: string
    year?: string
    imdbId: string
    tmdbId: string
  }>({ imdbId: "", tmdbId: "" })
  const [query, setQuery] = useState<Query | null>(null)

  // Until the user edits them, the fields show the item's own title and year.
  const name = form.name ?? item.data?.title ?? ""
  const year = form.year ?? (item.data?.year ? String(item.data.year) : "")
  const effective: Query | null =
    query ??
    (item.data
      ? { name: item.data.title, year: item.data.year ?? undefined }
      : null)

  const candidates = $api.useQuery(
    "get",
    "/api/items/{id}/identify",
    { params: { path: { id: itemId }, query: effective ?? {} } },
    { enabled: !!effective, staleTime: 60_000, retry: false }
  )

  const apply = useMutation({
    mutationFn: (candidate: IdentifyCandidate) =>
      unwrap(
        fetchClient.POST("/api/items/{id}/identify", {
          params: { path: { id: itemId } },
          body: { tmdbId: candidate.tmdbId },
        })
      ),
    onSuccess: (detail) => {
      void invalidateItems(queryClient)
      toast.success(
        `Identified as ${detail.title}${detail.year ? ` (${detail.year})` : ""}`
      )
      onDone()
    },
    onError: (error) =>
      toast.error(
        error instanceof ApiError ? error.message : "Couldn't identify it"
      ),
  })

  const search = (e: React.FormEvent) => {
    e.preventDefault()
    const imdbId = form.imdbId.trim()
    const tmdbId = Number.parseInt(form.tmdbId.trim(), 10)
    const y = Number.parseInt(year, 10)
    setQuery(
      imdbId
        ? { imdbId }
        : Number.isFinite(tmdbId)
          ? { tmdbId }
          : { name: name.trim(), year: Number.isFinite(y) ? y : undefined }
    )
  }

  const kind = item.data?.kind === "Series" ? "series" : "movie"
  const error = candidates.error as unknown
  return (
    <>
      <DialogHeader>
        <DialogTitle>Identify</DialogTitle>
        <DialogDescription>
          Pick the TMDB {kind} this is. Search by name and year, or paste an
          IMDb id (tt0110413), a TMDB id, or a link to either.
        </DialogDescription>
      </DialogHeader>
      <form onSubmit={search} className="flex flex-col gap-2">
        <div className="grid grid-cols-[1fr_5rem] gap-2">
          <Field>
            <FieldLabel htmlFor="identify-name">Name</FieldLabel>
            <Input
              id="identify-name"
              value={name}
              onChange={(e) => setForm({ ...form, name: e.target.value })}
              autoFocus
            />
          </Field>
          <Field>
            <FieldLabel htmlFor="identify-year">Year</FieldLabel>
            <Input
              id="identify-year"
              inputMode="numeric"
              value={year}
              onChange={(e) => setForm({ ...form, year: e.target.value })}
            />
          </Field>
        </div>
        <div className="grid grid-cols-[1fr_1fr_auto] items-end gap-2">
          <Field>
            <FieldLabel htmlFor="identify-imdb">IMDb ID</FieldLabel>
            <Input
              id="identify-imdb"
              placeholder="tt0110413"
              className="font-mono"
              value={form.imdbId}
              onChange={(e) => setForm({ ...form, imdbId: e.target.value })}
            />
          </Field>
          <Field>
            <FieldLabel htmlFor="identify-tmdb">TMDB ID</FieldLabel>
            <Input
              id="identify-tmdb"
              inputMode="numeric"
              placeholder="101"
              className="font-mono"
              value={form.tmdbId}
              onChange={(e) => setForm({ ...form, tmdbId: e.target.value })}
            />
          </Field>
          <Button type="submit" disabled={candidates.isFetching}>
            {candidates.isFetching && <Spinner data-icon="inline-start" />}
            Search
          </Button>
        </div>
      </form>

      <div className="-mx-1 max-h-[24rem] min-h-24 overflow-y-auto px-1">
        {candidates.isPending ? (
          <div className="flex flex-col gap-1.5">
            {Array.from({ length: 3 }, (_, i) => (
              <Skeleton key={i} className="h-[4.75rem] w-full" />
            ))}
          </div>
        ) : error ? (
          <p className="py-6 text-center text-xs text-destructive">
            {problemMessage(error, "Search failed")}
          </p>
        ) : candidates.data?.length === 0 ? (
          <p className="py-6 text-center text-xs text-muted-foreground">
            Nothing found on TMDB. Try another spelling, no year, or an id.
          </p>
        ) : (
          <ul className="flex flex-col gap-0.5" aria-label="TMDB results">
            {candidates.data?.map((c) => (
              <li key={c.tmdbId}>
                <button
                  type="button"
                  disabled={apply.isPending}
                  onClick={() => apply.mutate(c)}
                  className="flex w-full gap-2.5 rounded-md p-1.5 text-left transition-colors hover:bg-muted disabled:opacity-60"
                >
                  <span className="aspect-2/3 w-[2.875rem] shrink-0 overflow-hidden rounded-[3px] bg-muted">
                    {c.posterUrl && (
                      <img
                        src={c.posterUrl}
                        alt=""
                        loading="lazy"
                        className="size-full object-cover"
                      />
                    )}
                  </span>
                  <span className="flex min-w-0 flex-1 flex-col gap-0.5">
                    <span className="flex items-baseline gap-1.5 text-xs">
                      <span className="truncate font-medium">{c.title}</span>
                      {c.year && (
                        <span className="text-muted-foreground tabular-nums">
                          {c.year}
                        </span>
                      )}
                      {c.isCurrent && (
                        <Badge variant="secondary" className="h-4 px-1">
                          Current
                        </Badge>
                      )}
                      <span className="ml-auto shrink-0 font-mono text-[0.6875rem] text-muted-foreground">
                        {apply.isPending &&
                        apply.variables?.tmdbId === c.tmdbId ? (
                          <Spinner className="size-3" />
                        ) : (
                          `TMDB ${c.tmdbId}`
                        )}
                      </span>
                    </span>
                    {c.originalTitle && c.originalTitle !== c.title && (
                      <span className="truncate text-[0.6875rem] text-muted-foreground italic">
                        {c.originalTitle}
                      </span>
                    )}
                    {c.overview && (
                      <span className="line-clamp-2 text-[0.6875rem] text-muted-foreground">
                        {c.overview}
                      </span>
                    )}
                  </span>
                </button>
              </li>
            ))}
          </ul>
        )}
      </div>
    </>
  )
}
