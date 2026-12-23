import { useEffect, useState } from "react"
import { useQuery } from "@tanstack/react-query"
import { Link, useLocation, useRouter } from "@tanstack/react-router"
import { $api } from "@/api/client"
import { navigationQuery } from "@/api/queries"
import { Icon } from "@/components/icon"
import { Banner, LogoMark, ServerName } from "@/components/layout/logo"
import {
  Sidebar,
  SidebarContent,
  SidebarGroup,
  SidebarGroupContent,
  SidebarGroupLabel,
  SidebarHeader,
  SidebarMenu,
  SidebarMenuAction,
  SidebarMenuButton,
  SidebarMenuItem,
  SidebarMenuSkeleton,
  SidebarMenuSub,
  SidebarMenuSubButton,
  SidebarMenuSubItem,
  SidebarRail,
  useSidebar,
} from "@/components/ui/sidebar"
import {
  AlertIcon,
  ChevronRightIcon,
  HomeIcon,
  KitchenSinkIcon,
  LiveTvIcon,
  MoviesIcon,
  MusicIcon,
  RadioIcon,
  SettingsIcon,
  ShowsIcon,
} from "@/lib/icons"
import { useMe } from "@/lib/use-me"
import { PRODUCT_NAME, useBranding } from "@/lib/branding"
import { cn } from "@/lib/utils"

/** Libraries whose entries (Collections for films, Unplayed, Genres) are open in the sidebar, per device. */
const OPEN_KEY = "stroopwafelcast.sidebar.open"
function storedOpen(): string[] {
  try {
    const value: unknown = JSON.parse(localStorage.getItem(OPEN_KEY) ?? "[]")
    return Array.isArray(value)
      ? value.filter((v) => typeof v === "string")
      : []
  } catch {
    return []
  }
}

function useOpenLibraries() {
  const [open, setOpen] = useState(storedOpen)
  const toggle = (id: string) =>
    setOpen((all) => {
      const next = all.includes(id) ? all.filter((x) => x !== id) : [...all, id]
      try {
        localStorage.setItem(OPEN_KEY, JSON.stringify(next))
      } catch {
        // Private mode: open for this visit only.
      }
      return next
    })
  return { open, toggle }
}

export function AppSidebar() {
  const me = useMe()
  const branding = useBranding()
  const { pathname, search } = useLocation()
  const openLibraries = useOpenLibraries()
  // Polled so a library folder going offline or coming back (the server checks every 15 s) shows up here.
  const libraries = $api.useQuery("get", "/api/libraries", undefined, {
    refetchInterval: 30_000,
  })
  // Live TV and Radio only when there's something to watch or listen to.
  const navigation = useQuery(navigationQuery())

  // On phones the sidebar is a drawer over the page: any navigation (a link here, search, Back) closes it.
  const router = useRouter()
  const { setOpenMobile } = useSidebar()
  useEffect(
    () => router.subscribe("onBeforeNavigate", () => setOpenMobile(false)),
    [router, setOpenMobile]
  )

  const isActive = (to: string, exact = false) =>
    exact ? pathname === to : pathname === to || pathname.startsWith(`${to}/`)

  return (
    <Sidebar collapsible="icon">
      <SidebarHeader>
        <SidebarMenu>
          <SidebarMenuItem>
            <SidebarMenuButton
              size="lg"
              render={
                <Link
                  to="/"
                  aria-label={`${branding.name ?? PRODUCT_NAME}, home`}
                />
              }
              className="group-data-[collapsible=icon]:justify-center"
            >
              {branding.banner && (
                <Banner className="h-9 max-w-full object-left group-data-[collapsible=icon]:hidden">
                  {null}
                </Banner>
              )}
              <LogoMark
                className={cn(
                  branding.banner &&
                    "hidden group-data-[collapsible=icon]:block"
                )}
              />
              {!branding.banner && (
                <ServerName className="group-data-[collapsible=icon]:hidden" />
              )}
            </SidebarMenuButton>
          </SidebarMenuItem>
        </SidebarMenu>
      </SidebarHeader>

      <SidebarContent>
        <SidebarGroup>
          <SidebarGroupContent>
            <SidebarMenu>
              <SidebarMenuItem>
                <SidebarMenuButton
                  render={<Link to="/" />}
                  isActive={isActive("/", true)}
                  tooltip="Home"
                >
                  <Icon icon={HomeIcon} />
                  <span>Home</span>
                </SidebarMenuButton>
              </SidebarMenuItem>
            </SidebarMenu>
          </SidebarGroupContent>
        </SidebarGroup>

        <SidebarGroup>
          <SidebarGroupLabel>Libraries</SidebarGroupLabel>
          <SidebarGroupContent>
            <SidebarMenu>
              {libraries.isPending &&
                Array.from({ length: 2 }, (_, i) => (
                  <SidebarMenuItem key={i}>
                    <SidebarMenuSkeleton showIcon />
                  </SidebarMenuItem>
                ))}
              {libraries.data?.map((library) => {
                const to = `/libraries/${library.id}`
                const offline = library.folders.filter((f) => f.isOffline)
                const offlineText =
                  offline.length === 0
                    ? null
                    : offline.length === library.folders.length
                      ? "Offline: the library's folder can't be reached"
                      : `Partly offline: ${offline.length} of ${library.folders.length} folders can't be reached`
                // Collections are films only; music has artists and songs instead of unplayed and genres.
                const movies = library.type === "Movies"
                const isMusic = library.type === "Music"
                // A library's own entries: open and closed only with the chevron.
                const here = pathname === to
                const view = here
                  ? (search as { view?: string }).view
                  : undefined
                const unplayed =
                  here && (search as { played?: string }).played === "unplayed"
                const genres = pathname === `${to}/genres`
                const sub =
                  view === "collections" ||
                  view === "artists" ||
                  view === "songs" ||
                  unplayed ||
                  genres
                const open = openLibraries.open.includes(library.id)
                return (
                  <SidebarMenuItem key={library.id}>
                    <SidebarMenuButton
                      render={
                        <Link
                          to="/libraries/$libraryId"
                          params={{ libraryId: library.id }}
                        />
                      }
                      // On one of its entries, that entry is highlighted; closed, the library is.
                      isActive={isActive(to) && !(sub && open)}
                      tooltip={library.name}
                    >
                      <Icon
                        icon={
                          library.type === "Shows"
                            ? ShowsIcon
                            : isMusic
                              ? MusicIcon
                              : MoviesIcon
                        }
                      />
                      <span className="truncate">{library.name}</span>
                      {offlineText && (
                        <span
                          className="ml-auto flex shrink-0 text-amber-600 dark:text-amber-400"
                          title={offlineText}
                          data-testid="library-offline"
                        >
                          <Icon icon={AlertIcon} />
                          <span className="sr-only">{offlineText}</span>
                        </span>
                      )}
                    </SidebarMenuButton>
                    <SidebarMenuAction
                      aria-label={`${open ? "Hide" : "Show"} ${library.name}'s ${isMusic ? "playlists, artists and songs" : `${movies ? "collections, " : ""}unplayed and genres`}`}
                      aria-expanded={open}
                      onClick={() => openLibraries.toggle(library.id)}
                      data-testid="library-toggle"
                    >
                      <Icon
                        icon={ChevronRightIcon}
                        className={cn(open && "rotate-90")}
                      />
                    </SidebarMenuAction>
                    {open && isMusic && (
                      <SidebarMenuSub>
                        <SidebarMenuSubItem>
                          <SidebarMenuSubButton
                            render={<Link to="/music/playlists" />}
                            isActive={pathname.startsWith("/music/playlists")}
                          >
                            <span>Playlists</span>
                          </SidebarMenuSubButton>
                        </SidebarMenuSubItem>
                        {(["artists", "songs"] as const).map((v) => (
                          <SidebarMenuSubItem key={v}>
                            <SidebarMenuSubButton
                              render={
                                <Link
                                  to="/libraries/$libraryId"
                                  params={{ libraryId: library.id }}
                                  search={{ view: v }}
                                />
                              }
                              isActive={view === v}
                            >
                              <span>
                                {v === "artists" ? "Artists" : "Songs"}
                              </span>
                            </SidebarMenuSubButton>
                          </SidebarMenuSubItem>
                        ))}
                      </SidebarMenuSub>
                    )}
                    {open && !isMusic && (
                      <SidebarMenuSub>
                        {movies && (
                          <SidebarMenuSubItem>
                            <SidebarMenuSubButton
                              render={
                                <Link
                                  to="/libraries/$libraryId"
                                  params={{ libraryId: library.id }}
                                  search={{ view: "collections" }}
                                />
                              }
                              isActive={view === "collections"}
                            >
                              <span>Collections</span>
                            </SidebarMenuSubButton>
                          </SidebarMenuSubItem>
                        )}
                        <SidebarMenuSubItem>
                          <SidebarMenuSubButton
                            render={
                              <Link
                                to="/libraries/$libraryId"
                                params={{ libraryId: library.id }}
                                search={{ played: "unplayed" }}
                              />
                            }
                            isActive={unplayed && view !== "collections"}
                          >
                            <span>Unplayed</span>
                          </SidebarMenuSubButton>
                        </SidebarMenuSubItem>
                        <SidebarMenuSubItem>
                          <SidebarMenuSubButton
                            render={
                              <Link
                                to="/libraries/$libraryId/genres"
                                params={{ libraryId: library.id }}
                              />
                            }
                            isActive={genres}
                          >
                            <span>Genres</span>
                          </SidebarMenuSubButton>
                        </SidebarMenuSubItem>
                      </SidebarMenuSub>
                    )}
                  </SidebarMenuItem>
                )
              })}
              {libraries.data?.length === 0 && (
                <li className="px-2 py-1 text-xs text-muted-foreground group-data-[collapsible=icon]:hidden">
                  No libraries yet
                </li>
              )}
              {navigation.data?.liveTv && (
                <SidebarMenuItem>
                  <SidebarMenuButton
                    render={<Link to="/live-tv" />}
                    isActive={isActive("/live-tv")}
                    tooltip="Live TV"
                  >
                    <Icon icon={LiveTvIcon} />
                    <span>Live TV</span>
                  </SidebarMenuButton>
                </SidebarMenuItem>
              )}
              {navigation.data?.radio && (
                <SidebarMenuItem>
                  <SidebarMenuButton
                    render={<Link to="/radio" />}
                    isActive={isActive("/radio")}
                    tooltip="Radio"
                  >
                    <Icon icon={RadioIcon} />
                    <span>Radio</span>
                  </SidebarMenuButton>
                </SidebarMenuItem>
              )}
            </SidebarMenu>
          </SidebarGroupContent>
        </SidebarGroup>

        {me.isAdmin && (
          <SidebarGroup className="mt-auto">
            <SidebarGroupLabel>Server</SidebarGroupLabel>
            <SidebarGroupContent>
              <SidebarMenu>
                <SidebarMenuItem>
                  <SidebarMenuButton
                    render={<Link to="/admin" />}
                    isActive={isActive("/admin")}
                    tooltip="Administration"
                  >
                    <Icon icon={SettingsIcon} />
                    <span>Administration</span>
                  </SidebarMenuButton>
                </SidebarMenuItem>
                {import.meta.env.DEV && (
                  <SidebarMenuItem>
                    <SidebarMenuButton
                      render={<Link to="/dev/kitchen-sink" />}
                      isActive={isActive("/dev/kitchen-sink")}
                      tooltip="Kitchen sink"
                    >
                      <Icon icon={KitchenSinkIcon} />
                      <span>Kitchen sink</span>
                    </SidebarMenuButton>
                  </SidebarMenuItem>
                )}
              </SidebarMenu>
            </SidebarGroupContent>
          </SidebarGroup>
        )}
      </SidebarContent>
      <SidebarRail />
    </Sidebar>
  )
}
