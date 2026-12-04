import { useId, useState } from "react"
import { useMutation } from "@tanstack/react-query"
import { toast } from "sonner"
import { ApiError, fetchClient, unwrap } from "@/api/client"
import { Button } from "@/components/ui/button"
import {
  Dialog,
  DialogClose,
  DialogContent,
  DialogDescription,
  DialogHeader,
  DialogTitle,
} from "@/components/ui/dialog"
import {
  Field,
  FieldDescription,
  FieldError,
  FieldGroup,
  FieldLabel,
} from "@/components/ui/field"
import { Input } from "@/components/ui/input"
import { Spinner } from "@/components/ui/spinner"

/** Anyone's own password (the top bar's user menu). Other devices are signed out; this one stays signed in. */
export function ChangePasswordDialog({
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
          <DialogTitle>Change password</DialogTitle>
          <DialogDescription>
            Other devices are signed out and sign in with the new one.
          </DialogDescription>
        </DialogHeader>
        {open && <ChangePasswordForm onDone={() => onOpenChange(false)} />}
      </DialogContent>
    </Dialog>
  )
}

function ChangePasswordForm({ onDone }: { onDone: () => void }) {
  const id = useId()
  const [currentPassword, setCurrentPassword] = useState("")
  const [newPassword, setNewPassword] = useState("")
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
        save.mutate()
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
            onChange={(e) => setNewPassword(e.target.value)}
            autoComplete="new-password"
            required
          />
          <FieldDescription>At least 12 characters.</FieldDescription>
          <FieldError>{error?.fieldError("newPassword")}</FieldError>
        </Field>
        {error && !error.problem?.errors && (
          <FieldError>{error.message}</FieldError>
        )}
        <div className="flex items-center justify-end gap-2">
          <DialogClose render={<Button type="button" variant="ghost" />}>
            Cancel
          </DialogClose>
          <Button type="submit" disabled={save.isPending}>
            {save.isPending && <Spinner data-icon="inline-start" />}
            Change password
          </Button>
        </div>
      </FieldGroup>
    </form>
  )
}
