import { appendFileSync, mkdirSync, readFileSync, statSync } from "node:fs"
import { resolve } from "node:path"
import type { Plugin } from "vite"

/**
 * Dev only: the TV input log (`/tv-test`, `src/lib/tv/input-log.ts`). A device posts what its controller, keys and
 * page did to `POST /__tvlog`, written one line per event to `{dir}/tv-input.log`; `GET /__tvlog/prompt` hands it what
 * to show and do (`{dir}/tv-prompt.txt`: the text on screen; `{dir}/tv-command.txt`: `{id} {command}`, done once per
 * id), so a test runs from here while someone presses the buttons.
 */
export function tvInputLog(dir: string): Plugin {
  const log = resolve(dir, "tv-input.log")
  const promptFile = resolve(dir, "tv-prompt.txt")
  const commandFile = resolve(dir, "tv-command.txt")
  const read = (file: string) => {
    try {
      return readFileSync(file, "utf8").trim()
    } catch {
      return ""
    }
  }
  const tooBig = () => {
    try {
      return statSync(log).size > 50 * 1024 * 1024
    } catch {
      return false
    }
  }
  return {
    name: "stroopwafelcast-tv-input-log",
    apply: "serve",
    configureServer(server) {
      server.middlewares.use("/__tvlog", (req, res) => {
        if (req.method === "GET") {
          const command = read(commandFile)
          const space = command.indexOf(" ")
          res.setHeader("Content-Type", "application/json")
          res.setHeader("Cache-Control", "no-store")
          res.end(
            JSON.stringify({
              prompt: read(promptFile),
              commandId: space > 0 ? command.slice(0, space) : "",
              command: space > 0 ? command.slice(space + 1) : "",
            })
          )
          return
        }
        if (req.method !== "POST") {
          res.statusCode = 405
          res.end()
          return
        }
        const chunks: Buffer[] = []
        let size = 0
        req.on("data", (chunk: Buffer) => {
          size += chunk.length
          if (size <= 1 << 20) chunks.push(chunk)
        })
        req.on("end", () => {
          res.statusCode = 204
          res.end()
          if (size > 1 << 20 || tooBig()) return
          try {
            const body = JSON.parse(Buffer.concat(chunks).toString("utf8")) as {
              session: string
              events: Record<string, unknown>[]
            }
            mkdirSync(dir, { recursive: true })
            appendFileSync(
              log,
              body.events.map((e) => line(body.session, e)).join("")
            )
          } catch {
            // Not a log post.
          }
        })
      })
    },
  }
}

/** `14:02:11.348 ab12 t=12345 keydown key=ArrowRight code=ArrowRight …` */
function line(session: string, event: Record<string, unknown>) {
  const { at, t, type, ...fields } = event
  const time = new Date(Number(at)).toTimeString().slice(0, 8)
  const ms = String(Number(at) % 1000).padStart(3, "0")
  const rest = Object.entries(fields)
    .filter(([, v]) => v !== undefined && v !== null && v !== "")
    .map(([k, v]) => {
      const text = typeof v === "string" ? v : JSON.stringify(v)
      return `${k}=${/[\s"]/.test(text) ? JSON.stringify(text) : text}`
    })
    .join(" ")
  return `${time}.${ms} ${session} t=${String(t)} ${String(type)} ${rest}\n`
}
