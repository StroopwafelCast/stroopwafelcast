import { mkdirSync, mkdtempSync, rmSync, writeFileSync } from "node:fs"
import { tmpdir } from "node:os"
import { join } from "node:path"
import { afterEach, describe, expect, it } from "vitest"
import { cssImports, describePackages, isLicenseFile, packageRoot, textId } from "./vite-licenses.ts"

describe("packageRoot", () => {
  it("finds the package a module comes from, scoped or not, nested or not", () => {
    expect(packageRoot("/w/node_modules/react/cjs/react.production.js")).toBe("/w/node_modules/react")
    expect(packageRoot("/w/node_modules/@base-ui/react/esm/index.js?v=1")).toBe("/w/node_modules/@base-ui/react")
    expect(packageRoot("/w/node_modules/a/node_modules/b/index.js")).toBe("/w/node_modules/a/node_modules/b")
  })

  it("leaves the app's own modules and virtual ones alone", () => {
    expect(packageRoot("/w/src/main.tsx")).toBeNull()
    expect(packageRoot("\0vite/preload-helper.js")).toBeNull()
  })
})

describe("isLicenseFile", () => {
  it("knows license files by name", () => {
    for (const f of ["LICENSE", "license.md", "LICENCE.txt", "COPYING", "NOTICE", "LICENSE-MIT"])
      expect(isLicenseFile(f)).toBe(true)
    for (const f of ["README.md", "package.json", "index.js"]) expect(isLicenseFile(f)).toBe(false)
  })
})

describe("cssImports", () => {
  it("takes the packages a stylesheet imports by name", () => {
    const css = `@import "tailwindcss";\n@import 'tw-animate-css';\n@import "shadcn/tailwind.css";\n@import "@fontsource-variable/inter";\n@import "./own.css";\n@import url("https://example.com/x.css");`
    expect(cssImports(css)).toEqual(["tailwindcss", "tw-animate-css", "shadcn", "@fontsource-variable/inter"])
  })
})

describe("describePackages", () => {
  let dir: string | undefined
  afterEach(() => {
    if (dir) rmSync(dir, { recursive: true, force: true })
  })

  function pkg(name: string, json: object, files: Record<string, string> = {}) {
    const root = join(dir!, "node_modules", name)
    mkdirSync(root, { recursive: true })
    writeFileSync(join(root, "package.json"), JSON.stringify({ name, version: "1.0.0", ...json }))
    for (const [file, text] of Object.entries(files)) writeFileSync(join(root, file), text)
    return root
  }

  it("lists each package with its texts, shared texts once, the license before notices", () => {
    dir = mkdtempSync(join(tmpdir(), "licenses-"))
    const a = pkg("a", { license: "MIT" }, { "LICENSE": "Same text\r\n", "NOTICE": "Notice" })
    const b = pkg("@s/b", { license: "MIT" }, { "LICENSE.md": "\uFEFFSame text" })
    const { list, missing } = describePackages([b, a, a])
    expect(missing).toEqual([])
    expect(list.packages.map((p) => p.name)).toEqual(["@s/b", "a"])
    const [pb, pa] = list.packages
    expect(pa.texts).toEqual([textId("Same text"), textId("Notice")])
    expect(pb.texts).toEqual([textId("Same text")])
    expect(Object.keys(list.texts)).toHaveLength(2)
  })

  it("gives MIT packages without a file the standard text with their author, and names the rest", () => {
    dir = mkdtempSync(join(tmpdir(), "licenses-"))
    const mit = pkg("mit", { license: "MIT", author: "Ann <ann@example.com>" })
    const isc = pkg("isc", { license: "ISC" })
    const { list, missing } = describePackages([mit, isc])
    expect(missing).toEqual(["isc@1.0.0"])
    const text = list.texts[list.packages.find((p) => p.name === "mit")!.texts[0]]
    expect(text.startsWith("Copyright (c) Ann <ann@example.com>\n\nPermission is hereby granted")).toBe(true)
  })
})
