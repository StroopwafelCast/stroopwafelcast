import { useId, useRef, useState } from "react"
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query"
import { toast } from "sonner"
import { $api, fetchClient, unwrap } from "@/api/client"
import { Icon } from "@/components/icon"
import { Button } from "@/components/ui/button"
import { Field, FieldLabel, FieldSet } from "@/components/ui/field"
import { Input } from "@/components/ui/input"
import { CopyIcon, WatchingIcon } from "@/lib/icons"
import { useMe } from "@/lib/use-me"

/** Copies a text; where the clipboard API is missing (plain http), `select` selects it to copy by hand. */
function copy(value: string, select: () => void) {
  if (navigator.clipboard) {
    navigator.clipboard.writeText(value).then(
      () => toast.success("Copied"),
      () => select()
    )
    return
  }
  select()
}

function CopyButton({
  label,
  value,
  select,
}: {
  label: string
  value: string
  select: () => void
}) {
  return (
    <Button
      type="button"
      variant="ghost"
      size="icon"
      aria-label={`Copy ${label.toLowerCase()}`}
      onClick={() => copy(value, select)}
    >
      <Icon icon={CopyIcon} />
    </Button>
  )
}

/** Something to read and copy. */
function CopyText({ label, value }: { label: string; value: string }) {
  const ref = useRef<HTMLSpanElement>(null)
  return (
    <div className="flex items-center gap-1 text-xs">
      <span className="w-20 shrink-0 text-muted-foreground">{label}</span>
      <span ref={ref} className="min-w-0 flex-1 font-mono break-all select-all">
        {value}
      </span>
      <CopyButton
        label={label}
        value={value}
        select={() =>
          ref.current && getSelection()?.selectAllChildren(ref.current)
        }
      />
    </div>
  )
}

function SecretField({ label, value }: { label: string; value: string }) {
  const id = useId()
  const ref = useRef<HTMLInputElement>(null)
  const [shown, setShown] = useState(false)
  return (
    <Field>
      <FieldLabel htmlFor={id}>{label}</FieldLabel>
      <div className="flex gap-1">
        <Input
          id={id}
          ref={ref}
          readOnly
          value={value}
          type={shown ? "text" : "password"}
          className="font-mono"
          onFocus={(e) => e.currentTarget.select()}
        />
        <Button
          type="button"
          variant="ghost"
          size="icon"
          aria-label={shown ? "Hide" : "Show"}
          aria-pressed={shown}
          onClick={() => setShown((s) => !s)}
        >
          <Icon icon={WatchingIcon} />
        </Button>
        <CopyButton
          label={label}
          value={value}
          select={() => ref.current?.select()}
        />
      </div>
    </Field>
  )
}

/**
 * What a music app (the Subsonic API) needs: this server, the username and an app password of its own (made here,
 * renewed or turned off; the account password never goes into an app).
 */
export function MusicApps() {
  const me = useMe()
  const queryClient = useQueryClient()
  const options = $api.queryOptions("get", "/api/auth/me/app-password")
  const password = useQuery(options).data?.password ?? null
  const make = useMutation({
    mutationFn: () => unwrap(fetchClient.POST("/api/auth/me/app-password")),
    onSuccess: (data) => queryClient.setQueryData(options.queryKey, data),
  })
  const remove = useMutation({
    mutationFn: () => unwrap(fetchClient.DELETE("/api/auth/me/app-password")),
    onSuccess: () =>
      queryClient.setQueryData(options.queryKey, { password: null }),
  })
  const busy = make.isPending || remove.isPending

  return (
    <FieldSet className="gap-3" data-testid="music-apps">
      <CopyText label="Server" value={window.location.origin} />
      <CopyText label="Username" value={me.username} />
      {password && <SecretField label="App password" value={password} />}
      <div className="flex gap-2">
        <Button
          type="button"
          variant="outline"
          disabled={busy}
          onClick={() => make.mutate()}
        >
          {password ? "New password" : "Make an app password"}
        </Button>
        {password && (
          <Button
            type="button"
            variant="ghost"
            disabled={busy}
            onClick={() => remove.mutate()}
          >
            Turn off
          </Button>
        )}
      </div>
    </FieldSet>
  )
}
