import type { Library, LibraryType } from "@/api/client"
import { LibraryForm } from "@/components/library/library-form"
import { Button } from "@/components/ui/button"
import {
  Dialog,
  DialogClose,
  DialogContent,
  DialogDescription,
  DialogHeader,
  DialogTitle,
} from "@/components/ui/dialog"

/** The recorder makes its own library. */
export type NewLibraryType = Exclude<LibraryType, "Recordings">

const ADD_TITLE: Record<NewLibraryType, string> = {
  Movies: "Add movie library",
  Shows: "Add TV show library",
  Music: "Add music library",
}

/** The dialog that adds a library of `newType` (General, Metadata and Advanced tabs), or "Edit library" when `library` is given. */
export function AddLibraryDialog({
  open,
  onOpenChange,
  library,
  newType = "Movies",
  onSaved,
}: {
  open: boolean
  onOpenChange: (open: boolean) => void
  library?: Library
  newType?: NewLibraryType
  onSaved?: (library: Library) => void
}) {
  return (
    <Dialog open={open} onOpenChange={onOpenChange}>
      <DialogContent className="sm:max-w-2xl">
        <DialogHeader>
          <DialogTitle>
            {library ? "Edit library" : ADD_TITLE[newType]}
          </DialogTitle>
          {library && (
            <DialogDescription>
              Changing a folder's path keeps everything StroopwafelCast knows
              about it, e.g. when the media moves to another mount.
            </DialogDescription>
          )}
        </DialogHeader>
        {/* The popup unmounts when closed, so every open starts from the library (or empty). */}
        <LibraryForm
          library={library}
          newType={newType}
          onSaved={(saved) => {
            onOpenChange(false)
            onSaved?.(saved)
          }}
          secondaryAction={
            <DialogClose render={<Button type="button" variant="ghost" />}>
              Cancel
            </DialogClose>
          }
        />
      </DialogContent>
    </Dialog>
  )
}
