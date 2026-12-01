import { useEffect, useMemo } from "react"
import { ApiError } from "@/api/client"
import { FieldError } from "@/components/ui/field"

/**
 * Sends a chosen picture as it is (the server checks it, crops the middle square and keeps it small): `undefined` leaves
 * it, `null` takes it away. `url` is the picture's endpoint (an admin's `/api/users/{id}/image`, or your own
 * `/api/auth/me/image`); `remove` deletes it there. Returns the person as the server now has them.
 */
export async function savePicture<T extends { imageHash: string | null }>(
  person: T,
  picture: File | null | undefined,
  url: string,
  remove: () => Promise<unknown>
): Promise<T> {
  if (picture === undefined) return person
  if (picture === null) {
    if (!person.imageHash) return person
    await remove()
    return { ...person, imageHash: null }
  }
  const response = await fetch(url, {
    method: "PUT",
    body: picture,
    headers: {
      "Content-Type": picture.type || "application/octet-stream",
      "X-StroopwafelCast-Request": "1",
    },
  })
  if (response.ok) return (await response.json()) as T
  const problem = await response.json().catch(() => undefined)
  const error = new ApiError(response.status, problem)
  throw new Error(error.fieldError("image") ?? error.message)
}

/** Their picture: a file chosen here shows before it's sent; Remove takes the current one away. */
export function PictureField({
  name,
  current,
  picture,
  onPicture,
  error,
}: {
  name: string
  current: string | null | undefined
  picture: File | null | undefined
  onPicture: (picture: File | null | undefined) => void
  error: string | null
}) {
  const preview = useMemo(
    () => (picture ? URL.createObjectURL(picture) : null),
    [picture]
  )
  useEffect(
    () => () => {
      if (preview) URL.revokeObjectURL(preview)
    },
    [preview]
  )
  const shown = picture === null ? null : (preview ?? current ?? null)
  return (
    <div className="flex items-center gap-3">
      <div className="size-14 shrink-0 overflow-hidden rounded-full bg-muted ring-1 ring-foreground/10">
        {shown ? (
          <img src={shown} alt="" className="size-full object-cover" />
        ) : (
          <span className="flex size-full items-center justify-center text-lg font-medium text-muted-foreground">
            {name.trim().charAt(0).toUpperCase() || "?"}
          </span>
        )}
      </div>
      <div className="flex flex-col items-start gap-0.5">
        <label className="cursor-pointer text-xs text-muted-foreground hover:text-foreground">
          Choose picture…
          <input
            type="file"
            accept="image/*"
            className="sr-only"
            data-testid="user-picture"
            onChange={(e) => onPicture(e.target.files?.[0] ?? undefined)}
          />
        </label>
        {(picture || (picture === undefined && current)) && (
          <button
            type="button"
            className="text-xs text-muted-foreground hover:text-foreground"
            onClick={() => onPicture(picture ? undefined : null)}
          >
            {picture ? "Don't use it" : "Remove picture"}
          </button>
        )}
        {error && <FieldError>{error}</FieldError>}
      </div>
    </div>
  )
}
