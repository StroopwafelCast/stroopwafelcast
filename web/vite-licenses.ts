import { createHash } from "node:crypto"
import { existsSync, readdirSync, readFileSync, statSync } from "node:fs"
import { dirname, join } from "node:path"
import type { Plugin } from "vite"

/**
 * About → Open-source licenses (docs/third-party-licenses.md): the npm packages in the web app, each with its license
 * texts, as `/third-party/web.json` in the same shape as the server's `/api/licenses` lists.
 * - Build: exactly the packages whose code is in the bundle (every chunk's modules), whose files are assets (fonts),
 *   or that a bundled stylesheet imports (Tailwind inlines those). A package without any license text fails the build.
 * - Dev: `package.json`'s dependencies, followed down (a superset), so the page works under `npm run dev`.
 */
export const OUTPUT = "third-party/web.json"

export type ThirdPartyPackage = {
  name: string
  version: string | null
  license: string | null
  copyright: string | null
  url: string | null
  texts: string[]
}

export type ThirdPartyList = {
  packages: ThirdPartyPackage[]
  texts: Record<string, string>
}

const NODE_MODULES = "/node_modules/"

/** The package a module or asset comes from: "/w/node_modules/@scope/name/dist/a.js" → "/w/node_modules/@scope/name". */
export function packageRoot(id: string): string | null {
  const path = id.replace(/^\0/, "").split("?")[0].replaceAll("\\", "/")
  const at = path.lastIndexOf(NODE_MODULES)
  if (at < 0) return null
  const parts = path.slice(at + NODE_MODULES.length).split("/")
  const name = parts[0].startsWith("@") ? parts.slice(0, 2).join("/") : parts[0]
  return name ? path.slice(0, at + NODE_MODULES.length) + name : null
}

/** A package's own license files: LICENSE, LICENCE.md, COPYING, NOTICE… */
export const isLicenseFile = (file: string) => /^(licen[cs]e|copying|notice)/i.test(file)

/** The packages a stylesheet imports by name (`@import "tw-animate-css";`), not its own files. */
export function cssImports(css: string): string[] {
  const names = new Set<string>()
  for (const [, spec] of css.matchAll(/@import\s+(?:url\()?\s*["']([^"']+)["']/g)) {
    if (spec.startsWith(".") || spec.startsWith("/") || /^[a-z]+:/i.test(spec)) continue
    const parts = spec.split("/")
    names.add(parts[0].startsWith("@") ? parts.slice(0, 2).join("/") : parts[0])
  }
  return [...names]
}

/** The text's id in a list: the start of its SHA-256, like the server's. */
export function textId(text: string) {
  return createHash("sha256").update(text).digest("hex").slice(0, 16)
}

export function normalizeText(text: string) {
  return text.replace(/^\uFEFF/, "").replaceAll("\r\n", "\n").trimEnd()
}

type PackageJson = {
  name?: string
  version?: string
  license?: string | { type?: string }
  licenses?: { type?: string }[]
  homepage?: string
  repository?: string | { url?: string }
  author?: string | { name?: string }
  dependencies?: Record<string, string>
  optionalDependencies?: Record<string, string>
  peerDependencies?: Record<string, string>
}

function readPackageJson(root: string): PackageJson | null {
  try {
    return JSON.parse(readFileSync(join(root, "package.json"), "utf8")) as PackageJson
  } catch {
    return null
  }
}

function licenseOf(pkg: PackageJson): string | null {
  if (typeof pkg.license === "string") return pkg.license
  if (pkg.license?.type) return pkg.license.type
  const types = pkg.licenses?.map((l) => l.type).filter(Boolean)
  return types?.length ? types.join(" OR ") : null
}

function urlOf(pkg: PackageJson): string | null {
  const repo = typeof pkg.repository === "string" ? pkg.repository : pkg.repository?.url
  const url = pkg.homepage ?? repo
  if (!url) return null
  return url.replace(/^git\+/, "").replace(/^git:\/\//, "https://").replace(/\.git$/, "")
}

/**
 * The standard text for a package without a license file of its own (licenses/, like the server's): MIT with a
 * copyright line from its author.
 */
function standardText(pkg: PackageJson, license: string | null): string | null {
  if (license !== "MIT") return null
  const text = readFileSync(join(import.meta.dirname, "licenses", "MIT.txt"), "utf8")
  const author = typeof pkg.author === "string" ? pkg.author : pkg.author?.name
  return author ? `Copyright (c) ${author}\n\n${text}` : text
}

/** The list for these package folders; `missing` names the packages without any license text. */
export function describePackages(roots: Iterable<string>): { list: ThirdPartyList; missing: string[] } {
  const texts: Record<string, string> = {}
  const packages: ThirdPartyPackage[] = []
  const missing: string[] = []
  const seen = new Set<string>()
  for (const root of roots) {
    const pkg = readPackageJson(root)
    if (!pkg?.name) continue
    const key = `${pkg.name}@${pkg.version}`
    if (seen.has(key)) continue
    seen.add(key)

    const files = readdirSync(root)
      .filter((f) => isLicenseFile(f) && statSync(join(root, f)).isFile())
      .sort((a, b) => Number(!/^licen[cs]e|^copying/i.test(a)) - Number(!/^licen[cs]e|^copying/i.test(b)) || a.localeCompare(b))
    const keep = (raw: string) => {
      const text = normalizeText(raw)
      const id = textId(text)
      texts[id] = text
      return id
    }
    const license = licenseOf(pkg)
    const ids = files.map((f) => keep(readFileSync(join(root, f), "utf8")))
    if (ids.length === 0) {
      const standard = standardText(pkg, license)
      if (standard) ids.push(keep(standard))
      else missing.push(key)
    }
    packages.push({
      name: pkg.name,
      version: pkg.version ?? null,
      license,
      copyright: null,
      url: urlOf(pkg),
      texts: ids,
    })
  }
  packages.sort((a, b) => a.name.localeCompare(b.name, "en", { sensitivity: "base" }))
  return { list: { packages, texts }, missing }
}

/** Where a package is, looked up from a folder the way Node does (each parent's node_modules). */
function findPackage(name: string, from: string): string | null {
  for (let dir = from; ; dir = dirname(dir)) {
    const candidate = join(dir, "node_modules", name)
    if (existsSync(join(candidate, "package.json"))) return candidate
    if (dirname(dir) === dir) return null
  }
}

/** Dev: the dependencies of the app's package.json, followed down. */
function dependencyClosure(projectRoot: string): string[] {
  const roots: string[] = []
  const seen = new Set<string>()
  const queue: [string, string][] = Object.keys(readPackageJson(projectRoot)?.dependencies ?? {}).map((n) => [n, projectRoot])
  while (queue.length > 0) {
    const [name, from] = queue.shift()!
    const root = findPackage(name, from)
    if (!root || seen.has(root)) continue
    seen.add(root)
    roots.push(root)
    const pkg = readPackageJson(root)
    for (const dep of Object.keys({ ...pkg?.dependencies, ...pkg?.optionalDependencies })) queue.push([dep, root])
  }
  return roots
}

export function thirdPartyLicenses(projectRoot: string): Plugin {
  let devList: string | undefined
  return {
    name: "stroopwafelcast:third-party-licenses",
    configureServer(server) {
      server.middlewares.use(`/${OUTPUT}`, (_req, res) => {
        devList ??= JSON.stringify(describePackages(dependencyClosure(projectRoot)).list)
        res.setHeader("Content-Type", "application/json")
        res.setHeader("Cache-Control", "no-cache")
        res.end(devList)
      })
    },
    generateBundle(_options, bundle) {
      const roots = new Set<string>()
      const add = (id: string) => {
        // The bundler's own code in the bundle ("\0vite/preload-helper.js", "\0rolldown/runtime.js") is its package's.
        const root = packageRoot(id) ?? (id.startsWith("\0") ? findPackage(id.slice(1).split("/")[0], projectRoot) : null)
        if (root) roots.add(root)
      }
      for (const output of Object.values(bundle)) {
        if (output.type === "chunk") {
          for (const id of output.moduleIds) {
            add(id)
            // Tailwind inlines a stylesheet's @imports, so they aren't modules of their own.
            const path = id.split("?")[0]
            if (path.endsWith(".css") && !path.includes(NODE_MODULES) && existsSync(path)) {
              for (const name of cssImports(readFileSync(path, "utf8"))) {
                const root = findPackage(name, dirname(path))
                if (root) roots.add(root)
              }
            }
          }
        } else {
          // Relative to the project (Vite's assets), or absolute.
          for (const file of output.originalFileNames) add(file.startsWith("/") ? file : join(projectRoot, file))
        }
      }
      const { list, missing } = describePackages(roots)
      if (missing.length > 0)
        this.error(`These packages in the bundle have no license text (docs/third-party-licenses.md): ${missing.join(", ")}`)
      this.emitFile({ type: "asset", fileName: OUTPUT, source: JSON.stringify(list) })
    },
  }
}
