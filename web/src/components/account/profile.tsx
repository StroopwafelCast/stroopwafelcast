import { useId, useState } from "react"
import { useMutation, useQueryClient } from "@tanstack/react-query"
import { useRouter } from "@tanstack/react-router"
import { toast } from "sonner"
import { $api, ApiError, fetchClient, unwrap } from "@/api/client"
import { setSession } from "@/api/session"
import { userImageUrl } from "@/components/user-avatar"
import { PictureField, savePicture } from "@/components/user-picture-field"
import { Button } from "@/components/ui/button"
import {
  Field,
  FieldError,
  FieldGroup,
  FieldLabel,
  FieldTitle,
} from "@/components/ui/field"
import { Input } from "@/components/ui/input"
import { Spinner } from "@/components/ui/spinner"
import { useMe } from "@/lib/use-me"

/** Anyone's own display name and picture (admins change anyone's in Users). */
export function Profile() {
  const id = useId()
  const me = useMe()
  const router = useRouter()
  const queryClient = useQueryClient()
  const [displayName, setDisplayName] = useState(me.displayName)
  // A new file, null (taken away) or undefined (unchanged).
  const [picture, setPicture] = useState<File | null | undefined>(undefined)

  const save = useMutation({
    mutationFn: async () => {
      const saved = await unwrap(
        fetchClient.PUT("/api/auth/me", { body: { displayName } })
      )
      // The name is saved either way: a picture that fails shows its error and can be tried again.
      setSession(queryClient, saved)
      return savePicture(saved, picture, "/api/auth/me/image", () =>
        unwrap(fetchClient.DELETE("/api/auth/me/image"))
      )
    },
    onSuccess: async (saved) => {
      setSession(queryClient, saved)
      // Admins see everyone in Users, themselves too.
      void queryClient.invalidateQueries($api.queryOptions("get", "/api/users"))
      toast.success("Profile saved")
      setDisplayName(saved.displayName)
      // The new picture stays in view until the session has it.
      await router.invalidate()
      setPicture(undefined)
    },
    // The top bar reads the session from the route context, made once per load.
    onError: () => void router.invalidate(),
  })
  const error = save.error instanceof ApiError ? save.error : null
  const pictureError =
    save.error && !(save.error instanceof ApiError) ? save.error.message : null

  return (
    <form
      onSubmit={(e) => {
        e.preventDefault()
        save.mutate()
      }}
    >
      <FieldGroup className="gap-4">
        <Field data-invalid={!!error?.fieldError("displayName") || undefined}>
          <FieldLabel htmlFor={`${id}-display`}>Display name</FieldLabel>
          <Input
            id={`${id}-display`}
            value={displayName}
            onChange={(e) => setDisplayName(e.target.value)}
            autoComplete="nickname"
            maxLength={64}
          />
          <FieldError>{error?.fieldError("displayName")}</FieldError>
        </Field>
        <Field>
          <FieldTitle>Picture</FieldTitle>
          <PictureField
            name={displayName || me.username}
            current={userImageUrl(me)}
            picture={picture}
            onPicture={setPicture}
            error={pictureError}
          />
        </Field>
        {error && !error.problem?.errors && (
          <FieldError>{error.message}</FieldError>
        )}
        <div className="flex justify-end">
          <Button type="submit" disabled={save.isPending}>
            {save.isPending && <Spinner data-icon="inline-start" />}
            Save
          </Button>
        </div>
      </FieldGroup>
    </form>
  )
}
