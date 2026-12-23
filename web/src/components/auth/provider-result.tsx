import { useEffect } from "react"
import { toast } from "sonner"
import { linkResult } from "@/lib/sign-in-provider"

// Read once, before the router tidies the address up. The sign-in page shows its own.
const result = window.location.pathname.startsWith("/login")
  ? null
  : new URLSearchParams(window.location.search).get("provider")
let told = false

/** After linking one's account to the sign-in provider, the page opens again with `?provider=`: a notice says how it went. */
export function ProviderResult() {
  useEffect(() => {
    if (!result || told) return
    told = true
    const { ok, text } = linkResult(result)
    // Once the notices are there.
    setTimeout(() => (ok ? toast.success(text) : toast.error(text)))
    const url = new URL(window.location.href)
    if (!url.searchParams.has("provider")) return
    url.searchParams.delete("provider")
    window.history.replaceState(window.history.state, "", url)
  }, [])
  return null
}
