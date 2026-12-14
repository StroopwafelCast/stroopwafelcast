import { useId, useRef, useState } from "react"
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query"
import { toast } from "sonner"
import { $api, fetchClient, unwrap } from "@/api/client"
import { Icon } from "@/components/icon"
import { Button } from "@/components/ui/button"
import {
  Dialog,
  DialogContent,
  DialogHeader,
  DialogTitle,
} from "@/components/ui/dialog"
import { Field, FieldLabel, FieldSet } from "@/components/ui/field"
import { Input } from "@/components/ui/input"
import { CopyIcon, WatchingIcon } from "@/lib/icons"
import { useMe } from "@/lib/use-me"

/** Copies a field's text; where the clipboard API is missing (plain http on a phone), selects it to copy by hand. */
function copy(input: HTMLInputElement | null, value: string) {
  if (navigator.clipboard) {
    navigator.clipboard.writeText(value).then(
      () => toast.success("Copied"),
      () => input?.select()
    )
    return
  }
  input?.select()
}

function CopyField({
  label,
  value,
  secret,
}: {
  label: string
  value: string
  secret?: boolean
}) {
  const id = useId()
  const ref = useRef<HTMLInputElement>(null)
  const [shown, setShown] = useState(!secret)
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
        {secret && (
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
        )}
        <Button
          type="button"
          variant="ghost"
          size="icon"
          aria-label={`Copy ${label.toLowerCase()}`}
          onClick={() => copy(ref.current, value)}
        >
          <Icon icon={CopyIcon} />
        </Button>
      </div>
    </Field>
  )
}

/** The user menu's Subsonic API…: what a music app needs to sign in (offered while an admin allows music apps). */
export function MusicAppsDialog({
  open,
  onOpenChange,
}: {
  open: boolean
  onOpenChange: (open: boolean) => void
}) {
  return (
    <Dialog open={open} onOpenChange={onOpenChange}>
      <DialogContent className="sm:max-w-sm">
        <DialogHeader>
          <DialogTitle>Subsonic API</DialogTitle>
        </DialogHeader>
        {open && <MusicApps />}
      </DialogContent>
    </Dialog>
  )
}

/**
 * What a music app (the Subsonic API) needs: this server, the username and an app password of its own (made here,
 * renewed or turned off; the account password never goes into an app).
 */
function MusicApps() {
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
      <CopyField label="Server" value={window.location.origin} />
      <CopyField label="Username" value={me.username} />
      {password && <CopyField label="App password" value={password} secret />}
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
