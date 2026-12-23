import { useId, useState } from "react"
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query"
import { toast } from "sonner"
import { $api, ApiError, fetchClient, unwrap, type Schemas } from "@/api/client"
import { setupStatusQuery } from "@/api/session"
import { CopyButton } from "@/components/copy-text"
import {
  AlertDialog,
  AlertDialogAction,
  AlertDialogCancel,
  AlertDialogContent,
  AlertDialogDescription,
  AlertDialogFooter,
  AlertDialogHeader,
  AlertDialogTitle,
} from "@/components/ui/alert-dialog"
import { Button } from "@/components/ui/button"
import {
  Field,
  FieldError,
  FieldGroup,
  FieldLabel,
} from "@/components/ui/field"
import { Input } from "@/components/ui/input"
import {
  Select,
  SelectContent,
  SelectItem,
  SelectTrigger,
  SelectValue,
} from "@/components/ui/select"
import { Skeleton } from "@/components/ui/skeleton"
import { Spinner } from "@/components/ui/spinner"
import {
  issuerOf,
  partsOf,
  PRESETS,
  presetOf,
  redirectUrl,
} from "@/lib/sign-in-provider"

type Saved = NonNullable<Schemas["ProviderSettings"]["provider"]>
const query = () => $api.queryOptions("get", "/api/admin/sign-in/provider")
const NONE = "none"

/** Administration → Sign-in: the OpenID Connect provider people can sign in through (docs/sign-in-provider.md). */
export function ProviderSettings() {
  const settings = useQuery(query())
  return (
    <section className="flex max-w-xl flex-col gap-2">
      <h3 className="text-xs font-medium">Sign-in provider</h3>
      {settings.isPending ? (
        <Skeleton className="h-8 w-64" />
      ) : settings.data ? (
        // Starts over with what the server made of it (the provider's own spelling of its address).
        <ProviderForm
          key={JSON.stringify(settings.data.provider)}
          saved={settings.data.provider ?? null}
        />
      ) : (
        <p className="text-xs text-muted-foreground">
          The provider couldn&apos;t be loaded.
        </p>
      )}
    </section>
  )
}

function ProviderForm({ saved }: { saved: Saved | null }) {
  const id = useId()
  const queryClient = useQueryClient()
  const [presetId, setPresetId] = useState(saved ? saved.preset : NONE)
  const preset = presetOf(presetId)
  const before = saved && partsOf(presetOf(saved.preset), saved.issuer)
  const [address, setAddress] = useState(before?.address ?? "")
  const [part, setPart] = useState(before?.part ?? "")
  // Null: the provider's own name.
  const [ownName, setOwnName] = useState<string | null>(saved?.name ?? null)
  const name = ownName ?? (preset.id === "other" ? "" : preset.label)
  const [clientId, setClientId] = useState(saved?.clientId ?? "")
  const [secret, setSecret] = useState("")
  const [removing, setRemoving] = useState(false)

  const done = (provider: Saved | null) => {
    queryClient.setQueryData(query().queryKey, { provider })
    void queryClient.invalidateQueries(setupStatusQuery)
  }
  const save = useMutation({
    mutationFn: () =>
      unwrap(
        fetchClient.PUT("/api/admin/sign-in/provider", {
          body: {
            preset: preset.id,
            name,
            issuer: issuerOf(preset, address, part),
            clientId,
            // Left empty, the saved one stays.
            clientSecret: secret || (saved ? undefined : ""),
          },
        })
      ),
    onSuccess: (provider) => {
      done(provider)
      setSecret("")
      toast.success(`${provider.name} saved`)
    },
  })
  const remove = useMutation({
    mutationFn: () => unwrap(fetchClient.DELETE("/api/admin/sign-in/provider")),
    onSuccess: () => done(null),
    onError: (error) => toast.error(error.message),
    onSettled: () => setRemoving(false),
  })
  const error = save.error instanceof ApiError ? save.error : null
  const items = [
    ...(saved
      ? []
      : [{ value: NONE, label: "StroopwafelCast authentication" }]),
    ...PRESETS.map((p) => ({ value: p.id, label: p.label })),
  ]

  return (
    <form
      onSubmit={(e) => {
        e.preventDefault()
        save.mutate()
      }}
    >
      <FieldGroup className="gap-4">
        <Select
          items={items}
          value={presetId}
          onValueChange={(value) => {
            if (!value) return
            setPresetId(value)
            setPart(presetOf(value).part?.initial ?? "")
            setOwnName(null)
            save.reset()
          }}
        >
          <SelectTrigger aria-label="Sign-in provider" data-testid="provider">
            <SelectValue />
          </SelectTrigger>
          <SelectContent>
            {items.map((i) => (
              <SelectItem key={i.value} value={i.value}>
                {i.label}
              </SelectItem>
            ))}
          </SelectContent>
        </Select>
        {presetId !== NONE && (
          <>
            <Field>
              <FieldLabel htmlFor={`${id}-redirect`}>Redirect URL</FieldLabel>
              <div className="flex gap-1">
                <Input
                  id={`${id}-redirect`}
                  readOnly
                  value={redirectUrl()}
                  className="font-mono"
                  onFocus={(e) => e.target.select()}
                />
                <CopyButton
                  label="Redirect URL"
                  value={redirectUrl()}
                  select={() =>
                    document.getElementById(`${id}-redirect`)?.focus()
                  }
                />
              </div>
            </Field>
            <div className="grid gap-4 sm:grid-cols-[1fr_auto]">
              <TextField
                label="Address"
                value={address}
                onChange={setAddress}
                placeholder={preset.address}
                type="url"
                error={error?.fieldError("issuer")}
              />
              {preset.part && (
                <TextField
                  label={preset.part.label}
                  value={part}
                  onChange={setPart}
                />
              )}
            </div>
            <TextField
              label="Client ID"
              value={clientId}
              onChange={setClientId}
              error={error?.fieldError("clientId")}
            />
            <TextField
              label="Client secret"
              value={secret}
              onChange={setSecret}
              type="password"
              required={false}
              placeholder={saved?.hasSecret ? "Saved" : undefined}
              error={error?.fieldError("clientSecret")}
            />
            <TextField
              label="Name on the sign-in page"
              value={name}
              onChange={setOwnName}
              maxLength={40}
              error={error?.fieldError("name")}
            />
            {save.error && !error?.problem?.errors && (
              <FieldError>{save.error.message}</FieldError>
            )}
            <div className="flex justify-end gap-2">
              {saved && (
                <Button
                  type="button"
                  variant="ghost"
                  onClick={() => setRemoving(true)}
                >
                  Remove…
                </Button>
              )}
              <Button type="submit" disabled={save.isPending}>
                {save.isPending && <Spinner data-icon="inline-start" />}
                Save
              </Button>
            </div>
          </>
        )}
      </FieldGroup>
      <AlertDialog open={removing} onOpenChange={setRemoving}>
        <AlertDialogContent>
          <AlertDialogHeader>
            <AlertDialogTitle>Remove {saved?.name}?</AlertDialogTitle>
            <AlertDialogDescription>
              People without a password can&apos;t sign in until you set one.
            </AlertDialogDescription>
          </AlertDialogHeader>
          <AlertDialogFooter>
            <AlertDialogCancel disabled={remove.isPending}>
              Cancel
            </AlertDialogCancel>
            <AlertDialogAction
              variant="destructive"
              disabled={remove.isPending}
              onClick={() => remove.mutate()}
            >
              Remove
            </AlertDialogAction>
          </AlertDialogFooter>
        </AlertDialogContent>
      </AlertDialog>
    </form>
  )
}

function TextField({
  label,
  value,
  onChange,
  error,
  type = "text",
  required = true,
  placeholder,
  maxLength,
}: {
  label: string
  value: string
  onChange: (value: string) => void
  error?: string | null
  type?: "text" | "url" | "password"
  required?: boolean
  placeholder?: string
  maxLength?: number
}) {
  const id = useId()
  return (
    <Field data-invalid={!!error || undefined}>
      <FieldLabel htmlFor={id}>{label}</FieldLabel>
      <Input
        id={id}
        // Not "url": the browser would refuse an address without https://, which is added.
        type={type === "password" ? "password" : "text"}
        inputMode={type === "url" ? "url" : undefined}
        value={value}
        onChange={(e) => onChange(e.target.value)}
        placeholder={placeholder}
        maxLength={maxLength}
        autoComplete={type === "password" ? "new-password" : "off"}
        autoCapitalize="none"
        autoCorrect="off"
        spellCheck={false}
        required={required}
      />
      {error && <FieldError>{error}</FieldError>}
    </Field>
  )
}
