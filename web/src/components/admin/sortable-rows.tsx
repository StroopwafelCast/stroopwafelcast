import type { ReactNode } from "react"
import {
  closestCenter,
  DndContext,
  KeyboardSensor,
  PointerSensor,
  TouchSensor,
  useSensor,
  useSensors,
  type DragEndEvent,
} from "@dnd-kit/core"
import {
  arrayMove,
  SortableContext,
  sortableKeyboardCoordinates,
  useSortable,
  verticalListSortingStrategy,
} from "@dnd-kit/sortable"
import { CSS } from "@dnd-kit/utilities"
import { Icon } from "@/components/icon"
import { TableCell, TableRow } from "@/components/ui/table"
import { DragIcon } from "@/lib/icons"
import { cn } from "@/lib/utils"

/**
 * Table rows the admin drags into order (by the handle in each row's first cell; on a phone after a short press; with
 * the keyboard: Space on the handle, the arrows, Space again). A drop calls `onMove` with the row and the one it now
 * follows (null: first), which is what the server's move takes, so a filtered table means the same.
 */
export function SortableRows({
  ids,
  onMove,
  children,
}: {
  ids: string[]
  onMove: (id: string, after: string | null) => void
  children: ReactNode
}) {
  const sensors = useSensors(
    useSensor(PointerSensor, { activationConstraint: { distance: 4 } }),
    useSensor(TouchSensor, {
      activationConstraint: { delay: 200, tolerance: 6 },
    }),
    useSensor(KeyboardSensor, {
      coordinateGetter: sortableKeyboardCoordinates,
    })
  )
  const onDragEnd = ({ active, over }: DragEndEvent) => {
    if (!over || active.id === over.id) return
    const id = String(active.id)
    const next = arrayMove(ids, ids.indexOf(id), ids.indexOf(String(over.id)))
    const at = next.indexOf(id)
    onMove(id, at > 0 ? next[at - 1] : null)
  }
  return (
    <DndContext
      sensors={sensors}
      collisionDetection={closestCenter}
      onDragEnd={onDragEnd}
    >
      <SortableContext items={ids} strategy={verticalListSortingStrategy}>
        {children}
      </SortableContext>
    </DndContext>
  )
}

/** A row of a {@link SortableRows} table: its first cell is the drag handle. */
export function SortableRow({
  id,
  label,
  className,
  children,
  ...props
}: React.ComponentProps<"tr"> & { id: string; label: string }) {
  const {
    attributes,
    listeners,
    setNodeRef,
    setActivatorNodeRef,
    transform,
    transition,
    isDragging,
  } = useSortable({ id, transition: { duration: 100, easing: "ease-out" } })
  return (
    <TableRow
      ref={setNodeRef}
      style={{ transform: CSS.Translate.toString(transform), transition }}
      className={cn(isDragging && "relative z-10 bg-muted", className)}
      {...props}
    >
      <TableCell className="w-7 py-0.5 pr-0 pl-2">
        <button
          type="button"
          ref={setActivatorNodeRef}
          {...attributes}
          {...listeners}
          aria-label={`Move ${label}`}
          className="flex size-6 cursor-grab touch-none items-center justify-center rounded-sm text-muted-foreground outline-none hover:text-foreground focus-visible:ring-2 focus-visible:ring-ring active:cursor-grabbing"
          data-testid="drag-handle"
        >
          <Icon icon={DragIcon} className="size-3.5" />
        </button>
      </TableCell>
      {children}
    </TableRow>
  )
}

/** The new order after a move (for showing it before the server answers). */
export function movedOrder<T extends { id: string }>(
  rows: T[],
  id: string,
  after: string | null
) {
  const moving = rows.find((r) => r.id === id)
  if (!moving) return rows
  const rest = rows.filter((r) => r.id !== id)
  const at = after === null ? 0 : rest.findIndex((r) => r.id === after) + 1
  return [...rest.slice(0, at), moving, ...rest.slice(at)]
}
