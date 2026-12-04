import { useId } from "react"
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query"
import { toast } from "sonner"
import { $api, fetchClient, unwrap } from "@/api/client"
import type { components } from "@/api/schema"
import { Button } from "@/components/ui/button"
import {
  Field,
  FieldContent,
  FieldDescription,
  FieldLabel,
  FieldLegend,
  FieldSet,
} from "@/components/ui/field"
import { RadioGroup, RadioGroupItem } from "@/components/ui/radio-group"
import { Skeleton } from "@/components/ui/skeleton"
import {
  Table,
  TableBody,
  TableCell,
  TableHead,
  TableHeader,
  TableRow,
} from "@/components/ui/table"
import { formatRelative, formatTimeOfDay } from "@/lib/format"

type Settings = components["schemas"]["SignInSettings"]

/**
 * Administration → Sign-in (docs/sign-in-security.md): where codes and administrators' passwords are allowed (saved
 * as they're picked), this device as the server sees it, paused accounts and the last failed sign-ins.
 */
export function SignInPanel() {
  const queryClient = useQueryClient()
  const options = $api.queryOptions("get", "/api/admin/sign-in")
  const data = useQuery({ ...options, refetchInterval: 10_000 })
  const save = useMutation({
    mutationFn: (settings: Settings) =>
      unwrap(fetchClient.PUT("/api/admin/sign-in", { body: settings })),
    onSuccess: () => void queryClient.invalidateQueries(options),
    onError: (error) => toast.error(error.message),
  })
  const unpause = useMutation({
    mutationFn: (key: string) =>
      unwrap(fetchClient.POST("/api/admin/sign-in/unpause", { body: { key } })),
    onSettled: () => void queryClient.invalidateQueries(options),
    onError: (error) => toast.error(error.message),
  })

  if (data.isPending)
    return (
      <div className="flex flex-col gap-3 p-4">
        <Skeleton className="h-4 w-64" />
        <Skeleton className="h-24 w-full max-w-xl" />
      </div>
    )
  if (!data.data)
    return (
      <p className="p-4 text-xs text-muted-foreground">
        The sign-in settings couldn&apos;t be loaded.
      </p>
    )

  const { you, paused, failures } = data.data
  const settings = save.isPending ? save.variables : data.data.settings
  return (
    <div className="flex flex-col gap-6 p-4">
      <p className="text-xs" data-testid="sign-in-this-device">
        <span className="text-muted-foreground">This device: </span>
        {you.address} · {you.atHome ? "Your network" : "Outside your network"}
      </p>

      <div className="grid max-w-3xl gap-6 md:grid-cols-2">
        <Choice
          legend="Sign in with a code"
          value={settings.codesFromAnywhere}
          disabled={save.isPending}
          onChange={(codesFromAnywhere) =>
            save.mutate({ ...settings, codesFromAnywhere })
          }
          home="Devices on your network get a code. Elsewhere they sign in with a password."
          anywhere="Any device can ask for a code. A phone approving one from another network sees it marked."
        />
        <Choice
          legend="Administrators"
          value={settings.adminsFromAnywhere}
          disabled={save.isPending}
          onChange={(adminsFromAnywhere) =>
            save.mutate({ ...settings, adminsFromAnywhere })
          }
          home="Administrators sign in with a password only on your network. A session started there keeps working away."
          anywhere="Administrators sign in with a password from anywhere."
        />
      </div>

      {paused.length > 0 && (
        <section className="flex max-w-4xl flex-col gap-2">
          <h3 className="text-xs font-medium">Paused accounts</h3>
          <div className="rounded-md border">
            <Table>
              <TableHeader>
                <TableRow>
                  <TableHead>Name</TableHead>
                  <TableHead>Paused until</TableHead>
                  <TableHead className="w-24" />
                </TableRow>
              </TableHeader>
              <TableBody>
                {paused.map((p) => (
                  <TableRow key={p.key}>
                    <TableCell className="font-medium">{p.username}</TableCell>
                    <TableCell className="text-muted-foreground">
                      {formatTimeOfDay(p.until)}
                    </TableCell>
                    <TableCell className="py-0.5 text-right">
                      <Button
                        variant="outline"
                        size="sm"
                        disabled={unpause.isPending}
                        onClick={() => unpause.mutate(p.key)}
                      >
                        Unpause
                      </Button>
                    </TableCell>
                  </TableRow>
                ))}
              </TableBody>
            </Table>
          </div>
        </section>
      )}

      <section className="flex max-w-4xl flex-col gap-2">
        <h3 className="text-xs font-medium">Failed sign-ins</h3>
        {failures.length === 0 ? (
          <p className="text-xs text-muted-foreground">None since the start.</p>
        ) : (
          <div className="rounded-md border">
            <Table>
              <TableHeader>
                <TableRow>
                  <TableHead>When</TableHead>
                  <TableHead>Name</TableHead>
                  <TableHead>Address</TableHead>
                  <TableHead>Where</TableHead>
                  <TableHead>With</TableHead>
                </TableRow>
              </TableHeader>
              <TableBody>
                {failures.map((f, i) => (
                  <TableRow key={`${f.at}-${i}`}>
                    <TableCell
                      className="text-muted-foreground"
                      title={new Date(f.at).toLocaleString()}
                    >
                      {formatRelative(f.at)}
                    </TableCell>
                    <TableCell className="font-medium">{f.username}</TableCell>
                    <TableCell className="font-mono text-muted-foreground">
                      {f.address}
                    </TableCell>
                    <TableCell className="text-muted-foreground">
                      {f.atHome ? "Your network" : "Outside"}
                      {f.paused && " · paused"}
                    </TableCell>
                    <TableCell className="text-muted-foreground">
                      {f.via === "MusicApp" ? "Music app" : "Password"}
                    </TableCell>
                  </TableRow>
                ))}
              </TableBody>
            </Table>
          </div>
        )}
      </section>
    </div>
  )
}

/** Two choices, at home only or from anywhere, each with a line under it (the user's ask). */
function Choice({
  legend,
  value,
  disabled,
  onChange,
  home,
  anywhere,
}: {
  legend: string
  value: boolean
  disabled: boolean
  onChange: (fromAnywhere: boolean) => void
  home: string
  anywhere: string
}) {
  const id = useId()
  return (
    <FieldSet>
      <FieldLegend variant="label">{legend}</FieldLegend>
      <RadioGroup
        value={value ? "anywhere" : "home"}
        disabled={disabled}
        onValueChange={(picked) => onChange(picked === "anywhere")}
      >
        <Field orientation="horizontal">
          <RadioGroupItem value="home" id={`${id}-home`} />
          <FieldContent>
            <FieldLabel htmlFor={`${id}-home`} className="font-normal">
              At home only
            </FieldLabel>
            <FieldDescription>{home}</FieldDescription>
          </FieldContent>
        </Field>
        <Field orientation="horizontal">
          <RadioGroupItem value="anywhere" id={`${id}-anywhere`} />
          <FieldContent>
            <FieldLabel htmlFor={`${id}-anywhere`} className="font-normal">
              From anywhere
            </FieldLabel>
            <FieldDescription>{anywhere}</FieldDescription>
          </FieldContent>
        </Field>
      </RadioGroup>
    </FieldSet>
  )
}
