import { useState, type ReactNode } from "react"
import { toast } from "sonner"
import { $api, ApiError, type Schemas, type UserAccount } from "@/api/client"
import { UserDialog } from "@/components/admin/users-panel"
import { Badge } from "@/components/ui/badge"
import { Button } from "@/components/ui/button"
import { FieldError } from "@/components/ui/field"
import { Input } from "@/components/ui/input"
import {
  Select,
  SelectContent,
  SelectItem,
  SelectSeparator,
  SelectTrigger,
  SelectValue,
} from "@/components/ui/select"
import { Spinner } from "@/components/ui/spinner"
import {
  Table,
  TableBody,
  TableCell,
  TableHead,
  TableHeader,
  TableRow,
} from "@/components/ui/table"
import { formatRelative, plural } from "@/lib/format"

export type ConnectResult = Schemas["ImportConnectResponse"]
export type SourceUser = Schemas["ImportSourceUser"]
export type Mapping = Schemas["ImportUserMapping"]

export const importStatusQuery = () => $api.queryOptions("get", "/api/import")

const SKIP = "skip"
const NEW = "new"

const KIND: Record<NonNullable<SourceUser["kind"]>, string> = {
  Owner: "Owner",
  Home: "Plex Home",
  Friend: "Friend",
}

/**
 * The step after connecting, for any server: who's there, who becomes whom here (preselected by equal name, a new
 * account, or Skip), a PIN where Plex wants one, then Preview. `children` sits above the Preview button (Plex's
 * rating option).
 */
export function PeopleStep({
  server,
  onPreview,
  pending,
  error,
  children,
}: {
  server: ConnectResult
  onPreview: (users: Mapping[]) => void
  pending: boolean
  error: unknown
  children?: ReactNode
}) {
  const users = $api.useQuery("get", "/api/users")
  const ours = users.data ?? []
  // Only explicit choices are kept; the rest follows the names (also once our users have loaded).
  const [chosen, setChosen] = useState<Record<string, string>>({})
  const [pins, setPins] = useState<Record<string, string>>({})
  const [creatingFor, setCreatingFor] = useState<SourceUser | null>(null)

  // Our users first: the preselection by name would otherwise show Skip and then change under the admin.
  if (users.isPending) return <Spinner />

  const target = (u: SourceUser) =>
    u.unavailable
      ? SKIP
      : (chosen[u.id] ??
        ours.find((o) => sameName(o.username, u.name))?.id ??
        ours.find((o) => sameName(o.displayName, u.name))?.id ??
        SKIP)
  const mappings: Mapping[] = server.users
    .filter((u) => target(u) !== SKIP)
    .map((u) => ({
      sourceUserId: u.id,
      targetUserId: target(u),
      pin: u.needsPin ? pins[u.id]?.trim() || null : null,
    }))
  const plex = server.product === "Plex"
  const anyPin = server.users.some((u) => u.needsPin)
  const apiError = error instanceof ApiError ? error : null

  return (
    <div className="flex flex-col gap-2" data-testid="import-users">
      <p className="text-xs" data-testid="import-connect">
        <span className="font-medium">{server.serverName}</span>
        <span className="text-muted-foreground">
          {" "}
          · {server.product} {server.version} ·{" "}
          {plex
            ? plural(server.users.length, "person", "people")
            : plural(server.users.length, "user")}{" "}
          · {server.libraries.map((l) => l.name).join(", ") || "no libraries"}
        </span>
      </p>
      <div className="max-w-xl rounded-md border">
        <Table>
          <TableHeader>
            <TableRow>
              <TableHead>{server.product} user</TableHead>
              {!plex && <TableHead>Last active</TableHead>}
              {anyPin && <TableHead className="w-20">PIN</TableHead>}
              <TableHead className="w-52">Imports into</TableHead>
            </TableRow>
          </TableHeader>
          <TableBody>
            {server.users.map((u) => (
              <TableRow key={u.id}>
                <TableCell className="font-medium">
                  {u.name}
                  {u.kind ? (
                    <Badge variant="secondary" className="ml-1.5">
                      {KIND[u.kind]}
                    </Badge>
                  ) : (
                    u.isAdmin && (
                      <Badge variant="secondary" className="ml-1.5">
                        Admin
                      </Badge>
                    )
                  )}
                  {u.unavailable && (
                    <div className="text-[0.6875rem] font-normal whitespace-normal text-muted-foreground">
                      {u.unavailable}
                    </div>
                  )}
                </TableCell>
                {!plex && (
                  <TableCell className="text-muted-foreground">
                    {u.lastActivity ? formatRelative(u.lastActivity) : "Never"}
                  </TableCell>
                )}
                {anyPin && (
                  <TableCell className="py-0.5">
                    {u.needsPin && (
                      <Input
                        type="password"
                        inputMode="numeric"
                        autoComplete="off"
                        maxLength={4}
                        value={pins[u.id] ?? ""}
                        onChange={(e) =>
                          setPins((p) => ({ ...p, [u.id]: e.target.value }))
                        }
                        aria-label={`${u.name}'s PIN`}
                        className="h-6 w-16 font-mono text-xs"
                      />
                    )}
                  </TableCell>
                )}
                <TableCell className="py-0.5">
                  <TargetSelect
                    source={u}
                    users={ours}
                    value={target(u)}
                    disabled={!!u.unavailable}
                    onChange={(value) => {
                      if (value === NEW) setCreatingFor(u)
                      else setChosen((m) => ({ ...m, [u.id]: value }))
                    }}
                  />
                </TableCell>
              </TableRow>
            ))}
          </TableBody>
        </Table>
      </div>
      {children}
      {apiError && (
        <FieldError>
          {apiError.problem?.errors
            ? Object.values(apiError.problem.errors).flat().join(" ")
            : apiError.message}
        </FieldError>
      )}
      <div>
        <Button
          size="sm"
          disabled={!mappings.length || pending}
          onClick={() => onPreview(mappings)}
        >
          {pending && <Spinner data-icon="inline-start" />}
          Preview
        </Button>
        <span className="ml-2 text-xs text-muted-foreground">
          Shows what would change; nothing is written yet.
        </span>
      </div>

      <UserDialog
        open={!!creatingFor}
        onOpenChange={(open) => !open && setCreatingFor(null)}
        initialName={creatingFor?.name}
        onSaved={(user: UserAccount) => {
          if (creatingFor)
            setChosen((m) => ({ ...m, [creatingFor.id]: user.id }))
          setCreatingFor(null)
          toast.success(`Added ${user.displayName}`)
        }}
      />
    </div>
  )
}

function TargetSelect({
  source,
  users,
  value,
  disabled,
  onChange,
}: {
  source: SourceUser
  users: UserAccount[]
  value: string
  disabled?: boolean
  onChange: (value: string) => void
}) {
  const items = [
    ...users.map((u) => ({ value: u.id, label: u.displayName })),
    { value: NEW, label: "New account…" },
    { value: SKIP, label: "Skip" },
  ]
  return (
    <Select
      items={items}
      value={value}
      disabled={disabled}
      onValueChange={(v) => v && onChange(v)}
    >
      <SelectTrigger
        size="sm"
        className="w-full"
        aria-label={`Import ${source.name} into`}
      >
        <SelectValue />
      </SelectTrigger>
      <SelectContent>
        {users.map((u) => (
          <SelectItem key={u.id} value={u.id}>
            {u.displayName}
          </SelectItem>
        ))}
        <SelectSeparator />
        <SelectItem value={NEW}>New account…</SelectItem>
        <SelectItem value={SKIP}>Skip</SelectItem>
      </SelectContent>
    </Select>
  )
}

/** Names compared the way people read them: ignoring case and the spaces around. */
function sameName(a: string, b: string) {
  return a.trim().toLowerCase() === b.trim().toLowerCase()
}
