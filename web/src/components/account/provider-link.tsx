import { useId, useState } from "react"
import { useMutation, useQueryClient } from "@tanstack/react-query"
import { toast } from "sonner"
import { $api, ApiError, fetchClient, unwrap, type Schemas } from "@/api/client"
import { Button } from "@/components/ui/button"
import {
  Field,
  FieldError,
  FieldGroup,
  FieldLabel,
} from "@/components/ui/field"
import { Input } from "@/components/ui/input"
import { Spinner } from "@/components/ui/spinner"

export const myProviderQuery = () =>
  $api.queryOptions("get", "/api/auth/me/provider", undefined, { staleTime: 0 })

/** One's own link to the sign-in provider (docs/sign-in-provider.md), under the password. */
export function ProviderLink({
  mine,
  title,
}: {
  mine: Schemas["MyProviderResponse"]
  title?: string
}) {
  const id = useId()
  const queryClient = useQueryClient()
  const [linking, setLinking] = useState(false)
  const [password, setPassword] = useState("")
  const link = useMutation({
    mutationFn: () =>
      unwrap(
        fetchClient.POST("/api/auth/me/provider", {
          body: {
            password,
            redirect: window.location.pathname + window.location.search,
          },
        })
      ),
    onSuccess: ({ url }) => window.location.assign(url),
  })
  const unlink = useMutation({
    mutationFn: () => unwrap(fetchClient.DELETE("/api/auth/me/provider")),
    onSuccess: () => queryClient.invalidateQueries(myProviderQuery()),
    onError: (error) => toast.error(error.message),
  })
  const error =
    link.error &&
    ((link.error instanceof ApiError && link.error.fieldError("password")) ||
      link.error.message)

  if (!mine.provider) return null
  if (linking)
    return (
      <form
        onSubmit={(e) => {
          e.preventDefault()
          link.mutate()
        }}
      >
        <FieldGroup className="gap-4">
          <Field data-invalid={!!error || undefined}>
            <FieldLabel htmlFor={id}>Your password</FieldLabel>
            <Input
              id={id}
              type="password"
              autoComplete="current-password"
              autoFocus
              value={password}
              onChange={(e) => setPassword(e.target.value)}
              required
            />
            {error && <FieldError>{error}</FieldError>}
          </Field>
          <div className="flex justify-end gap-2">
            <Button
              type="button"
              variant="ghost"
              onClick={() => setLinking(false)}
            >
              Cancel
            </Button>
            <Button type="submit" disabled={link.isPending || link.isSuccess}>
              {(link.isPending || link.isSuccess) && (
                <Spinner data-icon="inline-start" />
              )}
              Go to {mine.provider}
            </Button>
          </div>
        </FieldGroup>
      </form>
    )
  return (
    <div className="flex items-center justify-between gap-3">
      <div className="min-w-0 text-xs" data-testid="provider-link">
        <p className="font-medium">{title ?? mine.provider}</p>
        <p className="truncate text-muted-foreground">
          {mine.linkedAs ? `Linked as ${mine.linkedAs}` : "Not linked"}
        </p>
      </div>
      {!mine.linkedAs ? (
        <Button variant="outline" onClick={() => setLinking(true)}>
          Link…
        </Button>
      ) : (
        mine.hasPassword && (
          <Button
            variant="outline"
            disabled={unlink.isPending}
            onClick={() => unlink.mutate()}
          >
            {unlink.isPending && <Spinner data-icon="inline-start" />}
            Unlink
          </Button>
        )
      )}
    </div>
  )
}
