import { useEffect } from "react"
import { useQuery } from "@tanstack/react-query"
import { $api, type Schemas } from "@/api/client"
import { setAppTab } from "@/components/audio/tab"

/** The server's own name, icon and banner (docs/branding.md); null is StroopwafelCast's own. */
export type Branding = Schemas["BrandingResponse"]

export const PRODUCT_NAME = "StroopwafelCast"
const KEY = "stroopwafelcast.branding"

/** What this browser saw last, so the product's own logo doesn't flash by at each start. */
function remembered(): Branding | undefined {
  try {
    return JSON.parse(localStorage.getItem(KEY) ?? "null") ?? undefined
  } catch {
    return undefined
  }
}
const atStart = remembered()

export function brandingQuery() {
  return $api.queryOptions("get", "/api/branding", undefined, {
    staleTime: 5 * 60_000,
  })
}

export const iconUrl = (version: string) => `/api/branding/icon?v=${version}`
export const bannerUrl = (version: string) =>
  `/api/branding/banner?v=${version}`

export function useBranding() {
  const { data } = useQuery({ ...brandingQuery(), placeholderData: atStart })
  return {
    name: data?.name ?? null,
    icon: data?.icon ? iconUrl(data.icon) : null,
    banner: data?.banner ? bannerUrl(data.banner) : null,
  }
}

function setHref(rel: string, href: string) {
  document
    .querySelector<HTMLLinkElement>(`link[rel="${rel}"]`)
    ?.setAttribute("href", href)
}

/** Gives the page the server's name and icon: the browser tab, and what a phone puts on its home screen. */
export function BrandingHead() {
  const { data } = useQuery(brandingQuery())
  const { name, icon } = useBranding()
  useEffect(() => {
    if (!data) return
    try {
      localStorage.setItem(KEY, JSON.stringify(data))
    } catch {
      // Private windows and full storage: the logo shows a moment later.
    }
  }, [data])
  useEffect(() => {
    setAppTab(name ?? PRODUCT_NAME, icon ?? "/favicon.png")
    document
      .querySelector('meta[name="apple-mobile-web-app-title"]')
      ?.setAttribute("content", name ?? PRODUCT_NAME)
    setHref("apple-touch-icon", icon ?? "/apple-touch-icon.png")
    setHref(
      "manifest",
      name || icon
        ? "/api/branding/manifest.webmanifest"
        : "/manifest.webmanifest"
    )
  }, [name, icon])
  return null
}
