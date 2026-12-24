import createFetchClient, { type Middleware } from "openapi-fetch"
import createClient from "openapi-react-query"
import type { components, paths } from "./schema"

export type Schemas = components["schemas"]
export type Me = Schemas["MeResponse"]
export type UserAccount = Schemas["UserResponse"]
export type Library = Schemas["LibraryResponse"]
export type LibraryType = Schemas["LibraryType"]
export type ItemSummary = Schemas["ItemSummary"]
export type ItemDetail = Schemas["ItemDetail"]
export type ItemKind = Schemas["ItemKind"]
export type ImageRef = Schemas["ImageRef"]
// NonNullable: the OpenAPI generator adds null to an enum's own schema when it first meets it as a nullable property.
export type Playability = NonNullable<Schemas["Playability"]>
export type ScanSnapshot = Schemas["ScanSnapshot"]
export type WatchWait = Schemas["WatchWait"]
export type Issue = Schemas["IssueResponse"]
export type IdentifyCandidate = Schemas["IdentifyCandidateResponse"]
export type Credit = Schemas["CreditResponse"]
export type TmdbStatus = Schemas["TmdbStatusResponse"]
export type LiveChannel = Schemas["LiveChannel"]
export type RadioStation = Schemas["RadioStationSummary"]
export type AlbumSummary = Schemas["AlbumSummary"]
export type ArtistSummary = Schemas["ArtistSummary"]
export type TrackSummary = Schemas["TrackSummary"]
export type AlbumType = Schemas["AlbumType"]
export type PlaylistSummary = Schemas["PlaylistSummary"]
export type AdminRadioStation = Schemas["AdminRadioStation"]
export type RadioTuner = Schemas["RadioTunerResponse"]
export type TunerFoundChannel = Schemas["TunerFoundChannel"]
export type RadioFoundStation = Schemas["RadioFoundStation"]
export type AntennaBand = Schemas["AntennaBand"]
export type ProgrammeSummary = Schemas["ProgrammeSummary"]
export type GuideProgramme = Schemas["GuideProgramme"]
export type Recording = Schemas["RecordingResponse"]
export type RecorderSettings = Schemas["RecorderSettingsResponse"]
export type BrowseListing = Schemas["BrowseResponse"]
export type BrowseEntry = Schemas["BrowseEntryResponse"]
export type BrowsePlace = Schemas["BrowsePlaceResponse"]
export type RecordingRule = Schemas["RecordingRuleResponse"]
export type LivePlayInfo = Schemas["LivePlayInfo"]
export type LivePlaylist = Schemas["PlaylistResponse"]
export type LiveGuideSource = Schemas["GuideSourceResponse"]
export type GroupCount = Schemas["GroupCount"]
export type XtreamAccount = Schemas["XtreamAccountResponse"]
export type SourceCheckResult = Schemas["CheckSourceResponse"]
export type AdminChannel = Schemas["AdminChannel"]
export type LiveTuner = Schemas["TunerSourceResponse"]
export type TunerDevice = Schemas["TunerDeviceResponse"]

/** Required on state-changing requests (server-side CSRF guard). Harmless on GETs. */
const csrfHeader: Middleware = {
  onRequest({ request }) {
    request.headers.set("X-StroopwafelCast-Request", "1")
    return request
  },
}

let onUnauthorized: (() => void) | null = null

/** Registered by the router: a 401 on any data request sends the user to the login page. */
export function setUnauthorizedHandler(handler: () => void) {
  onUnauthorized = handler
}

const unauthorized: Middleware = {
  onResponse({ request, response }) {
    const path = new URL(request.url).pathname
    if (
      response.status === 401 &&
      !path.startsWith("/api/auth/") &&
      !path.startsWith("/api/setup")
    ) {
      onUnauthorized?.()
    }
    return response
  },
}

let onTwoFactorSetup: (() => void) | null = null

/** Registered by the router: the server requires two-factor authentication now, and this person has none yet. */
export function setTwoFactorSetupHandler(handler: () => void) {
  onTwoFactorSetup = handler
}

const twoFactorSetup: Middleware = {
  async onResponse({ response }) {
    if (response.status !== 403 || !onTwoFactorSetup) return response
    const problem: unknown = await response
      .clone()
      .json()
      .catch(() => null)
    if (
      problem &&
      typeof problem === "object" &&
      "type" in problem &&
      problem.type === "urn:stroopwafelcast:two-factor-setup"
    )
      onTwoFactorSetup()
    return response
  },
}

export const fetchClient = createFetchClient<paths>({
  baseUrl: window.location.origin,
})
fetchClient.use(csrfHeader, unauthorized, twoFactorSetup)

/** Typed TanStack Query hooks: $api.useQuery("get", "/api/libraries") etc. */
export const $api = createClient(fetchClient)

/** Error thrown by queries/mutations, carrying the server's problem details when present. */
export class ApiError extends Error {
  readonly status: number
  readonly problem: Schemas["HttpValidationProblemDetails"] | undefined

  constructor(
    status: number,
    problem: Schemas["HttpValidationProblemDetails"] | undefined
  ) {
    super(problem?.title ?? problem?.detail ?? `Request failed (${status})`)
    this.status = status
    this.problem = problem
  }

  /** First validation message for a field, e.g. fieldError("password"). */
  fieldError(field: string): string | undefined {
    return this.problem?.errors?.[field]?.[0]
  }
}

export async function unwrap<T>(
  promise: Promise<{ data?: T; error?: unknown; response: Response }>
): Promise<T> {
  const { data, error, response } = await promise
  if (!response.ok)
    throw new ApiError(
      response.status,
      error as Schemas["HttpValidationProblemDetails"] | undefined
    )
  return data as T
}
