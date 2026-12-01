// Intro Show for the e2e's Skip intro step: three 2-minute episodes in <out>/Season 1, each a cold open of its own (2, 5
// and 8 s), a 16 s intro they share, the rest of its own, and the last 20 s black (credits the sound doesn't share, so
// they're found in the dark frames). The sound is a melody of pseudo-random pitches, four notes a second, from a seed: a
// plain sine, or pitches that step evenly, sound alike at every offset to Chromaprint, so everything would match.
// Usage: node e2e/make-intros.mjs <ffmpeg> <out>
import { execFileSync } from "node:child_process"
import { mkdirSync } from "node:fs"

const [ffmpeg, out] = process.argv.slice(2)
const pitch = (seed, k) =>
  `mod(floor(abs(sin((floor(t*4)+${seed}*1000+${k})*12.9898))*43758.5453)\\,24)`
const tone = (seed, k) => `sin(2*PI*t*220*pow(2\\,${pitch(seed, k)}/12))`
const melody = (seed, seconds, label) =>
  `aevalsrc='0.3*${tone(seed, 0)}+0.2*${tone(seed, 500)}':s=44100:d=${seconds}[${label}]`

mkdirSync(`${out}/Season 1`, { recursive: true })
;[2, 5, 8].forEach((cold, i) => {
  const graph = [
    melody(100 + i, cold, "a"),
    melody(7, 16, "b"),
    melody(200 + i, 120 - cold - 16, "c"),
    "[a][b][c]concat=n=3:v=0:a=1[sound]",
    "testsrc2=size=320x180:rate=24:duration=100[picture]",
    "color=c=black:s=320x180:r=24:d=20[black]",
    "[picture][black]concat=n=2:v=1:a=0[video]",
  ].join(";")
  execFileSync(ffmpeg, [
    "-nostdin",
    "-v",
    "error",
    "-y",
    "-filter_complex",
    graph,
    "-map",
    "[video]",
    "-map",
    "[sound]",
    "-c:v",
    "libx264",
    "-preset",
    "ultrafast",
    "-pix_fmt",
    "yuv420p",
    "-g",
    "48",
    "-c:a",
    "aac",
    `${out}/Season 1/Intro Show S01E0${i + 1}.mkv`,
  ])
})
