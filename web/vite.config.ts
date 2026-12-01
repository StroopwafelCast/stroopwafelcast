import { resolve } from "node:path"
import tailwindcss from "@tailwindcss/vite"
import { tanstackRouter } from "@tanstack/router-plugin/vite"
import react from "@vitejs/plugin-react"
import { defineConfig } from "vite"
import { thirdPartyLicenses } from "./vite-licenses.ts"
import { tvInputLog } from "./vite-tv-log.ts"

const apiTarget = process.env.STROOPWAFELCAST_API_URL ?? "http://localhost:5180"

export default defineConfig({
  plugins: [
    // Must run before the React plugin.
    tanstackRouter({ target: "react", autoCodeSplitting: true }),
    react(),
    tailwindcss(),
    // Dev only: the TV input log of `/tv-test` (vite-tv-log.ts), in the data folder.
    tvInputLog(resolve(import.meta.dirname, "../data")),
    // About → Open-source licenses: /third-party/web.json (vite-licenses.ts).
    thirdPartyLicenses(import.meta.dirname),
  ],
  resolve: {
    alias: {
      "@": resolve(import.meta.dirname, "./src"),
    },
  },
  server: {
    // `npm run dev:lan` (STROOPWAFELCAST_LAN=1) listens on all interfaces, e.g. to try it on a phone. Off by default.
    host: process.env.STROOPWAFELCAST_LAN ? "0.0.0.0" : "localhost",
    port: 5173,
    strictPort: true,
    // Same-origin in dev: the browser only talks to Vite, which forwards /api to Kestrel. `xfwd` passes the browser's
    // address on (X-Forwarded-For, believed from loopback), so a phone on the LAN isn't seen as this machine (the
    // player remembers its speed per network: PlaybackInfo.network).
    proxy: {
      "/api": { target: apiTarget, changeOrigin: false, xfwd: true },
      // Music apps (the Subsonic API), e.g. Amperfy on a phone on the LAN with `npm run dev:lan`.
      "/rest": { target: apiTarget, changeOrigin: false, xfwd: true },
    },
  },
  build: {
    outDir: "dist",
    sourcemap: true,
  },
})
