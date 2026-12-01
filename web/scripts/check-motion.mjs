// Fails when code under src/ uses slow or broad motion. StroopwafelCast rule: nothing animates longer than
// 150 ms, and hover effects only transition colours (never transition-all). See docs/ui-rules.md.
import { readdirSync, readFileSync, statSync } from "node:fs"
import { join, relative } from "node:path"

const root = join(import.meta.dirname, "..", "src")
const rules = [
  { re: /\bduration-(\d+)\b/g, test: (m) => Number(m[1]) > 150, why: "duration over 150ms" },
  { re: /\bduration-\[(\d+)ms\]/g, test: (m) => Number(m[1]) > 150, why: "duration over 150ms" },
  { re: /\btransition-all\b/g, test: () => true, why: "transition-all (use transition-colors)" },
  { re: /\bdelay-(\d+)\b/g, test: (m) => Number(m[1]) > 0, why: "animation delay" },
]

const problems = []
const walk = (dir) => {
  for (const name of readdirSync(dir)) {
    const path = join(dir, name)
    if (statSync(path).isDirectory()) walk(path)
    else if (/\.(tsx?|css)$/.test(name) && !name.endsWith(".gen.ts") && !name.endsWith(".d.ts")) check(path)
  }
}
const check = (path) => {
  readFileSync(path, "utf8").split("\n").forEach((line, i) => {
    for (const { re, test, why } of rules) {
      for (const m of line.matchAll(re)) {
        if (test(m)) problems.push(`${relative(process.cwd(), path)}:${i + 1}  ${m[0]}  (${why})`)
      }
    }
  })
}

walk(root)
if (problems.length) {
  console.error(`Motion check failed:\n  ${problems.join("\n  ")}`)
  process.exit(1)
}
console.log("Motion check passed.")
