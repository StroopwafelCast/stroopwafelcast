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

/** Where a phone approves the code: this device's own address, `/link?code=…` (what the QR holds). */
export function linkUrl(origin: string, code: string) {
  return `${origin}/link?code=${code}`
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
