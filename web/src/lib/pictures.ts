import { useEffect, useMemo } from "react"
import { ApiError } from "@/api/client"

/**
 * Sends a chosen picture as it is to its endpoint (the server checks and scales it). A refusal is thrown with what the
 * server says about the picture.
 */
export async function uploadPicture(url: string, file: File) {
  const response = await fetch(url, {
    method: "PUT",
    body: file,
    headers: {
      "Content-Type": file.type || "application/octet-stream",
      "X-StroopwafelCast-Request": "1",
    },
  })
  if (response.ok) return response
  const problem = await response.json().catch(() => undefined)
  const error = new ApiError(response.status, problem)
  throw new Error(error.fieldError("image") ?? error.message)
}

/** A chosen picture shown before it's sent (its object URL let go of when it changes). */
export function usePreview(file: File | null | undefined) {
  const url = useMemo(() => (file ? URL.createObjectURL(file) : null), [file])
  useEffect(
    () => () => {
      if (url) URL.revokeObjectURL(url)
    },
    [url]
  )
  return url
}
