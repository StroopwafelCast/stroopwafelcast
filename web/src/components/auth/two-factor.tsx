import { useId, useMemo, useState } from "react"
import { useMutation } from "@tanstack/react-query"
import { toast } from "sonner"
import { ApiError, fetchClient, unwrap } from "@/api/client"
import { Button, buttonVariants } from "@/components/ui/button"
import {
  Field,
  FieldError,
  FieldGroup,
  FieldLabel,
} from "@/components/ui/field"
import { Input } from "@/components/ui/input"
import { Spinner } from "@/components/ui/spinner"
import { copyText } from "@/lib/copy-text"
import { qrPath } from "@/lib/sign-in-code"
import { cleanCode } from "@/lib/two-factor"

const messageOf = (error: Error | null, field: string) =>
  error &&
  ((error instanceof ApiError && error.fieldError(field)) || error.message)

/** Asks the password again before a change to two-factor authentication. */
export function PasswordStep({
  action,
  destructive,
  onSubmit,
  onCancel,
}: {
  action: string
  destructive?: boolean
  onSubmit: (password: string) => Promise<unknown>
  onCancel?: () => void
}) {
  const id = useId()
  const [password, setPassword] = useState("")
  const submit = useMutation({ mutationFn: () => onSubmit(password) })
  const error = messageOf(submit.error, "password")
  return (
    <form
      onSubmit={(e) => {
        e.preventDefault()
        submit.mutate()
      }}
    >
      <FieldGroup className="gap-3">
        <Field data-invalid={!!error || undefined}>
          <FieldLabel htmlFor={id}>Your password</FieldLabel>
          <Input
            id={id}
            type="password"
            autoComplete="current-password"
            enterKeyHint="go"
            autoFocus
            value={password}
            onChange={(e) => setPassword(e.target.value)}
            required
          />
          {error && <FieldError>{error}</FieldError>}
        </Field>
        <div className="flex justify-end gap-2">
          {onCancel && (
            <Button type="button" variant="ghost" onClick={onCancel}>
              Cancel
            </Button>
          )}
          <Button
            type="submit"
            variant={destructive ? "destructive" : "default"}
            disabled={submit.isPending}
          >
            {submit.isPending && <Spinner data-icon="inline-start" />}
            {action}
          </Button>
        </div>
      </FieldGroup>
    </form>
  )
}

/** Setting it up (or moving it to another phone): the password, the QR code with a first code, the recovery codes. */
export function TwoFactorSetup({
  onTurnedOn,
  onDone,
  onCancel,
}: {
  onTurnedOn?: () => void
  onDone: () => void
  onCancel?: () => void
}) {
  const [secret, setSecret] = useState<{
    password: string
    secret: string
    uri: string
  } | null>(null)
  const [codes, setCodes] = useState<string[] | null>(null)

  if (codes) return <RecoveryCodes codes={codes} onDone={onDone} />
  if (!secret)
    return (
      <PasswordStep
        action="Continue"
        onCancel={onCancel}
        onSubmit={async (password) => {
          const made = await unwrap(
            fetchClient.POST("/api/auth/me/two-factor/secret", {
              body: { password },
            })
          )
          setSecret({ password, ...made })
        }}
      />
    )
  return (
    <ScanStep
      {...secret}
      onCancel={onCancel}
      onCodes={(codes) => {
        setCodes(codes)
        onTurnedOn?.()
      }}
    />
  )
}

function ScanStep({
  password,
  secret,
  uri,
  onCodes,
  onCancel,
}: {
  password: string
  secret: string
  uri: string
  onCodes: (codes: string[]) => void
  onCancel?: () => void
}) {
  const id = useId()
  const qr = useMemo(() => qrPath(uri), [uri])
  const [code, setCode] = useState("")
  const turnOn = useMutation({
    mutationFn: () =>
      unwrap(
        fetchClient.POST("/api/auth/me/two-factor", {
          body: { password, secret, code },
        })
      ),
    onSuccess: (data) => onCodes(data.codes),
  })
  const error = messageOf(turnOn.error, "code")
  return (
    <form
      onSubmit={(e) => {
        e.preventDefault()
        turnOn.mutate()
      }}
    >
      <FieldGroup className="gap-3">
        <p className="text-xs text-muted-foreground">
          Scan this with an authenticator app, then enter the code it shows.
        </p>
        <div className="flex flex-col items-center gap-2">
          <svg
            data-testid="two-factor-qr"
            role="img"
            aria-label="QR code for an authenticator app"
            viewBox={`0 0 ${qr.size} ${qr.size}`}
            shapeRendering="crispEdges"
            className="size-44 rounded-md bg-white text-black"
          >
            <path d={qr.path} fill="currentColor" />
          </svg>
          {/* A phone can't scan its own screen. */}
          <a
            href={uri}
            className={buttonVariants({
              variant: "outline",
              className: "pointer-fine:hidden tv:hidden",
            })}
          >
            Open in an authenticator app
          </a>
          <button
            type="button"
            title="Copy"
            data-testid="two-factor-secret"
            onClick={() =>
              void copyText(secret).then((ok) => ok && toast.success("Copied"))
            }
            className="cursor-pointer rounded-md px-2 py-1 text-center font-mono text-[0.6875rem] break-all text-muted-foreground select-all hover:bg-muted/50"
          >
            {secret.match(/.{1,4}/g)?.join(" ")}
          </button>
        </div>
        <Field data-invalid={!!error || undefined}>
          <FieldLabel htmlFor={id}>Code</FieldLabel>
          <Input
            id={id}
            inputMode="numeric"
            autoComplete="one-time-code"
            enterKeyHint="go"
            autoFocus
            className="font-mono"
            value={code}
            onChange={(e) => setCode(cleanCode(e.target.value, false))}
            required
          />
          {error && <FieldError>{error}</FieldError>}
        </Field>
        <div className="flex justify-end gap-2">
          {onCancel && (
            <Button type="button" variant="ghost" onClick={onCancel}>
              Cancel
            </Button>
          )}
          <Button
            type="submit"
            disabled={turnOn.isPending || code.length !== 6}
          >
            {turnOn.isPending && <Spinner data-icon="inline-start" />}
            Turn on
          </Button>
        </div>
      </FieldGroup>
    </form>
  )
}

/** The recovery codes, the only time they show. */
export function RecoveryCodes({
  codes,
  onDone,
}: {
  codes: string[]
  onDone: () => void
}) {
  return (
    <div className="flex flex-col gap-3">
      <p className="text-xs text-muted-foreground">
        Save these recovery codes. Each one signs you in once without your
        phone. They are not shown again.
      </p>
      <ul
        data-testid="recovery-codes"
        className="grid grid-cols-2 gap-x-4 gap-y-1 rounded-md border p-3 text-center font-mono text-xs select-text"
      >
        {codes.map((code) => (
          <li key={code}>{code}</li>
        ))}
      </ul>
      <div className="flex justify-end gap-2">
        <Button
          type="button"
          variant="outline"
          onClick={() =>
            void copyText(codes.join("\n")).then((ok) =>
              ok ? toast.success("Copied") : toast.error("Couldn't copy")
            )
          }
        >
          Copy
        </Button>
        <Button type="button" onClick={onDone}>
          Done
        </Button>
      </div>
    </div>
  )
}
