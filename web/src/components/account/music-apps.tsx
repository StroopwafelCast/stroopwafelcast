import { useId, useRef, useState } from "react"
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query"
import { $api, fetchClient, unwrap } from "@/api/client"
import { CopyButton, CopyText } from "@/components/copy-text"
import { Icon } from "@/components/icon"
import { Button } from "@/components/ui/button"
import { Field, FieldLabel, FieldSet } from "@/components/ui/field"
import { Input } from "@/components/ui/input"
import { WatchingIcon } from "@/lib/icons"
import { useMe } from "@/lib/use-me"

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
