/** The server's problem type (its `TwoFactor`, docs/two-factor.md). */
export const CODE_PROBLEM = "urn:stroopwafelcast:two-factor-code"

/** An `ApiError` of a sign-in with the right password that needs a code (or a right one). */
export const needsCode = (error: unknown) =>
  (error as { problem?: { type?: string | null } } | null)?.problem?.type ===
  CODE_PROBLEM

/** What a code field keeps while typing: the six digits of the app, or a recovery code's letters and digits. */
export const cleanCode = (typed: string, recovery: boolean) =>
  recovery
    ? typed.toUpperCase().slice(0, 14)
    : typed.replace(/\D/g, "").slice(0, 6)
