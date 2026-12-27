/**
 * TV mode's sounds (the user's asks), made with Web Audio, no files: a click as the D-pad moves (dry and clean, as
 * Kodi's: a bright tick with a little body under it, at fixed pitches, about −14 dBFS at its peak and gone within
 * 10 ms, so a held D-pad's moves, 80 ms apart, stay separate clicks; a longer tone that dropped in pitch sounded goofy
 * and ran together), and a whoosh as LB/RB step through the tabs (noise swept up through a band-pass over 320 ms,
 * panned the way it goes, about −18 dBFS at its peak). Silent until the page has had a key or click: browsers only
 * start audio after one.
 */
const CLICK = {
  /** Against full scale. */
  volume: 0.18,
  seconds: 0.02,
  /** Tones that die away at once: too short to hear as notes. `decay` is the time constant. */
  tones: [
    { frequency: 4500, level: 1, decay: 0.0009 },
    { frequency: 1600, level: 0.45, decay: 0.002 },
  ],
}
const WHOOSH = {
  volume: 0.5,
  seconds: 0.32,
  /** When it's loudest. */
  peak: 0.11,
  from: 500,
  to: 3000,
  q: 1.6,
  /** How far left and right it pans. */
  pan: 0.5,
}
/** The output is let go this long after the last sound (a running context keeps the audio device busy). */
const IDLE_MS = 10_000
/** A sound that waited longer than this for the context to start is dropped (it would come late). */
const LATE_MS = 100

let context: AudioContext | null = null
const buffers = new Map<string, AudioBuffer>()
let idle = 0

/** A sound's samples, made once: `sample` gives the value at a time in seconds. */
function samples(
  ctx: BaseAudioContext,
  name: string,
  seconds: number,
  sample: (time: number) => number
) {
  let buffer = buffers.get(name)
  if (buffer) return buffer
  const rate = ctx.sampleRate
  buffer = ctx.createBuffer(1, Math.round(rate * seconds), rate)
  const data = buffer.getChannelData(0)
  for (let i = 0; i < data.length; i++) data[i] = sample(i / rate)
  buffers.set(name, buffer)
  return buffer
}

function output(play: (ctx: AudioContext) => void) {
  if (typeof AudioContext === "undefined") return
  if (navigator.userActivation && !navigator.userActivation.hasBeenActive)
    return
  try {
    context ??= new AudioContext({ latencyHint: "interactive" })
  } catch {
    return
  }
  const ctx = context
  window.clearTimeout(idle)
  idle = window.setTimeout(() => void ctx.suspend().catch(() => {}), IDLE_MS)
  if (ctx.state === "running") {
    play(ctx)
    return
  }
  const asked = performance.now()
  ctx
    .resume()
    .then(() => {
      if (performance.now() - asked < LATE_MS) play(ctx)
    })
    .catch(() => {})
}

/** The D-pad's click. */
export function click() {
  output((ctx) => {
    const buffer = samples(ctx, "click", CLICK.seconds, (time) =>
      CLICK.tones.reduce(
        (sum, { frequency, level, decay }) =>
          sum +
          level *
            Math.sin(2 * Math.PI * frequency * time) *
            Math.exp(-time / decay),
        0
      )
    )
    const source = new AudioBufferSourceNode(ctx, { buffer })
    const gain = new GainNode(ctx, { gain: CLICK.volume })
    source.connect(gain).connect(ctx.destination)
    source.start()
  })
}

/** A step through the tabs: 1 to the next (panned left to right), −1 to the previous (right to left). */
export function whoosh(direction: 1 | -1) {
  output((ctx) => {
    const start = ctx.currentTime
    const end = start + WHOOSH.seconds
    const source = new AudioBufferSourceNode(ctx, {
      buffer: samples(
        ctx,
        "whoosh",
        WHOOSH.seconds,
        () => Math.random() * 2 - 1
      ),
    })
    const filter = new BiquadFilterNode(ctx, { type: "bandpass", Q: WHOOSH.q })
    filter.frequency.setValueAtTime(WHOOSH.from, start)
    filter.frequency.exponentialRampToValueAtTime(WHOOSH.to, end)
    const gain = new GainNode(ctx, { gain: 0 })
    gain.gain.setValueAtTime(0, start)
    gain.gain.linearRampToValueAtTime(WHOOSH.volume, start + WHOOSH.peak)
    gain.gain.exponentialRampToValueAtTime(WHOOSH.volume / 1000, end)
    let last: AudioNode = source.connect(filter).connect(gain)
    if (typeof StereoPannerNode !== "undefined") {
      const pan = new StereoPannerNode(ctx)
      pan.pan.setValueAtTime(-WHOOSH.pan * direction, start)
      pan.pan.linearRampToValueAtTime(WHOOSH.pan * direction, end)
      last = last.connect(pan)
    }
    last.connect(ctx.destination)
    source.start(start)
  })
}
