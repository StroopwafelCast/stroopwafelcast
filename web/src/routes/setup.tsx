import { useState } from "react"
import { useQuery, useQueryClient } from "@tanstack/react-query"
import { createFileRoute, redirect, useNavigate } from "@tanstack/react-router"
import { toast } from "sonner"
import { $api, ApiError, fetchClient, unwrap } from "@/api/client"
import { setSession, setupStatusQuery } from "@/api/session"
import { AuthLayout } from "@/components/layout/auth-layout"
import { Icon } from "@/components/icon"
import { AddLibraryDialog } from "@/components/library/add-library-dialog"
import { LibraryList } from "@/components/library/library-list"
import { useRemoveLibrary } from "@/components/library/use-remove-library"
import { Button } from "@/components/ui/button"
import {
  Card,
  CardContent,
  CardDescription,
  CardHeader,
  CardTitle,
} from "@/components/ui/card"
import {
  Field,
  FieldDescription,
  FieldError,
  FieldGroup,
  FieldLabel,
} from "@/components/ui/field"
import { Input } from "@/components/ui/input"
import { Skeleton } from "@/components/ui/skeleton"
import { Spinner } from "@/components/ui/spinner"
import { AddIcon } from "@/lib/icons"

export const Route = createFileRoute("/setup")({
  beforeLoad: async ({ context }) => {
    // Always ask the server: another browser may have finished setup.
    const status = await context.queryClient.fetchQuery({
      ...setupStatusQuery,
      staleTime: 0,
    })
    if (status.isSetupComplete) throw redirect({ to: "/" })
  },
  component: SetupPage,
})

function SetupPage() {
  const [step, setStep] = useState<"account" | "library">("account")
  return (
    <AuthLayout>
      {step === "account" ? (
        <AccountStep onDone={() => setStep("library")} />
      ) : (
        <LibraryStep />
      )}
    </AuthLayout>
  )
}

function StepLabel({ n }: { n: number }) {
  return (
    <span className="text-[0.625rem] font-medium tracking-wide text-muted-foreground uppercase">
      Step {n} of 2
    </span>
  )
}

function AccountStep({ onDone }: { onDone: () => void }) {
  const queryClient = useQueryClient()
  // Away from home, setup takes the code the server writes to its log (docs/sign-in-security.md).
  const away = useQuery(setupStatusQuery).data?.atHome === false
  const [setupCode, setSetupCode] = useState("")
  const [username, setUsername] = useState("")
  const [password, setPassword] = useState("")
  const [confirm, setConfirm] = useState("")
  const [error, setError] = useState<ApiError | string | null>(null)
  const [pending, setPending] = useState(false)

  const submit = async (e: React.FormEvent) => {
    e.preventDefault()
    if (password !== confirm) {
      setError("Passwords don't match.")
      return
    }
    setPending(true)
    setError(null)
    try {
      const me = await unwrap(
        fetchClient.POST("/api/setup", {
          body: {
            username,
            password,
            timeZone: Intl.DateTimeFormat().resolvedOptions().timeZone,
            setupCode: away ? setupCode : undefined,
          },
        })
      )
      setSession(queryClient, me)
      onDone()
    } catch (err) {
      setError(err instanceof ApiError ? err : "Setup failed.")
      setPending(false)
    }
  }

  const apiError = error instanceof ApiError ? error : null
  return (
    <Card>
      <CardHeader>
        <StepLabel n={1} />
        <CardTitle>Welcome to StroopwafelCast</CardTitle>
        <CardDescription>
          Create the administrator account for this server.
        </CardDescription>
      </CardHeader>
      <CardContent>
        <form onSubmit={submit}>
          <FieldGroup className="gap-3">
            {away && (
              <Field
                data-invalid={!!apiError?.fieldError("setupCode") || undefined}
              >
                <FieldLabel htmlFor="setup-code">Setup code</FieldLabel>
                <Input
                  id="setup-code"
                  autoComplete="off"
                  autoCapitalize="characters"
                  autoCorrect="off"
                  spellCheck={false}
                  autoFocus
                  value={setupCode}
                  onChange={(e) => setSetupCode(e.target.value)}
                  required
                />
                <FieldDescription>From the server&apos;s log.</FieldDescription>
                <FieldError>{apiError?.fieldError("setupCode")}</FieldError>
              </Field>
            )}
            <Field
              data-invalid={!!apiError?.fieldError("username") || undefined}
            >
              <FieldLabel htmlFor="username">Username</FieldLabel>
              <Input
                id="username"
                autoComplete="username"
                autoCapitalize="none"
                autoCorrect="off"
                spellCheck={false}
                autoFocus={!away}
                value={username}
                onChange={(e) => setUsername(e.target.value)}
                required
              />
              <FieldError>{apiError?.fieldError("username")}</FieldError>
            </Field>
            <Field
              data-invalid={!!apiError?.fieldError("password") || undefined}
            >
              <FieldLabel htmlFor="password">Password</FieldLabel>
              <Input
                id="password"
                type="password"
                autoComplete="new-password"
                value={password}
                onChange={(e) => setPassword(e.target.value)}
                required
              />
              <FieldDescription>At least 12 characters.</FieldDescription>
              <FieldError>{apiError?.fieldError("password")}</FieldError>
            </Field>
            <Field>
              <FieldLabel htmlFor="confirm">Confirm password</FieldLabel>
              <Input
                id="confirm"
                type="password"
                autoComplete="new-password"
                value={confirm}
                onChange={(e) => setConfirm(e.target.value)}
                required
              />
            </Field>
            {typeof error === "string" && <FieldError>{error}</FieldError>}
            {apiError && !apiError.problem?.errors && (
              <FieldError>{apiError.message}</FieldError>
            )}
            <Button
              type="submit"
              size="lg"
              disabled={pending}
              className="w-full"
            >
              {pending && <Spinner data-icon="inline-start" />}
              Create account
            </Button>
          </FieldGroup>
        </form>
      </CardContent>
    </Card>
  )
}

function LibraryStep() {
  const navigate = useNavigate()
  const [adding, setAdding] = useState(false)
  const libraries = $api.useQuery("get", "/api/libraries")
  const remove = useRemoveLibrary()
  const list = libraries.data ?? []
  const finish = () => void navigate({ to: "/" })

  return (
    <Card>
      <CardHeader>
        <StepLabel n={2} />
        <CardTitle>Media libraries</CardTitle>
        <CardDescription>
          Add a library for each kind of content, for example one for movies and
          one for TV shows. You can change this later.
        </CardDescription>
      </CardHeader>
      <CardContent className="flex flex-col gap-3">
        {libraries.isPending ? (
          <Skeleton className="h-12 w-full" />
        ) : (
          list.length > 0 && (
            <LibraryList
              libraries={list}
              removingId={remove.isPending ? remove.variables : undefined}
              onRemove={(l) =>
                remove.mutate(l.id, {
                  onError: () => toast.error(`Couldn't remove ${l.name}`),
                })
              }
            />
          )
        )}
        <Button
          type="button"
          variant="outline"
          className="w-full border-dashed"
          onClick={() => setAdding(true)}
        >
          <Icon icon={AddIcon} data-icon="inline-start" />
          Add library
        </Button>
        <div className="flex justify-end pt-1">
          {list.length === 0 ? (
            <Button type="button" variant="ghost" onClick={finish}>
              Skip for now
            </Button>
          ) : (
            <Button type="button" onClick={finish}>
              Finish
            </Button>
          )}
        </div>
      </CardContent>
      <AddLibraryDialog open={adding} onOpenChange={setAdding} />
    </Card>
  )
}
