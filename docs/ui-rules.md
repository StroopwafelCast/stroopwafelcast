# UI rules (the user cares a lot about these)

- **Compact.** Mira is dense by design: 28px controls, 12px UI text, table rows of about 29px. Don't pad things out. A 1080p table view should show about 30 rows.
- **Snappy.**
  - No animation or transition longer than 150 ms. The Tailwind default transition duration is set to 100 ms.
  - No page transitions. No image fade-ins: reserve space with aspect-ratio boxes instead.
  - Use `transition-colors`, never `transition-all`.
  - `scripts/check-motion.mjs` runs as part of `npm run lint` and enforces these rules.
- **Editing shadcn components:** they're copied into `src/components/ui`, so edit them directly. After adding a new one with `npx shadcn@latest add`, check it against the motion rules.
- **Dropdowns** (`Select`) open under their field, not over it (the user's ask), and above it when there is no room below. `components/ui/select.tsx` differs from shadcn's here: `alignItemWithTrigger` is off and `align` is `start`.
- **Horizontal rows** (Home, cast) use `ScrollRow`: no visible scrollbar, chevrons left and right (only when there's more that way), still scrollable by touch and trackpad. Don't add `overflow-x-auto` rows with scrollbars.
- **Home screen app:** `web/public/manifest.webmanifest` (standalone, #0a0a0a; `icon-192/512(-maskable).png`, drawn by `scripts/render-logo.mjs`) plus Apple's meta tags in `index.html`; no service worker (it would cache against our `no-cache`). The status bar style is `black`, so pages start below it; a home-screen app on iOS has its own cookies and storage (sign in once more).
- **Safe areas:** `viewport-fit=cover` runs pages under the iPhone's home indicator (and the notch in landscape), in Safari too. The app's inset is padded left/right; without the radio or music bar a spacer of `env(safe-area-inset-bottom)` ends the page (`PlayerBar`); `--player-bar-h` includes the inset, so full-height pages use `var(--player-bar-h,env(safe-area-inset-bottom))`; both players' control bars use `max(…, env(safe-area-inset-*))`; the phone drawer pads its bottom.
- **Text fields on touch screens** are 16px (`index.css`, `pointer: coarse`, unlayered so it beats the components' sizes): iOS zooms into a focused field with smaller text. Username fields have `autoCapitalize="none"`, `autoCorrect="off"` and no spellcheck.
- **Icons:** export them from `src/lib/icons.ts` and render them through `<Icon icon={...} />` (`src/components/icon.tsx`).
- **Data:** fetch through `$api` (openapi-react-query) or `fetchClient` with `unwrap()` for mutations. Routes preload on intent.
- **Words** (the user's call, 2026-12-21): text that people see says **movies** and **TV shows**, not films and series. "Series" stays for recording a programme every time it is on (**Record series**). The code's names, the API and these docs still say film in places. New examples of folders are `/media/movies`, `/media/shows` and `/media/music`. Setup also knows `films` and `series`, which older installations use.
