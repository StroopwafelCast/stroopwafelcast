// Writes a simulated TV tuner for the walkthrough: three multiplexes (MPEG-TS files, 60 s, looped by the simulator)
// and the setup file for StroopwafelCast:LiveTv:Tuners:Simulate. Like the Dutch antenna: HEVC channels with numbers, plus an
// encrypted channel and a radio station the scan must skip. Een has teletext subtitles, Twee only an ordinary page 888.
//   node e2e/make-dvb.mjs <ffmpeg> <out dir>
import { execFileSync } from "node:child_process"
import { writeFileSync } from "node:fs"
import { join } from "node:path"
import { teletext } from "./teletext.mjs"

const [ffmpeg, out] = process.argv.slice(2)

function mux(file, tsid, services) {
  const args = ["-nostdin", "-v", "error", "-y"]
  const maps = []
  const programs = []
  let input = 0
  let stream = 0
  let video = 0
  for (const s of services) {
    if (s.radio) {
      args.push("-f", "lavfi", "-i", `sine=f=${300 + s.sid}:r=48000:d=60`)
      maps.push("-map", `${input}:a`)
      programs.push("-program", `program_num=${s.sid}:title=S${s.sid}:st=${stream}`)
      input += 1
      stream += 1
      continue
    }
    const [w, h] = s.size ?? [320, 180]
    args.push(
      "-f", "lavfi", "-i", `testsrc2=s=${w}x${h}:r=25:d=60`,
      "-f", "lavfi", "-i", `sine=f=${400 + s.sid}:r=48000:d=60`
    )
    maps.push("-map", `${input}:v`, "-map", `${input + 1}:a`, `-c:v:${video}`, s.codec ?? "libx265")
    let streams = `st=${stream}:st=${stream + 1}`
    input += 2
    stream += 2
    if (s.teletext) {
      const text = join(out, `teletext${s.sid}.ts`)
      writeFileSync(text, s.teletext)
      args.push("-fix_teletext_pts", "0", "-i", text) // it has no clock of its own to fix them by
      maps.push("-map", `${input}:s`, "-c:s", "copy")
      streams += `:st=${stream}`
      input += 1
      stream += 1
    }
    programs.push("-program", `program_num=${s.sid}:title=S${s.sid}:${streams}`)
    video += 1
  }
  args.push(...maps,
    "-pix_fmt", "yuv420p", "-preset", "ultrafast", "-x265-params", "log-level=error", "-g", "25",
    "-c:a", "mp2", "-b:a", "96k",
    ...programs,
    "-mpegts_transport_stream_id", String(tsid), "-mpegts_original_network_id", "8720",
    "-f", "mpegts", join(out, file))
  execFileSync(ffmpeg, args, { stdio: "inherit" })
}

// A subtitle in every 5 seconds, from the 1st to the 4th, with the second in it (testsrc2 shows it in the picture too).
const cues = Array.from({ length: 12 }, (_, i) => ({
  from: i * 5 + 1,
  until: i * 5 + 4,
  lines: [["yellow", `Dit is seconde ${i * 5 + 1}.`], ["white", "Tot de vierde."]],
}))

mux("mux578.ts", 7, [
  { sid: 101, teletext: teletext(60, cues) },
  { sid: 102, teletext: teletext(60, [], { ordinary: true }) },
  { sid: 105, codec: "libx264", size: [64, 36] },
  { sid: 106, radio: true },
])
mux("mux626.ts", 8, [{ sid: 201, codec: "libx264" }])
mux("mux690.ts", 9, [{ sid: 301, codec: "libx264" }])

writeFileSync(
  join(out, "tuners.json"),
  JSON.stringify(
    {
      devices: [
        {
          key: "sim:e2e",
          name: "Simulated tuner",
          tuners: 2,
          muxes: [
            {
              frequencyMhz: 578, system: "DvbT2", file: "mux578.ts", transportStreamId: 7, originalNetworkId: 8720,
              network: "Sim", signalDbm: -48, cnrDb: 27,
              services: [
                { sid: 101, name: "Een", provider: "NPO", lcn: 1 },
                { sid: 102, name: "Twee", provider: "NPO", lcn: 2 },
                { sid: 105, name: "Betaal", provider: "RTL", encrypted: true },
                { sid: 106, name: "Radio", provider: "NPO", type: 10 },
              ],
            },
            {
              frequencyMhz: 626, system: "DvbT2", file: "mux626.ts", transportStreamId: 8, originalNetworkId: 8720,
              signalDbm: -61, cnrDb: 19,
              services: [{ sid: 201, name: "Drie", provider: "Regio", lcn: 3 }],
            },
            {
              frequencyMhz: 690, system: "DvbT2", file: "mux690.ts", transportStreamId: 9, originalNetworkId: 8720,
              services: [{ sid: 301, name: "Vier", provider: "Regio", lcn: 4 }],
            },
          ],
        },
      ],
      events: [
        { sid: 101, offsetMinutes: -10, minutes: 30, title: "Journaal", text: "Het nieuws van vandaag.", genre: 32 },
        { sid: 101, offsetMinutes: 20, minutes: 90, title: "De film", genre: 16 },
        { sid: 102, offsetMinutes: -30, minutes: 60, title: "Quiz", genre: 48 },
        { sid: 201, offsetMinutes: -5, minutes: 15, title: "Regionieuws", genre: 32 },
      ],
    },
    null,
    2
  )
)
