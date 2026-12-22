import { StrictMode } from "react"
import { createRoot } from "react-dom/client"
import { QueryClient, QueryClientProvider } from "@tanstack/react-query"
import {
  RouterProvider,
  createMemoryHistory,
  createRouter,
} from "@tanstack/react-router"

import "./index.css"
import { setTwoFactorSetupHandler, setUnauthorizedHandler } from "@/api/client"
import { errorStatus } from "@/api/queries"
import { clearUserData, meQuery } from "@/api/session"
import { ThemeProvider } from "@/components/theme-provider"
import { Toaster } from "@/components/ui/sonner"
import { TooltipProvider } from "@/components/ui/tooltip"
import { reportMediaSupport } from "@/lib/dev-media-report"
import { startInputLog } from "@/lib/tv/input-log"
import {
  applyTvClass,
  detectXbox,
  TV_CHANGED_EVENT,
  tvOn,
} from "@/lib/tv/tv-mode"
import { routeTree } from "./routeTree.gen"

const queryClient = new QueryClient({
  defaultOptions: {
    queries: {
      // Library data changes rarely; avoid refetch storms when switching windows.
      staleTime: 30_000,
      refetchOnWindowFocus: false,
      // Never retry what retrying can't fix (signed out, not allowed, gone).
      retry: (count, error) =>
        count < 2 && ![400, 401, 403, 404].includes(errorStatus(error) ?? 0),
    },
  },
})

// TV mode keeps its pages' history in memory, the address bar staying on the page it opened: Edge on the Xbox leaves
// its game controls whenever the address changes, even without a page load (the user's Xbox, 2026-11-25). Switching
// TV mode loads the page it's on again, with the other kind.
const memory = tvOn()
const router = createRouter({
  routeTree,
  context: { queryClient },
  defaultPreload: "intent",
  // Let TanStack Query own caching; the router just triggers loaders.
  defaultPreloadStaleTime: 0,
  scrollRestoration: true,
  history: memory
    ? createMemoryHistory({
        initialEntries: [
          window.location.pathname +
            window.location.search +
            window.location.hash,
        ],
      })
    : undefined,
})
// Dev only: the controller test's input log (`/tv-test`), listening before anything else does.
if (import.meta.env.DEV) startInputLog(router)
// Dev only: what this browser says it plays (data/tv-input.log).
if (import.meta.env.DEV) void reportMediaSupport()
window.addEventListener(TV_CHANGED_EVENT, () => {
  if (tvOn() !== memory) window.location.replace(router.state.location.href)
})

setUnauthorizedHandler(() => {
  queryClient.setQueryData(meQuery.queryKey, null)
  // The session expired: whoever signs in next mustn't see this user's played/favourite state.
  clearUserData(queryClient)
  const current = router.state.location.href
  if (!router.state.location.pathname.startsWith("/login")) {
    void router.navigate({ to: "/login", search: { redirect: current } })
  }
})

setTwoFactorSetupHandler(() => {
  queryClient.setQueryData(
    meQuery.queryKey,
    (me) => me && { ...me, twoFactorSetup: true }
  )
  const { href, pathname } = router.state.location
  if (pathname !== "/two-factor")
    void router.navigate({ to: "/two-factor", search: { redirect: href } })
})

declare module "@tanstack/react-router" {
  interface Register {
    router: typeof router
  }
}

applyTvClass()
void detectXbox()

createRoot(document.getElementById("root")!).render(
  <StrictMode>
    <ThemeProvider>
      <QueryClientProvider client={queryClient}>
        <TooltipProvider delay={300}>
          <RouterProvider router={router} />
          <Toaster
            position="bottom-right"
            // A notice at the top stays under the top bar.
            offset={{ top: "3rem" }}
            mobileOffset={{ top: "calc(env(safe-area-inset-top) + 3rem)" }}
          />
        </TooltipProvider>
      </QueryClientProvider>
    </ThemeProvider>
  </StrictMode>
)
