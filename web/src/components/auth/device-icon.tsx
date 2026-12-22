import type { Schemas } from "@/api/client"
import { Icon } from "@/components/icon"
import {
  DeviceBrowserIcon,
  DevicePhoneIcon,
  DeviceTabletIcon,
  DeviceTvIcon,
  DeviceXboxIcon,
} from "@/lib/icons"

const ICONS: Record<Schemas["DeviceKind"], typeof DeviceBrowserIcon> = {
  Browser: DeviceBrowserIcon,
  Phone: DevicePhoneIcon,
  Tablet: DeviceTabletIcon,
  Tv: DeviceTvIcon,
  Xbox: DeviceXboxIcon,
}

export function DeviceIcon({
  kind,
  className,
}: {
  kind: Schemas["DeviceKind"]
  className?: string
}) {
  return <Icon icon={ICONS[kind]} className={className} />
}
