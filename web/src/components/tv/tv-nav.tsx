import { useEffect, useLayoutEffect, useRef, useState } from "react"
import { useQuery } from "@tanstack/react-query"
import { Link, useLocation, useNavigate } from "@tanstack/react-router"
import { $api } from "@/api/client"
import { navigationQuery } from "@/api/queries"
import { Banner, LogoMark, ServerName } from "@/components/layout/logo"
import { SearchCommand } from "@/components/layout/search-command"
import { UserMenu } from "@/components/layout/user-menu"
import { ButtonGlyph } from "@/components/tv/button-glyph"
import { TAB_STEP_EVENT } from "@/components/tv/tv-input"
import { whoosh } from "@/lib/tv/sounds"
import { cn } from "@/lib/utils"

type Tab = {
  key: string
  label: string
  link:
    | { to: "/" | "/live-tv" | "/radio" }
    | { to: "/libraries/$libraryId"; params: { libraryId: string } }
}

/**
 * The TV layout's navigation (M20, in place of the sidebar and top bar): tabs along the top for Home, each library in
 * the admin's order, Live TV and Radio when there's something there, then Search and the person's menu. Out of the
 * D-pad's way (pressing up through a page never lands here): LB/RB step through the tabs from anywhere, Y opens
 * Search, and the person's menu is the toolbars' last stop (a left stick click, then → or ↑; on a page without
 * toolbars, the click goes straight to it), so it's reachable without a cursor, as in the Xbox app.
 */
export function TvNav() {
  const { pathname } = useLocation()
  const navigate = useNavigate()
  const libraries = $api.useQuery("get", "/api/libraries")
  const navigation = useQuery(navigationQuery())

  const tabs: Tab[] = [
    { key: "/", label: "Home", link: { to: "/" } },
    ...(libraries.data ?? []).map((l): Tab => ({
      key: `/libraries/${l.id}`,
      label: l.name,
      link: { to: "/libraries/$libraryId", params: { libraryId: l.id } },
    })),
    ...(navigation.data?.liveTv
      ? [{ key: "/live-tv", label: "Live TV", link: { to: "/live-tv" } } as Tab]
      : []),
    ...(navigation.data?.radio
      ? [{ key: "/radio", label: "Radio", link: { to: "/radio" } } as Tab]
      : []),
  ]
  const current = tabs.findIndex((t) =>
    t.key === "/"
      ? pathname === "/"
      : pathname === t.key || pathname.startsWith(`${t.key}/`)
  )

  useEffect(() => {
    const onStep = (e: Event) => {
      const step = (e as CustomEvent<number>).detail
      const next =
        tabs[(Math.max(0, current) + step + tabs.length) % tabs.length]
      if (!next) return
      if (tabs.indexOf(next) !== current) whoosh(step > 0 ? 1 : -1)
      void navigate(next.link)
    }
    window.addEventListener(TAB_STEP_EVENT, onStep)
    return () => window.removeEventListener(TAB_STEP_EVENT, onStep)
  })

  // The current tab's underline: a pill under its text that slides to the next tab (≤ 150 ms, the app's motion limit).
  const nav = useRef<HTMLElement>(null)
  const [pill, setPill] = useState<{
    left: number
    width: number
    moves: boolean
  } | null>(null)
  useLayoutEffect(() => {
    const el = nav.current
    if (!el) return
    const place = () => {
      const tab = el.querySelector<HTMLElement>("[data-tv-current]")
      if (!tab) {
        setPill(null)
        return
      }
      const pad = parseFloat(getComputedStyle(tab).paddingLeft) || 0
      // The first placement doesn't slide in from anywhere.
      setPill((last) => ({
        left: tab.offsetLeft + pad,
        width: tab.offsetWidth - pad * 2,
        moves: last !== null,
      }))
    }
    place()
    const observer = new ResizeObserver(place)
    observer.observe(el)
    return () => observer.disconnect()
  }, [current, tabs.length])

  return (
    <header
      data-tv-skip
      className="sticky top-0 z-20 flex h-10 shrink-0 items-center gap-1 bg-background/90 px-4 backdrop-blur"
    >
      <Banner className="mr-3 h-7 max-w-40 shrink-0 object-left">
        <LogoMark className="mr-1.5 size-5" />
        <ServerName className="mr-3 h-5 max-w-40" />
      </Banner>
      <ButtonGlyph button="LB" />
      <nav
        ref={nav}
        aria-label="Main"
        className="relative flex min-w-0 flex-1 [scrollbar-width:none] items-center gap-1 overflow-x-auto px-1.5 py-1.5 [&::-webkit-scrollbar]:hidden"
      >
        {tabs.map((tab, i) => (
          <Link
            key={tab.key}
            {...tab.link}
            data-tv-current={i === current || undefined}
            aria-current={i === current ? "page" : undefined}
            className={cn(
              "shrink-0 rounded-md px-3 py-1 text-sm font-medium whitespace-nowrap text-muted-foreground transition-colors",
              i === current && "text-foreground"
            )}
          >
            {tab.label}
          </Link>
        ))}
        {pill && (
          <span
            aria-hidden
            className={cn(
              "pointer-events-none absolute bottom-0.5 left-0 h-[0.2rem] rounded-full bg-amber-600",
              pill.moves && "transition-[transform,width] duration-150 ease-out"
            )}
            style={{
              width: pill.width,
              transform: `translateX(${pill.left}px)`,
            }}
          />
        )}
      </nav>
      <ButtonGlyph button="RB" className="mr-2" />
      <SearchCommand tab />
      <div data-tv-toolbar="menu" className="flex">
        <UserMenu />
      </div>
    </header>
  )
}
