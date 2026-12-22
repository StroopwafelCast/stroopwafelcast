import { useMutation, useQueryClient } from "@tanstack/react-query"
import { toast } from "sonner"
import { $api, fetchClient, unwrap, type Schemas } from "@/api/client"
import { DeviceIcon } from "@/components/auth/device-icon"
import { Badge } from "@/components/ui/badge"
import { Button } from "@/components/ui/button"
import { Skeleton } from "@/components/ui/skeleton"
import { Spinner } from "@/components/ui/spinner"
import {
  Table,
  TableBody,
  TableCell,
  TableHead,
  TableHeader,
  TableRow,
} from "@/components/ui/table"
import { formatRelative } from "@/lib/format"
import { useTv } from "@/lib/tv/tv-mode"

type Device = Schemas["DeviceResponse"]

/** Where this person is signed in, and where they were (docs/devices.md). */
export function Devices() {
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
    <div className="rounded-md border">
      <Table className="table-fixed">
        <TableHeader>
          <TableRow>
            <TableHead>Device</TableHead>
            <TableHead className="w-32 max-sm:hidden">Address</TableHead>
            <TableHead className="w-28 max-sm:hidden">Last used</TableHead>
            <TableHead className="w-20" />
          </TableRow>
        </TableHeader>
        <TableBody>
          {data
            .filter((d) => d.signedIn)
            .map((d) => (
              <DeviceRow key={d.id} device={d} />
            ))}
          {signedOut.length > 0 && (
            <TableRow className="hover:bg-transparent">
              {/* Not across all columns: that brings a phone's hidden ones back. */}
              <TableHead className="text-muted-foreground">
                Signed out
              </TableHead>
            </TableRow>
          )}
          {signedOut.map((d) => (
            <DeviceRow key={d.id} device={d} />
          ))}
        </TableBody>
      </Table>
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
  const used = d.current ? "now" : formatRelative(d.lastUsedAt)
  return (
    <TableRow
      // The D-pad scrolls the list by landing on its rows.
      tabIndex={tv && !canSignOut ? 0 : undefined}
      className="outline-none focus-visible:ring-2 focus-visible:ring-ring focus-visible:ring-inset"
    >
      <TableCell>
        <div className="flex items-center gap-2">
          <DeviceIcon
            kind={d.kind}
            className="size-4 shrink-0 text-muted-foreground"
          />
          <div className="min-w-0 flex-1">
            <div className="flex items-center gap-1.5">
              <span className="truncate">{d.name ?? "Unknown device"}</span>
              {d.current && <Badge variant="outline">This device</Badge>}
            </div>
            {/* A phone has no room for these columns. */}
            <div className="whitespace-normal text-muted-foreground sm:hidden">
              {[d.address, used].filter(Boolean).join(" · ")}
            </div>
            <div
              title={d.userAgent}
              className="text-[0.625rem] break-words text-muted-foreground max-sm:whitespace-normal sm:truncate"
            >
              {d.userAgent}
            </div>
          </div>
        </div>
      </TableCell>
      <TableCell className="break-all whitespace-normal text-muted-foreground max-sm:hidden">
        {d.address}
      </TableCell>
      <TableCell className="text-muted-foreground max-sm:hidden">
        {used}
      </TableCell>
      <TableCell className="text-right">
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
      </TableCell>
    </TableRow>
  )
}
