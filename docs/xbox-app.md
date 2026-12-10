# The Xbox app (M21)

- **What** (the user's choice, 2026-11-30): an Xbox app that shows the web app in WebView2. It went to the Store with a private audience (2026-12-05), and to everyone on 2026-12-06 (Store ID `9PP75K0WPTL7`).
- **Where** (2026-12-01): its own repo, `StroopwafelCast/stroopwafelcast-xbox`, with its history; until then it was `xbox/` here. Its README has the app itself: the project, the address page, the WebView2 and the controller's focus, holding View, the manifest, the Windows build in CI, installing in Dev Mode, what was seen on the Xbox and what's left for the Store. To work on it next to the server, it's cloned next to this repo (`../stroopwafelcast-xbox`), not inside it.
- **The web app in it** (`inXboxApp` in `lib/tv/tv-mode.ts`, from the token ` Xbox StroopwafelCastXbox/<version>` the app adds to the user agent):
  - TV mode is on by itself (the agent says Xbox).
  - No game-controls hint and no full-screen requests: it fills the screen already.
  - **Change server…** appears in the user menu and on the sign-in page (`changeServer`, the web message `change-server`). The menu is reachable by controller as the toolbars' last stop (a left stick click; see [TV layout](tv-layout.md)). Holding View 2 s does the same from the app's side, whatever the server's version.
  - The sign-in page starts on a code to approve from a phone ([Sign in with a code](sign-in-with-a-code.md)).
  - TV mode's memory history stays; it does no harm there.
  - The app's address page finds servers on the network: see [Discovery](discovery.md).
- **Its pictures:** `scripts/render-logo.mjs` also draws the app's tiles, splash and the address page's logo, into its `StroopwafelCast.Xbox/Assets`, and the Store listing's art into its `Store/`, when the app's repo is cloned next to this one (`../stroopwafelcast-xbox`, or another folder with `--xbox <dir>`; it skips them otherwise). Commit them in the app's repo.
