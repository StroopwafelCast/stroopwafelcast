import { useRef } from "react"
import { toast } from "sonner"
import { Icon } from "@/components/icon"
import { Button } from "@/components/ui/button"
import { CopyIcon } from "@/lib/icons"

/** Copies a text; where the clipboard API is missing (plain http), `select` selects it to copy by hand. */
function copy(value: string, select: () => void) {
  if (navigator.clipboard) {
    navigator.clipboard.writeText(value).then(
      () => toast.success("Copied"),
      () => select()
    )
    return
  }
  select()
}

export function CopyButton({
  label,
  value,
  select,
}: {
  label: string
  value: string
  select: () => void
}) {
  return (
    <Button
      type="button"
      variant="ghost"
      size="icon"
      aria-label={`Copy ${label.toLowerCase()}`}
      onClick={() => copy(value, select)}
    >
      <Icon icon={CopyIcon} />
    </Button>
  )
}

/** Something to read and copy. */
export function CopyText({ label, value }: { label: string; value: string }) {
  const ref = useRef<HTMLSpanElement>(null)
  return (
    <div className="flex items-center gap-1 text-xs">
      <span className="w-20 shrink-0 text-muted-foreground">{label}</span>
      <span ref={ref} className="min-w-0 flex-1 font-mono break-all select-all">
        {value}
      </span>
      <CopyButton
        label={label}
        value={value}
        select={() =>
          ref.current && getSelection()?.selectAllChildren(ref.current)
        }
      />
    </div>
  )
}
