import { HugeiconsIcon } from "@hugeicons/react"
import type { ComponentProps } from "react"

type IconProps = Omit<ComponentProps<typeof HugeiconsIcon>, "strokeWidth"> & {
  strokeWidth?: number
}

/** Hugeicons with the app's default stroke. Size comes from the parent ([&_svg]:size-*) or className. */
export function Icon({ strokeWidth = 2, ...props }: IconProps) {
  return <HugeiconsIcon strokeWidth={strokeWidth} {...props} />
}
