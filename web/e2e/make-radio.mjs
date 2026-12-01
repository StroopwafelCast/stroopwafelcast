// Writes a simulated radio tuner for the walkthrough (StroopwafelCast:Radio:Tuners:Simulate): an RTL-SDR whose FM stations are
// sent as real I/Q (StroopwafelCast's own demodulator and RDS run) and whose DAB+ ensembles are "decoded" from MP3s with DLS
// text and a slide each (the scan makes them the stations' logos). Like the user's: FM 98.9 NPO R1, 100.7 Qmusic, 101.2 SKYRADIO, 104.4 Regio FM; DAB+ 11C (clean)
// with Qmusic, Sky Radio and a DAB-only station; 12C (weak) with NPO Radio 1.
//   node e2e/make-radio.mjs <ffmpeg> <out dir>
import { execFileSync } from "node:child_process"
import { mkdirSync, writeFileSync } from "node:fs"
import { join } from "node:path"

const [ffmpeg, out] = process.argv.slice(2)
mkdirSync(out, { recursive: true })
const run = (args) => execFileSync(ffmpeg, ["-nostdin", "-v", "error", "-y", ...args], { stdio: "inherit" })
for (const [file, tone] of [["qmusic.mp3", 500], ["sky.mp3", 700], ["only.mp3", 900], ["npo.mp3", 300]])
  run(["-f", "lavfi", "-i", `sine=frequency=${tone}:duration=6`, "-ac", "2", "-c:a", "libmp3lame", "-b:a", "128k", join(out, file)])
run(["-f", "lavfi", "-i", "testsrc=size=320x240", "-frames:v", "1", join(out, "slide.png")])
for (const [file, colour] of [["sky.png", "0x0b72d9"], ["only.png", "0x7b2ff7"], ["npo.png", "0xff6d00"]])
  run(["-f", "lavfi", "-i", `color=c=${colour}:s=320x240`, "-frames:v", "1", join(out, file)])

writeFileSync(
  join(out, "radio.json"),
  JSON.stringify(
    {
      devices: [{ key: "sim:radio", name: "Simulated RTL-SDR", ppm: 3.1 }], // the user's stick: 3.1 ppm off
      fm: [
        { frequencyMhz: 98.9, pi: "8201", name: "NPO R1", text: "Nieuws en sport", toneHz: 300, pty: 1 },
        { frequencyMhz: 100.7, pi: "83C8", name: "Qmusic", text: "Qmusic", toneHz: 500, pty: 10 },
        { frequencyMhz: 101.2, pi: "83C6", name: "SKYRADIO", text: "Non-Stop Hits", toneHz: 700, pty: 10 },
        { frequencyMhz: 104.4, pi: "8F11", name: "REGIO FM", text: "Regio nieuws", toneHz: 800, pty: 3 },
      ],
      dab: [
        {
          channel: "11C",
          label: "DAB+",
          snr: 10,
          services: [
            { sid: "83C8", label: "Qmusic", dls: "Doe Maar - Smoorverliefd", pty: "Pop Music", mp3: "qmusic.mp3", slide: "slide.png" },
            { sid: "83C6", label: "Sky Radio", dls: "Non-Stop Greatest Hits", pty: "Pop Music", mp3: "sky.mp3", slide: "sky.png" },
            { sid: "8888", label: "Alleen DAB", mp3: "only.mp3", slide: "only.png" },
          ],
        },
        { channel: "12C", label: "NPO", snr: 6, services: [{ sid: "8201", label: "NPO Radio 1", mp3: "npo.mp3", slide: "npo.png" }] },
      ],
    },
    null,
    2
  )
)
