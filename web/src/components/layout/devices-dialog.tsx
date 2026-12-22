import { useMutation, useQueryClient } from "@tanstack/react-query"
import { toast } from "sonner"
import { $api, fetchClient, unwrap, type Schemas } from "@/api/client"
import { DeviceIcon } from "@/components/auth/device-icon"
import { Badge } from "@/components/ui/badge"
import { Button } from "@/components/ui/button"
import {
  Dialog,
  DialogContent,
  DialogHeader,
  DialogTitle,
} from "@/components/ui/dialog"
import { Skeleton } from "@/components/ui/skeleton"
import { Spinner } from "@/components/ui/spinner"
import { formatRelative } from "@/lib/format"
import { useTv } from "@/lib/tv/tv-mode"

type Device = Schemas["DeviceResponse"]

/** The user menu's Devices… (docs/devices.md): where this person is signed in, and where they were. */
export function DevicesDialog({
  open,
  onOpenChange,
}: {
  open: boolean
  onOpenChange: (open: boolean) => void
}) {
  return (
    <Dialog open={open} onOpenChange={onOpenChange}>
      <DialogContent className="max-h-[calc(100dvh-2rem)] grid-rows-[auto_minmax(0,1fr)] sm:max-w-md">
        <DialogHeader>
          <DialogTitle>Devices</DialogTitle>
        </DialogHeader>
        {open && <DeviceList />}
      </DialogContent>
    </Dialog>
  )
}

function DeviceList() {
  const { data, isPending } = $api.useQuery(
    "get",
    "/api/auth/devices",
    undefined,
    { staleTime: 0 }
  )
  if (isPending) return <Skeleton className="h-32 w-full" />
  if (!data)
    return (
      <p className="text-xs text-muted-foreground">
        The devices couldn&apos;t be loaded.
      </p>
    )
  const signedOut = data.filter((d) => !d.signedIn)
  return (
    <div className="-mx-1 overflow-y-auto px-1">
      <ul className="divide-y">
        {data
          .filter((d) => d.signedIn)
          .map((d) => (
            <DeviceRow key={d.id} device={d} />
          ))}
      </ul>
      {signedOut.length > 0 && (
        <>
          <h3 className="mt-3 mb-1 text-xs font-medium text-muted-foreground">
            Signed out
          </h3>
          <ul className="divide-y">
            {signedOut.map((d) => (
              <DeviceRow key={d.id} device={d} />
            ))}
          </ul>
        </>
      )}
    </div>
  )
}

function DeviceRow({ device: d }: { device: Device }) {
  const tv = useTv()
  const queryClient = useQueryClient()
  const canSignOut = d.signedIn && !d.current
  const signOut = useMutation({
    mutationFn: () =>
      unwrap(
        fetchClient.DELETE("/api/auth/devices/{id}", {
          params: { path: { id: d.id } },
        })
      ),
    onSettled: () =>
      queryClient.invalidateQueries(
        $api.queryOptions("get", "/api/auth/devices")
      ),
    onError: (error) => toast.error(error.message),
  })
  return (
    <li
      // The D-pad scrolls the list by landing on its rows.
      tabIndex={tv && !canSignOut ? 0 : undefined}
      className="flex items-center gap-2.5 py-1.5 text-xs outline-none focus-visible:ring-2 focus-visible:ring-ring focus-visible:ring-inset"
    >
      <DeviceIcon
        kind={d.kind}
        className="size-4 shrink-0 text-muted-foreground"
      />
      <div className="min-w-0 flex-1">
        <div className="flex items-center gap-1.5">
          <span className="truncate font-medium">
            {d.name ?? "Unknown device"}
          </span>
          {d.current && <Badge variant="outline">This device</Badge>}
        </div>
        <div className="text-muted-foreground">
          {[d.address, d.current ? null : formatRelative(d.lastUsedAt)]
            .filter(Boolean)
            .join(" · ")}
        </div>
        {d.userAgent && (
          <div className="text-[0.625rem] break-words text-muted-foreground">
            {d.userAgent}
          </div>
        )}
      </div>
      {canSignOut && (
        <Button
          variant="outline"
          disabled={signOut.isPending}
          onClick={() => signOut.mutate()}
        >
          {signOut.isPending && <Spinner data-icon="inline-start" />}
          Sign out
        </Button>
      )}
    </li>
  )
}
