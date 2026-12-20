import { $api } from "@/api/client"

/**
 * What the server runs on (admin pages only): "windows" or "linux", so how its paths look, and whether TV and radio
 * sticks can be added there (docs/windows.md), and whether it's in a container. Undefined while loading.
 */
export function usePlatform() {
  return $api.useQuery("get", "/api/system/platform", undefined, {
    staleTime: Infinity,
  }).data
}
