import { useState } from "react"
import { useMutation, useQuery } from "@tanstack/react-query"
import { createFileRoute, useNavigate } from "@tanstack/react-router"
import { ApiError, fetchClient, unwrap } from "@/api/client"
import { Button } from "@/components/ui/button"
import { Card, CardContent, CardHeader, CardTitle } from "@/components/ui/card"
import {
  Field,
  FieldError,
  FieldGroup,
  FieldLabel,
} from "@/components/ui/field"
import { Input } from "@/components/ui/input"
import { Spinner } from "@/components/ui/spinner"
import { OpenInApp } from "@/components/auth/code-sign-in"
import { formatCode, normalizeCode } from "@/lib/sign-in-code"
import { useMe } from "@/lib/use-me"

export const Route = createFileRoute("/_app/link")({
  validateSearch: (search: Record<string, unknown>): { code?: string } => ({
    code: typeof search.code === "string" ? search.code : undefined,
  }),
  component: LinkPage,
})

const message = (err: unknown) =>
  err instanceof ApiError && err.status === 429
    ? "Too many wrong codes. Wait a few minutes and try again."
    : err instanceof Error
      ? err.message
      : "That didn't work."

/**
 * Signing another device in (a TV, a computer) with its code (docs/sign-in-with-a-code.md): typed here, or from its QR
 * (`?code=`); then the device that asked and its network, and Sign in as … or Deny. A device on another network is marked, since someone
 * else may be showing you their code.
 */
function LinkPage() {
  const search = Route.useSearch()
  const navigate = useNavigate()
  const code = normalizeCode(search.code ?? "")
  const [typed, setTyped] = useState("")
  const [typedError, setTypedError] = useState<string | null>(null)

  const choose = (e: React.FormEvent) => {
    e.preventDefault()
    const chosen = normalizeCode(typed)
    if (!chosen) {
      setTypedError("A code has 6 letters and digits.")
      return
    }
    setTypedError(null)
    void navigate({ to: "/link", search: { code: chosen } })
  }

  return (
    <div className="flex max-w-sm flex-col gap-4 p-4">
      <Card>
        <CardHeader>
          <CardTitle>Sign in another device</CardTitle>
        </CardHeader>
        <CardContent>
          {code ? (
            <CodeDetails
              key={code}
              code={code}
              onOther={() => void navigate({ to: "/link", search: {} })}
            />
          ) : (
            <form onSubmit={choose}>
              <FieldGroup className="gap-3">
                <Field>
                  <FieldLabel htmlFor="code">Code</FieldLabel>
                  <Input
                    id="code"
                    autoComplete="off"
                    autoCapitalize="characters"
                    autoCorrect="off"
                    spellCheck={false}
                    autoFocus
                    value={typed}
                    onChange={(e) => setTyped(e.target.value)}
                    className="font-mono tracking-widest uppercase"
                  />
                </Field>
                {typedError && <FieldError>{typedError}</FieldError>}
                <Button type="submit" className="w-full">
                  Continue
                </Button>
              </FieldGroup>
            </form>
          )}
        </CardContent>
      </Card>
    </div>
  )
}

function CodeDetails({ code, onOther }: { code: string; onOther: () => void }) {
  const me = useMe()
  const info = useQuery({
    queryKey: ["sign-in-code", code],
    queryFn: () =>
      unwrap(
        fetchClient.GET("/api/auth/codes/{code}", {
          params: { path: { code } },
        })
      ),
    retry: false,
    staleTime: Infinity,
    gcTime: 0,
  })
  const answer = useMutation({
    mutationFn: (verb: "approve" | "deny") =>
      unwrap(
        verb === "approve"
          ? fetchClient.POST("/api/auth/codes/{code}/approve", {
              params: { path: { code } },
            })
          : fetchClient.POST("/api/auth/codes/{code}/deny", {
              params: { path: { code } },
            })
      ),
  })

  if (info.isPending)
    return (
      <div className="flex h-24 items-center justify-center">
        <Spinner />
      </div>
    )
  if (info.isError)
    return (
      <div className="flex flex-col gap-3">
        <FieldError>{message(info.error)}</FieldError>
        <Button variant="outline" onClick={onOther}>
          Another code
        </Button>
      </div>
    )

  if (answer.isSuccess)
    return (
      <p role="status" data-testid="link-done">
        {answer.variables === "approve" ? "Signed in." : "Denied."}
      </p>
    )

  const device = info.data
  return (
    <div className="flex flex-col gap-3">
      <OpenInApp code={code} />
      <dl className="grid grid-cols-[auto_1fr] gap-x-3 gap-y-1">
        <dt className="text-muted-foreground">Code</dt>
        <dd className="font-mono">{formatCode(device.code)}</dd>
        <dt className="text-muted-foreground">Device</dt>
        <dd data-testid="link-device">{device.device ?? "Unknown"}</dd>
        <dt className="text-muted-foreground">Network</dt>
        <dd
          data-testid="link-network"
          className={device.sameNetwork ? undefined : "text-destructive"}
        >
          {device.sameNetwork
            ? "This network"
            : `Another network · ${device.network}`}
        </dd>
      </dl>
      {answer.isError && <FieldError>{message(answer.error)}</FieldError>}
      <Button
        onClick={() => answer.mutate("approve")}
        disabled={answer.isPending}
        className="w-full"
      >
        {answer.isPending && answer.variables === "approve" && (
          <Spinner data-icon="inline-start" />
        )}
        Sign in as {me.displayName}
      </Button>
      <Button
        variant="outline"
        onClick={() => answer.mutate("deny")}
        disabled={answer.isPending}
        className="w-full"
      >
        Deny
      </Button>
    </div>
  )
}
