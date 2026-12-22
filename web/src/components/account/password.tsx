import { useId, useState } from "react"
import { useMutation } from "@tanstack/react-query"
import { toast } from "sonner"
import { ApiError, fetchClient, unwrap } from "@/api/client"
import { Button } from "@/components/ui/button"
import {
  Field,
  FieldDescription,
  FieldError,
  FieldGroup,
  FieldLabel,
} from "@/components/ui/field"
import { Input } from "@/components/ui/input"
import { Spinner } from "@/components/ui/spinner"

/** Anyone's own password. Other devices are signed out; this one stays signed in. */
export function ChangePassword({ onDone }: { onDone: () => void }) {
  const id = useId()
  const [currentPassword, setCurrentPassword] = useState("")
  const [newPassword, setNewPassword] = useState("")
  const [again, setAgain] = useState("")
  const [mismatch, setMismatch] = useState(false)
  const save = useMutation({
    mutationFn: () =>
      unwrap(
        fetchClient.POST("/api/auth/password", {
          body: { currentPassword, newPassword },
        })
      ),
    onSuccess: () => {
      toast.success("Password changed")
      onDone()
    },
  })
  const error = save.error instanceof ApiError ? save.error : null

  return (
    <form
      onSubmit={(e) => {
        e.preventDefault()
        setMismatch(again !== newPassword)
        if (again === newPassword) save.mutate()
      }}
    >
      <FieldGroup className="gap-4">
        <Field
          data-invalid={!!error?.fieldError("currentPassword") || undefined}
        >
          <FieldLabel htmlFor={`${id}-current`}>Current password</FieldLabel>
          <Input
            id={`${id}-current`}
            type="password"
            value={currentPassword}
            onChange={(e) => setCurrentPassword(e.target.value)}
            autoComplete="current-password"
            required
          />
          <FieldError>{error?.fieldError("currentPassword")}</FieldError>
        </Field>
        <Field data-invalid={!!error?.fieldError("newPassword") || undefined}>
          <FieldLabel htmlFor={`${id}-new`}>New password</FieldLabel>
          <Input
            id={`${id}-new`}
            type="password"
            value={newPassword}
            onChange={(e) => {
              setNewPassword(e.target.value)
              setMismatch(false)
            }}
            autoComplete="new-password"
            required
          />
          <FieldDescription>
            At least 12 characters. Your other devices are signed out.
          </FieldDescription>
          <FieldError>{error?.fieldError("newPassword")}</FieldError>
        </Field>
        <Field data-invalid={mismatch || undefined}>
          <FieldLabel htmlFor={`${id}-again`}>Confirm new password</FieldLabel>
          <Input
            id={`${id}-again`}
            type="password"
            value={again}
            onChange={(e) => {
              setAgain(e.target.value)
              setMismatch(false)
            }}
            autoComplete="new-password"
            required
          />
          <FieldError>
            {mismatch && "The passwords aren't the same."}
          </FieldError>
        </Field>
        {error && !error.problem?.errors && (
          <FieldError>{error.message}</FieldError>
        )}
        <div className="flex justify-end">
          <Button type="submit" disabled={save.isPending}>
            {save.isPending && <Spinner data-icon="inline-start" />}
            Change password
          </Button>
        </div>
      </FieldGroup>
    </form>
  )
}
