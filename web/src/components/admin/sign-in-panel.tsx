import { useId } from "react"
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query"
import { useRouter } from "@tanstack/react-router"
import { toast } from "sonner"
import { $api, fetchClient, unwrap } from "@/api/client"
import type { components } from "@/api/schema"
import { meQuery } from "@/api/session"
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

export const signInQuery = () =>
  $api.queryOptions("get", "/api/admin/sign-in", undefined, {
    refetchInterval: 10_000,
  })

/**
 * Two of the tabs in Administration → Users (docs/sign-in-security.md). Security: who must have two-factor authentication, where codes and
 * administrators' passwords are allowed (saved as they're picked), this device as the server sees it. Failed: paused accounts and the last failed sign-ins.
 */
export function SignInPanel({ view }: { view: "settings" | "failed" }) {
  const queryClient = useQueryClient()
  const router = useRouter()
  const options = signInQuery()
  const data = useQuery(options)
  const save = useMutation({
    mutationFn: (settings: Settings) =>
      unwrap(fetchClient.PUT("/api/admin/sign-in", { body: settings })),
    onSuccess: async () => {
      void queryClient.invalidateQueries(options)
      // Whoever requires it without having it goes to set it up now.
      await queryClient.invalidateQueries({ queryKey: meQuery.queryKey })
      void router.invalidate()
    },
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
  if (view === "settings")
    return (
      <div className="flex flex-col gap-6 p-4">
        <p className="text-xs" data-testid="sign-in-this-device">
          <span className="text-muted-foreground">This device: </span>
          {you.address} · {you.atHome ? "Your network" : "Outside your network"}
        </p>

        <div className="grid max-w-3xl gap-6 md:grid-cols-2">
          <Choice
            legend="Two-factor authentication"
            value={settings.twoFactor ?? "NotRequired"}
            disabled={save.isPending}
            onChange={(twoFactor) => save.mutate({ ...settings, twoFactor })}
            options={[
              {
                value: "NotRequired",
                label: "Not required",
                about: "Everyone chooses for themselves.",
              },
              {
                value: "Administrators",
                label: "Administrators only",
                about: "Administrators without it set it up before they go on.",
              },
              {
                value: "Everyone",
                label: "All users",
                about: "Everyone without it sets it up before they go on.",
              },
            ]}
          />
          <Choice
            legend="Administrators"
            value={
              !settings.adminsFromAnywhere
                ? "home"
                : settings.adminsNeedTwoFactor
                  ? "two-factor"
                  : "anywhere"
            }
            disabled={save.isPending}
            onChange={(where) =>
              save.mutate({
                ...settings,
                adminsFromAnywhere: where !== "home",
                adminsNeedTwoFactor: where === "two-factor",
              })
            }
            options={[
              {
                value: "home",
                label: "At home only",
                about:
                  "Administrators sign in with a password only on your network. A session started there keeps working away.",
              },
              {
                value: "two-factor",
                label: "From anywhere with two-factor authentication",
                about:
                  "Away from your network, administrators without it can't sign in.",
              },
              {
                value: "anywhere",
                label: "From anywhere",
                about: "Administrators sign in with a password from anywhere.",
              },
            ]}
          />
          <Choice
            legend="Sign in with a code"
            value={settings.codesFromAnywhere ? "anywhere" : "home"}
            disabled={save.isPending}
            onChange={(where) =>
              save.mutate({
                ...settings,
                codesFromAnywhere: where === "anywhere",
              })
            }
            options={[
              {
                value: "home",
                label: "At home only",
                about:
                  "Devices on your network get a code. Elsewhere they sign in with a password.",
              },
              {
                value: "anywhere",
                label: "From anywhere",
                about:
                  "Any device can ask for a code. A phone approving one from another network sees it marked.",
              },
            ]}
          />
          <Choice
            legend="Notices of new devices"
            value={settings.notices ?? "Outside"}
            disabled={save.isPending}
            onChange={(notices) => save.mutate({ ...settings, notices })}
            options={[
              {
                value: "Outside",
                label: "Outside your network",
                about:
                  "Administrators see when someone signs in on a new device away from your network.",
              },
              {
                value: "Always",
                label: "Always",
                about: "Also for new devices on your network.",
              },
              {
                value: "Never",
                label: "Never",
                about: "Nobody gets a notice.",
              },
            ]}
          />
        </div>
      </div>
    )
  return (
    <div className="flex flex-col gap-6 p-4">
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
        {paused.length > 0 && (
          <h3 className="text-xs font-medium">Failed sign-ins</h3>
        )}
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
                      {f.via === "MusicApp"
                        ? "Music app"
                        : f.via === "Code"
                          ? "Two-factor code"
                          : "Password"}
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

/** One setting: each choice with a line under it (the user's ask). */
function Choice<T extends string>({
  legend,
  value,
  disabled,
  onChange,
  options,
}: {
  legend: string
  value: T
  disabled: boolean
  onChange: (value: T) => void
  options: { value: T; label: string; about: string }[]
}) {
  const id = useId()
  return (
    <FieldSet>
      <FieldLegend variant="label">{legend}</FieldLegend>
      <RadioGroup
        value={value}
        disabled={disabled}
        onValueChange={(picked) => onChange(picked as T)}
      >
        {options.map((o) => (
          <Field key={o.value} orientation="horizontal">
            <RadioGroupItem value={o.value} id={`${id}-${o.value}`} />
            <FieldContent>
              <FieldLabel htmlFor={`${id}-${o.value}`} className="font-normal">
                {o.label}
              </FieldLabel>
              <FieldDescription>{o.about}</FieldDescription>
            </FieldContent>
          </Field>
        ))}
      </RadioGroup>
    </FieldSet>
  )
}
