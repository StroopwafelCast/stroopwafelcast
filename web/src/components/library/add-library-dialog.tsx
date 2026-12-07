import type { Library } from "@/api/client"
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

/** "Add library" dialog (General, Metadata and Advanced tabs), or "Edit library" when `library` is given. */
export function AddLibraryDialog({
  open,
  onOpenChange,
  library,
  onSaved,
}: {
  open: boolean
  onOpenChange: (open: boolean) => void
  library?: Library
  onSaved?: (library: Library) => void
}) {
  return (
    <Dialog open={open} onOpenChange={onOpenChange}>
      <DialogContent className="sm:max-w-2xl">
        <DialogHeader>
          <DialogTitle>{library ? "Edit library" : "Add library"}</DialogTitle>
          <DialogDescription>
            {library
              ? "Changing a folder's path keeps everything StroopwafelCast knows about it, e.g. when the media moves to another mount."
              : "One library per kind of content. StroopwafelCast only ever reads from these folders."}
          </DialogDescription>
        </DialogHeader>
        {/* The popup unmounts when closed, so every open starts from the library (or empty). */}
        <LibraryForm
          library={library}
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
