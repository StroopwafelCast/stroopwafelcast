import { useId, useState } from "react"
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query"
import { toast } from "sonner"
import { ApiError, fetchClient, unwrap } from "@/api/client"
import mark from "@/assets/mark.png"
import { LogoMark, ServerName } from "@/components/layout/logo"
import { Button } from "@/components/ui/button"
import {
  Field,
  FieldError,
  FieldGroup,
  FieldLabel,
  FieldTitle,
} from "@/components/ui/field"
import { Input } from "@/components/ui/input"
import { Skeleton } from "@/components/ui/skeleton"
import { Spinner } from "@/components/ui/spinner"
import {
  bannerUrl,
  brandingQuery,
  iconUrl,
  PRODUCT_NAME,
  type Branding,
} from "@/lib/branding"
import { uploadPicture } from "@/lib/pictures"
import { cn } from "@/lib/utils"

/** The longest name the server takes (BrandingStore.MaxName). */
const MAX_NAME = 40

/** Administration → Branding: the server's own name, icon and banner. */
export function BrandingPanel() {
  const branding = useQuery(brandingQuery())
  if (branding.isPending)
    return (
      <div className="flex flex-col gap-2 p-4">
        <Skeleton className="h-8 w-64" />
        <Skeleton className="h-14 w-64" />
      </div>
    )
  if (!branding.data)
    return (
      <p className="p-4 text-xs text-muted-foreground">
        The branding couldn&apos;t be loaded.
      </p>
    )
  const { name, icon, banner } = branding.data
  return (
    <FieldGroup className="max-w-xl gap-4 p-4">
      <NameField key={name} name={name} />
      <PictureSetting
        kind="icon"
        label="Icon"
        url={icon && iconUrl(icon)}
        fallback={<img src={mark} alt="" className="size-10" />}
        className="size-14"
      />
      <PictureSetting
        kind="banner"
        label="Banner"
        url={banner && bannerUrl(banner)}
        fallback={
          <div className="flex min-w-0 items-center gap-2">
            <LogoMark />
            <ServerName />
          </div>
        }
        className="h-14 w-56"
      />
    </FieldGroup>
  )
}

function NameField({ name }: { name: string | null }) {
  const id = useId()
  const queryClient = useQueryClient()
  const [value, setValue] = useState(name ?? "")
  const save = useMutation({
    mutationFn: () =>
      unwrap(fetchClient.PUT("/api/branding", { body: { name: value } })),
    onSuccess: (saved) => {
      queryClient.setQueryData(brandingQuery().queryKey, saved)
      setValue(saved.name ?? "")
      toast.success("Name saved")
    },
  })
  const error =
    save.error &&
    ((save.error instanceof ApiError && save.error.fieldError("name")) ||
      save.error.message)
  return (
    <form
      onSubmit={(e) => {
        e.preventDefault()
        save.mutate()
      }}
    >
      <Field data-invalid={!!error || undefined}>
        <FieldLabel htmlFor={id}>Name</FieldLabel>
        <div className="flex gap-2">
          <Input
            id={id}
            value={value}
            onChange={(e) => setValue(e.target.value)}
            placeholder={PRODUCT_NAME}
            maxLength={MAX_NAME}
            autoComplete="off"
          />
          <Button
            type="submit"
            disabled={save.isPending || value.trim() === (name ?? "")}
          >
            {save.isPending && <Spinner data-icon="inline-start" />}
            Save
          </Button>
        </div>
        {error && <FieldError>{error}</FieldError>}
      </Field>
    </form>
  )
}

/** A picture that is saved as soon as it's chosen. */
function PictureSetting({
  kind,
  label,
  url,
  fallback,
  className,
}: {
  kind: "icon" | "banner"
  label: string
  url: string | null
  fallback: React.ReactNode
  className: string
}) {
  const id = useId()
  const queryClient = useQueryClient()
  const save = useMutation({
    mutationFn: async (file: File | null) => {
      if (file)
        return (await (
          await uploadPicture(`/api/branding/${kind}`, file)
        ).json()) as Branding
      await unwrap(fetchClient.DELETE(`/api/branding/${kind}`))
      return null
    },
    onSuccess: (saved) =>
      queryClient.setQueryData(
        brandingQuery().queryKey,
        (old) => saved ?? (old && { ...old, [kind]: null })
      ),
  })
  return (
    <Field>
      <FieldTitle>{label}</FieldTitle>
      <div className="flex items-center gap-3">
        <div
          className={cn(
            "flex shrink-0 items-center justify-center overflow-hidden rounded-md border bg-sidebar p-1.5",
            className
          )}
        >
          {url ? (
            <img
              src={url}
              alt=""
              data-testid={`branding-${kind}`}
              className="size-full object-contain"
            />
          ) : (
            fallback
          )}
        </div>
        <Button
          type="button"
          variant="outline"
          disabled={save.isPending}
          onClick={() => document.getElementById(id)?.click()}
        >
          {save.isPending && <Spinner data-icon="inline-start" />}
          Choose…
        </Button>
        <input
          id={id}
          type="file"
          accept="image/png,image/jpeg,image/webp,image/gif"
          hidden
          data-testid={`branding-${kind}-file`}
          onChange={(e) => {
            const file = e.target.files?.[0]
            e.target.value = "" // the same file can be chosen again
            if (file) save.mutate(file)
          }}
        />
        {url && (
          <Button
            type="button"
            variant="ghost"
            disabled={save.isPending}
            onClick={() => save.mutate(null)}
          >
            Remove
          </Button>
        )}
      </div>
      {save.error && <FieldError>{save.error.message}</FieldError>}
    </Field>
  )
}
