import {
  Outlet,
  createFileRoute,
  redirect,
  useMatches,
} from "@tanstack/react-router"
import { meQuery, setupStatusQuery } from "@/api/session"
import { AppSidebar } from "@/components/layout/app-sidebar"
import { useLiveScanResults } from "@/components/library/use-scans"
import { TopBar } from "@/components/layout/top-bar"
import { PlayerBar } from "@/components/audio/player-bar"
import { MusicPlayerProvider } from "@/components/music/music-player"
import { PlaylistActionsProvider } from "@/components/music/playlists"
import { RadioPlayerProvider } from "@/components/radio/radio-player"
import { TvNav } from "@/components/tv/tv-nav"
import { SidebarInset, SidebarProvider } from "@/components/ui/sidebar"
import { isSettingUp } from "@/lib/setup-progress"
import { useTv } from "@/lib/tv/tv-mode"

/** Authenticated app shell. Unauthenticated visitors go to /setup (first run) or /login. */
export const Route = createFileRoute("/_app")({
  beforeLoad: async ({ context, location }) => {
    const me = await context.queryClient.ensureQueryData(meQuery)
    if (!me) {
      const status = await context.queryClient.ensureQueryData(setupStatusQuery)
      if (!status.isSetupComplete) throw redirect({ to: "/setup" })
      throw redirect({ to: "/login", search: { redirect: location.href } })
    }
    if (me.twoFactorSetup)
      throw redirect({ to: "/two-factor", search: { redirect: location.href } })
    if (isSettingUp(me.id)) throw redirect({ to: "/setup" })
    return { me }
  },
  component: AppLayout,
})

declare module "@tanstack/react-router" {
  interface StaticDataRouteOption {
    /** The page fills the screen without the sidebar and top bar (the player). */
    fullscreen?: boolean
  }
}

function AppLayout() {
  const fullscreen = useMatches({
    select: (matches) => matches.some((m) => m.staticData?.fullscreen),
  })
  const tv = useTv()
  useLiveScanResults()
  // The radio's and music's <audio> live above both branches, so opening a film or a TV channel doesn't remount them.
  return (
    <RadioPlayerProvider>
      <MusicPlayerProvider>
        <PlaylistActionsProvider>
          {fullscreen ? (
            <Outlet />
          ) : tv ? (
            // The TV layout (M20): tabs on top instead of the sidebar and top bar, the same height (2.5rem), so the
            // pages' full-height sizes hold. Xbox has its own overscan border setting, so the edges stay usable.
            <div className="flex min-h-svh flex-col">
              <TvNav />
              <main className="min-h-0 min-w-0 flex-1 md:pr-(--lyrics-panel-w)">
                <Outlet />
              </main>
              <PlayerBar />
            </div>
          ) : (
            <SidebarProvider>
              <AppSidebar />
              <SidebarInset className="min-w-0 pr-[env(safe-area-inset-right)] pl-[env(safe-area-inset-left)]">
                <TopBar />
                {/* The lyrics panel (music's) sits on the right: the page makes room for it. */}
                <div className="min-h-0 flex-1 md:pr-(--lyrics-panel-w)">
                  <Outlet />
                </div>
                <PlayerBar />
              </SidebarInset>
            </SidebarProvider>
          )}
        </PlaylistActionsProvider>
      </MusicPlayerProvider>
    </RadioPlayerProvider>
  )
}
