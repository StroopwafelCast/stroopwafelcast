import { useEffect } from "react"
import type { MediaSessionOwner } from "./media-session"

/**
 * The browser tab while the radio or music plays: what's on in its title (the station, or the song and its artists)
 * and its picture (the station's logo, the album's cover) as the tab's icon. Like the lock screen, only the one who
 * set it puts the app's own back, so music starting (which stops the radio) keeps its own.
 */
let appTitle = "StroopwafelCast"
let appIcon = "/favicon.png"

let owner: MediaSessionOwner | null = null
let shown: { title: string; icon: string | null } | null = null

/** The app's own title and icon: the server's name and icon (lib/branding.ts). What plays stays in the tab. */
export function setAppTab(title: string, icon: string) {
  appTitle = title
  appIcon = icon
  document.title = shown ? `${shown.title} · ${title}` : title
  setIcon(shown?.icon ?? icon)
}

function setIcon(href: string) {
  const link = document.querySelector<HTMLLinkElement>('link[rel="icon"]')
  if (!link || link.getAttribute("href") === href) return
  // The app's own is a PNG; artwork comes as whatever the image endpoint sends.
  if (href === appIcon) link.type = "image/png"
  else link.removeAttribute("type")
  link.href = href
}

export function showInTab(
  who: MediaSessionOwner,
  title: string,
  icon: string | null
) {
  owner = who
  shown = { title, icon }
  document.title = `${title} · ${appTitle}`
  setIcon(icon ?? appIcon)
}

export function clearTab(who: MediaSessionOwner) {
  if (owner !== who) return
  owner = null
  shown = null
  document.title = appTitle
  setIcon(appIcon)
}

/** Shows `what` in the tab while it's given (playing), and the app's own title and icon once it isn't. */
export function useTab(
  who: MediaSessionOwner,
  what: { title: string; icon: string | null } | null
) {
  const title = what?.title ?? null
  const icon = what?.icon ?? null
  useEffect(() => {
    if (title === null) clearTab(who)
    else showInTab(who, title, icon)
  }, [who, title, icon])
  useEffect(() => () => clearTab(who), [who])
}
