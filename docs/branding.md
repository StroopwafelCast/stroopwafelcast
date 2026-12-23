# The server's own name, icon and banner

- **What** (the user's ask, 2026-12-23): administrators give their server its own name, icon and banner (Administration → System → **Branding**). Without them, everything shows StroopwafelCast.
- **Where it is kept** (`Core/Branding/BrandingStore`): JSON in the `branding` server setting, cached. The pictures are PNGs in `data/images/branding`, named by their contents. A picture that is replaced or removed is deleted.
  - **Name:** one line, 40 characters at most. An empty name, or "StroopwafelCast", is null.
  - **Icon:** 512 × 512 at most. One that is not square gets see-through edges, so nothing is cut off.
  - **Banner:** fits in 800 × 200 and keeps its shape.
  - Skia reads the pictures, so SVG does not work.
- **The API** (`BrandingEndpoints`):
  - `GET /api/branding` (`{name, icon, banner}`, the pictures as versions), `/icon?v=`, `/banner?v=` and `/manifest.webmanifest` need no sign-in, because the sign-in page and the apps show them. Thus, everyone who can reach the server can read the name.
  - `PUT` and `DELETE` are for administrators. A picture is the body itself, up to 20 MB.
  - `GET /api/health` has `name` and `icon`, so an app needs one request for its server list. Both are null on a server without them, and missing on older servers.
- **The web app** (`lib/branding.ts`):
  - `useBranding` gives the name and the addresses. The browser keeps the last answer (`stroopwafelcast.branding`), so the standard logo does not flash at the start.
  - `BrandingHead` sets the title, the favicon, the home-screen icon and name, and the manifest. What plays stays in the title (`setAppTab` in `audio/tab.ts`).
  - The sidebar, the TV bar and the sign-in page show the banner, else the icon and the name. The collapsed sidebar shows the icon.
  - About, the setup wizard and help texts keep StroopwafelCast, because they are about the product.
- **The phone app** shows the icon and the name in its server list, with the address and the version below ([phone-app.md](phone-app.md)).
- **Tests:** `BrandingTests` (who can change it, health, the square icon, old files, after a restart).
