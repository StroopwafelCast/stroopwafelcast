import { useState } from "react"
import { useMutation, useQueryClient } from "@tanstack/react-query"
import { toast } from "sonner"
import { $api, ApiError, fetchClient, unwrap } from "@/api/client"
import { Icon } from "@/components/icon"
import {
  invalidateItems,
  problemMessage,
} from "@/components/metadata/use-refresh-item"
import {
  DropdownMenuGroup,
  DropdownMenuLabel,
  DropdownMenuRadioGroup,
  DropdownMenuRadioItem,
  DropdownMenuSeparator,
  DropdownMenuSub,
  DropdownMenuSubContent,
  DropdownMenuSubTrigger,
} from "@/components/ui/dropdown-menu"
import { Spinner } from "@/components/ui/spinner"
import { ListIcon } from "@/lib/icons"

const DEFAULT = "default"

/**
 * Which of TMDB's episode orders the files follow ("Absolute Order", DVD, ...). For shows whose seasons on disk don't
 * match TMDB's (Initial D: the movie is season 3 on disk). A submenu of a show's ⋯ menu; options load when it opens.
 */
export function EpisodeOrderSubmenu({
  seriesId,
  current,
}: {
  seriesId: string
  current: string | null
}) {
  const queryClient = useQueryClient()
  const [open, setOpen] = useState(false)
  const orders = $api.useQuery(
    "get",
    "/api/items/{id}/episode-orders",
    { params: { path: { id: seriesId } } },
    { enabled: open, staleTime: 5 * 60_000, retry: false }
  )
  const change = useMutation({
    mutationFn: (groupId: string | null) =>
      unwrap(
        fetchClient.PUT("/api/items/{id}/episode-order", {
          params: { path: { id: seriesId } },
          body: { groupId },
        })
      ),
    onSuccess: () => {
      void invalidateItems(queryClient)
      void queryClient.invalidateQueries({
        queryKey: ["get", "/api/items/{id}/episode-orders"],
      })
      toast.success("Episode order changed")
    },
    onError: (error) =>
      toast.error(
        error instanceof ApiError
          ? error.message
          : "Couldn't change the episode order"
      ),
  })

  return (
    <DropdownMenuSub open={open} onOpenChange={setOpen}>
      <DropdownMenuSubTrigger disabled={change.isPending}>
        {change.isPending ? <Spinner /> : <Icon icon={ListIcon} />}
        Episode order{current ? ": custom" : ""}
      </DropdownMenuSubTrigger>
      <DropdownMenuSubContent className="w-72">
        <DropdownMenuGroup>
          <DropdownMenuLabel>
            Which TMDB episode order do the files follow?
          </DropdownMenuLabel>
        </DropdownMenuGroup>
        <DropdownMenuSeparator />
        {orders.isPending ? (
          <div className="flex justify-center p-2">
            <Spinner />
          </div>
        ) : orders.isError ? (
          <p className="p-2 text-xs text-destructive">
            {problemMessage(
              orders.error as unknown,
              "Couldn't load the episode orders"
            )}
          </p>
        ) : (
          <DropdownMenuRadioGroup
            value={current ?? DEFAULT}
            onValueChange={(value: string) =>
              value !== (current ?? DEFAULT) &&
              change.mutate(value === DEFAULT ? null : value)
            }
          >
            <DropdownMenuRadioItem value={DEFAULT}>
              TMDB&apos;s seasons (default)
            </DropdownMenuRadioItem>
            {orders.data?.orders.map((o) => (
              <DropdownMenuRadioItem key={o.id} value={o.id}>
                <span className="flex min-w-0 flex-col">
                  <span className="truncate">{o.name}</span>
                  <span className="text-[0.625rem] text-muted-foreground">
                    {o.seasons} seasons · {o.episodes} episodes
                  </span>
                </span>
              </DropdownMenuRadioItem>
            ))}
          </DropdownMenuRadioGroup>
        )}
      </DropdownMenuSubContent>
    </DropdownMenuSub>
  )
}
