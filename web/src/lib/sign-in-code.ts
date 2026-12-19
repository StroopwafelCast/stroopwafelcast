import { encode } from "uqr"

/**
 * Sign in with a code (docs/sign-in-with-a-code.md): the server's codes as typed and shown, and the QR a phone scans
 * to approve one. Matches the server's `SignInCodes` (6 characters, no 0/O, 1/I/L).
 */
export const CODE_LENGTH = 6
const ALPHABET = "ABCDEFGHJKMNPQRSTUVWXYZ23456789"

/** "k7m-4qx" → "K7M4QX"; null when it can't be a code. */
export function normalizeCode(typed: string): string | null {
  const code = typed.replace(/[^0-9a-z]/gi, "").toUpperCase()
  return code.length === CODE_LENGTH &&
    [...code].every((c) => ALPHABET.includes(c))
    ? code
    : null
}

/** "K7M4QX" → "K7M-4QX", as shown. */
export function formatCode(code: string) {
  return code.length === CODE_LENGTH
    ? `${code.slice(0, 3)}-${code.slice(3)}`
    : code
}

/**
 * The code field's text after a change: capitals, with the dash put in after the third character. `before` is the text
 * it had: with Backspace the dash goes too, or it would come back at once. A whole code takes no more characters.
 */
export function typeCode(typed: string, before: string) {
  let code = typed.replace(/[^0-9a-z]/gi, "").toUpperCase()
  if (code.length > CODE_LENGTH) {
    if (before.replace("-", "").length === CODE_LENGTH) return before
    code = code.slice(0, CODE_LENGTH)
  }
  const dash = typed.length < before.length ? code.length > 3 : code.length >= 3
  return dash ? `${code.slice(0, 3)}-${code.slice(3)}` : code
}

/** Where a phone approves the code: this device's own address, `/link?code=…` (what the QR holds). */
export function linkUrl(origin: string, code: string) {
  return `${origin}/link?code=${code}`
}

/** The phone app's package on Android (StroopwafelCast/stroopwafelcast-app). */
const APP_PACKAGE = "org.stroopwafelcast.app"

/**
 * The code opened in the phone app on Android (its `stroopwafelcast://link?code=…`), as an intent link: the browser
 * opens the app when it's installed and otherwise stays on `fallback`, this page.
 */
export function appLink(code: string, fallback: string) {
  return `intent://link?code=${code}#Intent;scheme=stroopwafelcast;package=${APP_PACKAGE};S.browser_fallback_url=${encodeURIComponent(fallback)};end`
}

/** The code in the page asked for before signing in, when that's `/link?code=…` from a TV's QR. */
export function codeOfRedirect(path: string | undefined): string | null {
  if (!path?.startsWith("/link?")) return null
  return normalizeCode(
    new URLSearchParams(path.slice("/link?".length)).get("code") ?? ""
  )
}

/**
 * A QR code as one SVG path in a `size`×`size` box: a 1×1 square per dark module, the quiet zone (2 modules) included.
 */
export function qrPath(text: string): { path: string; size: number } {
  const { data, size } = encode(text, { ecc: "M", border: 2 })
  let path = ""
  data.forEach((row, y) =>
    row.forEach((dark, x) => {
      if (dark) path += `M${x} ${y}h1v1h-1z`
    })
  )
  return { path, size }
}
