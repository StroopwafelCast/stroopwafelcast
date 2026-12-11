# API conventions

- **API types:** `dotnet build` writes `web/openapi.json` at build time. Then run `npm --prefix web run gen:api` to regenerate `web/src/api/schema.d.ts`. Commit both.
- **Build-time side effects:** the OpenAPI generator runs `Program` as `GetDocument.Insider`. Anything with side effects (migrations, hosted services, file logging) must be skipped when `isGeneratingOpenApi` is true.
- **JSON:** `NumberHandling.Strict` and string enums, so the generated TS types are clean.
- **Status codes:** every API error is a status code with problem details, never a redirect. Validation failures use `TypedResults.ValidationProblem` with camelCase field keys (`name`, `paths[0]`).
- **CSRF:** state-changing requests must send `X-StroopwafelCast-Request: 1`. The web client adds it in `src/api/client.ts`; the phone app sends it too.
- **Signed in** by the cookie (the web app) or `Authorization: Bearer swc_…` (the phone app's token, [Phone app](phone-app.md)); endpoints don't care which.
- **Times:** every `DateTime` is UTC. A global converter fixes the Kind on read. Don't use `DateTimeOffset` with SQLite, because it can't be ordered or compared in queries.
- **Media folders are read-only.** Never write NFO files, artwork, subtitles or anything else next to media. Generated data goes in the data directory. The recordings folder is our own output folder (TV recording), never a media folder: neither may overlap the other.
