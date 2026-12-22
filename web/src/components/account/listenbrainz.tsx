import { useId, useState } from "react"
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query"
import { toast } from "sonner"
import { $api, ApiError, fetchClient, unwrap } from "@/api/client"
import { Icon } from "@/components/icon"
import { Badge } from "@/components/ui/badge"
import { Button } from "@/components/ui/button"
import { Field, FieldError, FieldLabel } from "@/components/ui/field"
import { Input } from "@/components/ui/input"
import { Skeleton } from "@/components/ui/skeleton"
import { Spinner } from "@/components/ui/spinner"
import { CheckIcon } from "@/lib/icons"

/** One's own ListenBrainz account, which gets the songs one plays (docs/listenbrainz.md). */
export function ListenBrainz() {
  const id = useId()
  const queryClient = useQueryClient()
  const options = $api.queryOptions("get", "/api/auth/me/listenbrainz")
  const account = useQuery({ ...options, staleTime: 0 })
  const [token, setToken] = useState("")
  const connect = useMutation({
    mutationFn: () =>
      unwrap(fetchClient.PUT("/api/auth/me/listenbrainz", { body: { token } })),
    onSuccess: (data) => {
      queryClient.setQueryData(options.queryKey, data)
      setToken("")
    },
    onError: (error) => {
      if (!(error instanceof ApiError && error.fieldError("token")))
        toast.error(error.message)
    },
  })
  const disconnect = useMutation({
    mutationFn: () => unwrap(fetchClient.DELETE("/api/auth/me/listenbrainz")),
    onSuccess: () =>
      queryClient.setQueryData(options.queryKey, {
        username: null,
        connected: false,
      }),
    onError: (error) => toast.error(error.message),
  })

  if (account.isPending) return <Skeleton className="h-16 w-full" />
  if (!account.data)
    return (
      <p className="text-xs text-muted-foreground">
        The ListenBrainz account couldn&apos;t be loaded.
      </p>
    )
  const { username, connected } = account.data
  const error =
    connect.error instanceof ApiError
      ? connect.error.fieldError("token")
      : undefined
  const turnOff = (
    <Button
      type="button"
      variant="outline"
      disabled={disconnect.isPending}
      onClick={() => disconnect.mutate()}
    >
      {disconnect.isPending && <Spinner data-icon="inline-start" />}
      Disconnect
    </Button>
  )

  if (connected)
    return (
      <div className="flex flex-col items-start gap-3">
        <p className="flex items-center gap-2 text-xs">
          <Badge
            variant="outline"
            className="border-emerald-500/30 text-emerald-600 dark:text-emerald-400"
          >
            <Icon icon={CheckIcon} />
            Connected
          </Badge>
          <a
            href={`https://listenbrainz.org/user/${encodeURIComponent(username ?? "")}/`}
            target="_blank"
            rel="noreferrer"
            className="break-all underline-offset-2 hover:underline"
          >
            {username}
          </a>
        </p>
        {turnOff}
      </div>
    )
  return (
    <form
      className="flex flex-col gap-3"
      onSubmit={(e) => {
        e.preventDefault()
        connect.mutate()
      }}
    >
      {username && (
        <p className="text-xs text-destructive">
          ListenBrainz no longer accepts the token of {username}.
        </p>
      )}
      <Field data-invalid={!!error || undefined}>
        <div className="flex items-baseline justify-between gap-2">
          <FieldLabel htmlFor={id}>User token</FieldLabel>
          <a
            href="https://listenbrainz.org/settings/"
            target="_blank"
            rel="noreferrer"
            className="text-xs text-muted-foreground underline-offset-2 hover:text-foreground hover:underline"
          >
            Get your token
          </a>
        </div>
        <Input
          id={id}
          type="password"
          value={token}
          onChange={(e) => setToken(e.target.value)}
          autoComplete="off"
          className="font-mono"
          aria-invalid={!!error || undefined}
          required
        />
        <FieldError>{error}</FieldError>
      </Field>
      <div className="flex gap-2">
        <Button type="submit" disabled={!token.trim() || connect.isPending}>
          {connect.isPending && <Spinner data-icon="inline-start" />}
          Connect
        </Button>
        {username && turnOff}
      </div>
    </form>
  )
}
