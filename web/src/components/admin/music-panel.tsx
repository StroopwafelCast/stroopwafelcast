import { useId } from "react"
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query"
import { toast } from "sonner"
import { $api, fetchClient, unwrap } from "@/api/client"
import { navigationQuery } from "@/api/queries"
import { Field, FieldLabel } from "@/components/ui/field"
import { Skeleton } from "@/components/ui/skeleton"
import { Switch } from "@/components/ui/switch"

/** Administration → Music: whether music apps may use the Subsonic API (saved as it's switched). */
export function MusicPanel() {
  const id = useId()
  const queryClient = useQueryClient()
  const options = $api.queryOptions("get", "/api/admin/music")
  const settings = useQuery(options)
  const save = useMutation({
    mutationFn: (musicApps: boolean) =>
      unwrap(fetchClient.PUT("/api/admin/music", { body: { musicApps } })),
    onSuccess: (saved) => {
      queryClient.setQueryData(options.queryKey, saved)
      // The user menu offers Subsonic API… only while music apps are allowed.
      void queryClient.invalidateQueries({
        queryKey: navigationQuery().queryKey,
      })
    },
    onError: (error) => toast.error(error.message),
  })

  if (settings.isPending)
    return (
      <div className="p-4">
        <Skeleton className="h-5 w-56" />
      </div>
    )
  if (!settings.data)
    return (
      <p className="p-4 text-xs text-muted-foreground">
        The music settings couldn&apos;t be loaded.
      </p>
    )
  return (
    <div className="flex max-w-xl flex-col gap-4 p-4">
      <Field orientation="horizontal">
        <Switch
          id={`${id}-apps`}
          checked={save.isPending ? save.variables : settings.data.musicApps}
          disabled={save.isPending}
          onCheckedChange={(on) => save.mutate(on)}
        />
        <FieldLabel htmlFor={`${id}-apps`} className="font-normal">
          Music apps (Subsonic API)
        </FieldLabel>
      </Field>
    </div>
  )
}
