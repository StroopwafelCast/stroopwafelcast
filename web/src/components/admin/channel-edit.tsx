import { useId, useState } from "react"
import { useMutation } from "@tanstack/react-query"
import {
  ApiError,
  fetchClient,
  unwrap,
  type AdminChannel,
  type AdminRadioStation,
} from "@/api/client"
import { ChannelLogo } from "@/components/live/channel-logo"
import { problemMessage } from "@/components/metadata/use-refresh-item"
import { Button } from "@/components/ui/button"
import {
  Dialog,
  DialogContent,
  DialogHeader,
  DialogTitle,
} from "@/components/ui/dialog"
import { Field, FieldError, FieldLabel } from "@/components/ui/field"
import { Input } from "@/components/ui/input"
import {
  Popover,
  PopoverContent,
  PopoverTrigger,
} from "@/components/ui/popover"
import { Spinner } from "@/components/ui/spinner"
import { uploadPicture, usePreview } from "@/lib/pictures"

type Editing =
  | { kind: "channel"; channel: AdminChannel }
  | { kind: "station"; channel: AdminRadioStation }

/** An admin's edit of a TV channel or radio station: logo, name, number (TV) and group. */
export function EditChannelDialog({
  editing,
  onClose,
  onSaved,
}: {
  editing: Editing | null
  onClose: () => void
  onSaved: () => void
}) {
  return (
    <Dialog open={!!editing} onOpenChange={(open) => !open && onClose()}>
      <DialogContent className="sm:max-w-md">
        {editing && (
          <EditForm
            editing={editing}
            onSaved={() => {
              onSaved()
              onClose()
            }}
          />
        )}
      </DialogContent>
    </Dialog>
  )
}

/** Text the admin changed; null leaves it (sending the shown name would make the source's own name the admin's). */
const changed = (value: string, before: string | null) =>
  value.trim() === (before ?? "") ? null : value.trim()

function EditForm({
  editing,
  onSaved,
}: {
  editing: Editing
  onSaved: () => void
}) {
  const { kind, channel: c } = editing
  const id = useId()
  const [name, setName] = useState(c.name)
  const [group, setGroup] = useState(c.group ?? "")
  const shownNumber = kind === "channel" ? editing.channel.number : null
  const [number, setNumber] = useState(shownNumber ?? "")
  // A new file, null (back to its own) or undefined (as it is).
  const [logo, setLogo] = useState<File | null | undefined>(undefined)
  const preview = usePreview(logo)
  const save = useMutation({
    mutationFn: async () => {
      const params = { path: { id: c.id } }
      const text = {
        name: changed(name, c.name),
        group: changed(group, c.group),
        hidden: null,
      }
      const newNumber = changed(number, shownNumber)
      if (kind === "channel") {
        if (text.name !== null || text.group !== null || newNumber !== null)
          await unwrap(
            fetchClient.PUT("/api/livetv/channels/{id}", {
              params,
              body: { ...text, number: newNumber, guide: null, convert: null },
            })
          )
      } else if (text.name !== null || text.group !== null)
        await unwrap(
          fetchClient.PUT("/api/radio/stations/{id}", {
            params,
            body: { ...text, preferFm: null },
          })
        )
      if (logo)
        await uploadPicture(
          kind === "channel"
            ? `/api/livetv/channels/${c.id}/logo`
            : `/api/radio/stations/${c.id}/logo`,
          logo
        )
      else if (logo === null)
        await unwrap(
          kind === "channel"
            ? fetchClient.DELETE("/api/livetv/channels/{id}/logo", { params })
            : fetchClient.DELETE("/api/radio/stations/{id}/logo", { params })
        )
    },
    onSuccess: onSaved,
  })
  const fieldError = (field: string) =>
    save.error instanceof ApiError ? save.error.fieldError(field) : undefined
  const errors = {
    name: fieldError("name"),
    group: fieldError("group"),
    number: fieldError("number"),
  }
  return (
    <form
      className="flex flex-col gap-4"
      data-testid="edit-channel"
      onSubmit={(e) => {
        e.preventDefault()
        save.mutate()
      }}
    >
      <DialogHeader>
        <DialogTitle>
          {kind === "channel" ? "Edit channel" : "Edit station"}
        </DialogTitle>
      </DialogHeader>
      <div className="flex gap-3">
        <div className="flex w-24 shrink-0 flex-col gap-1.5 text-center text-[0.6875rem] text-muted-foreground">
          {preview ? (
            <span className="flex h-16 w-24 items-center justify-center overflow-hidden rounded-md bg-muted p-0.5 dark:bg-white/10">
              <img
                src={preview}
                alt=""
                className="max-h-full max-w-full rounded-sm object-contain"
              />
            </span>
          ) : (
            <ChannelLogo
              channel={{
                name: c.name,
                logo: logo === null ? c.ownLogo : c.logo,
              }}
              className="h-16 w-24 bg-muted dark:bg-white/10"
            />
          )}
          <label className="cursor-pointer rounded-sm focus-within:ring-2 focus-within:ring-ring/50 hover:text-foreground">
            Choose logo…
            <input
              type="file"
              accept="image/*"
              className="sr-only"
              data-testid="channel-logo-file"
              onChange={(e) => {
                setLogo(e.target.files?.[0] ?? undefined)
                save.reset() // what was wrong with the previous one
                e.target.value = "" // the same file can be chosen again
              }}
            />
          </label>
          {(logo || (logo === undefined && c.customLogo)) && (
            <button
              type="button"
              className="hover:text-foreground"
              onClick={() => setLogo(logo ? undefined : null)}
            >
              {logo ? "Don't use it" : "Reset logo"}
            </button>
          )}
        </div>
        <div className="flex min-w-0 flex-1 flex-col gap-3">
          <Field>
            <FieldLabel htmlFor={`${id}-name`}>Name</FieldLabel>
            <Input
              id={`${id}-name`}
              autoFocus
              value={name}
              maxLength={256}
              placeholder={c.ownName ?? undefined}
              aria-invalid={!!errors.name}
              onChange={(e) => setName(e.target.value)}
            />
            {errors.name && <FieldError>{errors.name}</FieldError>}
          </Field>
          {kind === "channel" && (
            <Field>
              <FieldLabel htmlFor={`${id}-number`}>Number</FieldLabel>
              <Input
                id={`${id}-number`}
                value={number}
                maxLength={16}
                inputMode="decimal"
                placeholder={editing.channel.ownNumber ?? "Automatic"}
                aria-invalid={!!errors.number}
                onChange={(e) => setNumber(e.target.value)}
              />
              {errors.number && <FieldError>{errors.number}</FieldError>}
            </Field>
          )}
          <Field>
            <FieldLabel htmlFor={`${id}-group`}>
              {kind === "channel" ? "Group" : "Genre"}
            </FieldLabel>
            <Input
              id={`${id}-group`}
              value={group}
              maxLength={256}
              placeholder={c.ownGroup ?? undefined}
              aria-invalid={!!errors.group}
              onChange={(e) => setGroup(e.target.value)}
            />
            {errors.group && <FieldError>{errors.group}</FieldError>}
          </Field>
        </div>
      </div>
      {save.error && !Object.values(errors).some(Boolean) && (
        <FieldError>
          {problemMessage(save.error, "Couldn't save it")}
        </FieldError>
      )}
      <div className="flex justify-end">
        <Button type="submit" disabled={save.isPending}>
          {save.isPending && <Spinner data-icon="inline-start" />}
          Save
        </Button>
      </div>
    </form>
  )
}

/** "3 deleted · Restore" under a table: the deleted ones, to bring back one by one or all at once. */
export function DeletedChannels({
  rows,
  onRestore,
  onRestoreAll,
}: {
  rows: (AdminChannel | AdminRadioStation)[]
  onRestore: (id: string) => void
  onRestoreAll: () => void
}) {
  if (rows.length === 0) return null
  return (
    <Popover>
      <PopoverTrigger
        render={
          <button
            type="button"
            className="self-start text-xs text-muted-foreground underline-offset-2 hover:text-foreground hover:underline"
            data-testid="deleted-channels"
          />
        }
      >
        {rows.length.toLocaleString()} deleted · Restore
      </PopoverTrigger>
      <PopoverContent className="w-72 gap-0 p-1" align="start">
        <ul className="max-h-64 overflow-y-auto">
          {rows.map((c) => (
            <li key={c.id} className="flex items-center gap-2 py-0.5 pl-1.5">
              <ChannelLogo
                channel={c}
                className="h-6 w-10 bg-muted dark:bg-white/10"
              />
              <span className="min-w-0 flex-1 truncate text-xs">{c.name}</span>
              <Button
                variant="ghost"
                size="sm"
                aria-label={`Restore ${c.name}`}
                onClick={() => onRestore(c.id)}
              >
                Restore
              </Button>
            </li>
          ))}
        </ul>
        {rows.length > 1 && (
          <Button
            variant="ghost"
            size="sm"
            className="mt-1 w-full"
            onClick={onRestoreAll}
          >
            Restore all
          </Button>
        )}
      </PopoverContent>
    </Popover>
  )
}
