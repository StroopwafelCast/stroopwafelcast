import type { QueryClient } from "@tanstack/react-query"
import {
  Link,
  Outlet,
  createRootRouteWithContext,
  type ErrorComponentProps,
} from "@tanstack/react-router"
import { ProviderResult } from "@/components/auth/provider-result"
import { TvInput } from "@/components/tv/tv-input"
import { Button } from "@/components/ui/button"
import { BrandingHead } from "@/lib/branding"

export interface RouterContext {
  queryClient: QueryClient
}

export const Route = createRootRouteWithContext<RouterContext>()({
  component: Root,
  notFoundComponent: NotFound,
  errorComponent: RootError,
})

/** Every page, with TV mode's controller and remote input (it does nothing outside TV mode). */
function Root() {
  return (
    <>
      <TvInput />
      <BrandingHead />
      <ProviderResult />
      <Outlet />
    </>
  )
}

function RootError({ error, reset }: ErrorComponentProps) {
  return (
    <div className="flex min-h-svh flex-col items-center justify-center gap-3 p-4 text-center">
      <p className="text-sm font-medium">Something went wrong</p>
      <pre className="max-w-xl overflow-auto rounded-md bg-muted p-2 text-left text-xs text-muted-foreground">
        {error instanceof Error ? error.message : String(error)}
      </pre>
      <div className="flex gap-2">
        <Button variant="outline" onClick={reset}>
          Try again
        </Button>
        <Button variant="ghost" onClick={() => window.location.reload()}>
          Reload
        </Button>
      </div>
    </div>
  )
}

function NotFound() {
  return (
    <div className="flex min-h-svh flex-col items-center justify-center gap-3 text-center">
      <p className="text-sm font-medium">Page not found</p>
      <Button variant="outline" render={<Link to="/" />}>
        Go home
      </Button>
    </div>
  )
}
