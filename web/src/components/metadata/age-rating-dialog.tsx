import { useId, useState } from "react"
import { useMutation, useQueryClient } from "@tanstack/react-query"
import { toast } from "sonner"
import { fetchClient, unwrap } from "@/api/client"
import {
  invalidateItems,
  problemMessage,
} from "@/components/metadata/use-refresh-item"
import { Button } from "@/components/ui/button"
import {
  Dialog,
  DialogClose,
  DialogContent,
  DialogHeader,
  DialogTitle,
} from "@/components/ui/dialog"
import { Field, FieldLabel } from "@/components/ui/field"
import {
  Select,
  SelectContent,
  SelectItem,
  SelectTrigger,
  SelectValue,
} from "@/components/ui/select"
import { Spinner } from "@/components/ui/spinner"

type RatedItem = {
  id: string
  title: string
  officialRating: string | null
  chosenAge: number | null
}

const AGES = Array.from({ length: 19 }, (_, age) => String(age))
const FROM_RATING = "rating"

/** Admins: the minimum age of a film or show, for people with an age limit; or back to its own rating. */
export function AgeRatingDialog({
  item,
  open,
  onOpenChange,
}: {
  item: RatedItem
  open: boolean
  onOpenChange: (open: boolean) => void
}) {
  return (
    <Dialog open={open} onOpenChange={onOpenChange}>
      <DialogContent className="sm:max-w-xs">
        <DialogHeader>
          <DialogTitle>Age rating of {item.title}</DialogTitle>
        </DialogHeader>
        {open && (
          <AgeRatingForm item={item} onDone={() => onOpenChange(false)} />
        )}
      </DialogContent>
    </Dialog>
  )
}

function AgeRatingForm({
  item,
  onDone,
}: {
  item: RatedItem
  onDone: () => void
}) {
  const id = useId()
  const queryClient = useQueryClient()
  const [value, setValue] = useState(
    item.chosenAge == null ? FROM_RATING : String(item.chosenAge)
  )
  const label = (v: string) =>
    v === FROM_RATING
      ? (item.officialRating ?? "No rating")
      : v === "0"
        ? "All ages"
        : `${v}+`
  const save = useMutation({
    mutationFn: () =>
      unwrap(
        fetchClient.PUT("/api/items/{id}/age-rating", {
          params: { path: { id: item.id } },
          body: { age: value === FROM_RATING ? null : Number(value) },
        })
      ),
    onSuccess: async () => {
      await invalidateItems(queryClient)
      onDone()
    },
    onError: (e) => toast.error(problemMessage(e, "Couldn't save it")),
  })
  return (
    <form
      className="flex flex-col gap-4"
      onSubmit={(e) => {
        e.preventDefault()
        save.mutate()
      }}
    >
      <Field>
        <FieldLabel htmlFor={`${id}-age`}>Minimum age</FieldLabel>
        <Select value={value} onValueChange={(v) => v && setValue(v)}>
          <SelectTrigger id={`${id}-age`} className="w-full">
            <SelectValue>{label}</SelectValue>
          </SelectTrigger>
          <SelectContent>
            {[FROM_RATING, ...AGES].map((v) => (
              <SelectItem key={v} value={v}>
                {label(v)}
              </SelectItem>
            ))}
          </SelectContent>
        </Select>
      </Field>
      <div className="flex items-center justify-end gap-2">
        <DialogClose render={<Button type="button" variant="ghost" />}>
          Cancel
        </DialogClose>
        <Button type="submit" disabled={save.isPending}>
          {save.isPending && <Spinner data-icon="inline-start" />}
          Save
        </Button>
      </div>
    </form>
  )
}
