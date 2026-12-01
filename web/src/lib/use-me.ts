import { useRouteContext } from "@tanstack/react-router"
import type { Me } from "@/api/client"

/**
 * The signed-in user, as resolved by the /_app auth guard. Reading it from route context (rather than
 * the query cache) keeps it stable while the shell unmounts on sign-out or an expired session.
 */
export function useMe(): Me {
  return useRouteContext({ from: "/_app", select: (c) => c.me })
}
