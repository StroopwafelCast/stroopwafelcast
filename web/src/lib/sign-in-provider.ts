/**
 * The sign-in providers the settings know (docs/sign-in-provider.md). They differ here only in what an administrator
 * types: the server gets the issuer they make of it, and finds the rest itself.
 */
export type Preset = {
  id: string
  label: string
  /** An example of the address to type. */
  address: string
  /** What else the issuer needs, and what stands between it and the address. */
  part?: { label: string; path: string; end: string; initial: string }
}

export const PRESETS: Preset[] = [
  {
    id: "authentik",
    label: "Authentik",
    address: "https://auth.example.com",
    part: {
      label: "Application slug",
      path: "/application/o/",
      end: "/",
      initial: "stroopwafelcast",
    },
  },
  { id: "authelia", label: "Authelia", address: "https://auth.example.com" },
  {
    id: "keycloak",
    label: "Keycloak",
    address: "https://keycloak.example.com",
    part: { label: "Realm", path: "/realms/", end: "", initial: "" },
  },
  { id: "pocket-id", label: "Pocket ID", address: "https://id.example.com" },
  { id: "other", label: "Other", address: "https://id.example.com" },
]

export const presetOf = (id: string) =>
  PRESETS.find((p) => p.id === id) ?? PRESETS[PRESETS.length - 1]

/** "auth.example.com/" → "https://auth.example.com" */
function cleanAddress(typed: string) {
  const address = typed.trim().replace(/\/+$/, "")
  return !address || /^https?:\/\//i.test(address)
    ? address
    : `https://${address}`
}

/** The issuer of what was typed. A pasted issuer stays as it is. */
export function issuerOf(preset: Preset, address: string, part: string) {
  // Authentik and others show the whole configuration address to copy.
  const clean = cleanAddress(
    address.trim().replace(/\/?\.well-known\/openid-configuration$/, "")
  )
  if (!preset.part || !clean || clean.includes(preset.part.path)) return clean
  return `${clean}${preset.part.path}${encodeURIComponent(part.trim())}${preset.part.end}`
}

/** What to show in the fields for a saved issuer. */
export function partsOf(preset: Preset, issuer: string) {
  const at = preset.part ? issuer.lastIndexOf(preset.part.path) : -1
  if (!preset.part || at < 0)
    return { address: issuer, part: preset.part?.initial ?? "" }
  return {
    address: issuer.slice(0, at),
    part: decodeURIComponent(
      issuer.slice(at + preset.part.path.length).replace(/\/$/, "")
    ),
  }
}

/** The address the provider sends people back to: this server as this browser opens it. */
export const redirectUrl = () =>
  `${window.location.origin}/api/auth/provider/callback`

/** What the server says after coming back from the provider (`?provider=`), for the sign-in page. */
export function signInProblem(result: string | undefined, provider: string) {
  switch (result) {
    case undefined:
      return null
    case "not-linked":
      return `Your ${provider} account isn't linked to anyone here. If you have a password, sign in with it and link ${provider} in Account → Password.`
    case "at-home":
      return "Administrators can only sign in at home."
    case "denied":
      return `${provider} didn't allow it.`
    case "expired":
      return "That took too long. Try again."
    default:
      return `Signing in with ${provider} failed. An administrator finds the reason in the log.`
  }
}

/** The same after linking, for a notice: whether it worked, and what to say. */
export function linkResult(result: string): { ok: boolean; text: string } {
  switch (result) {
    case "linked":
      return { ok: true, text: "Account linked" }
    case "taken":
      return { ok: false, text: "That account is linked to someone else here" }
    case "denied":
      return { ok: false, text: "The provider didn't allow it" }
    case "expired":
      return { ok: false, text: "That took too long. Try again" }
    default:
      return { ok: false, text: "Linking failed" }
  }
}
