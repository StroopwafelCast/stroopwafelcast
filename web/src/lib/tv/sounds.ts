/**
 * TV mode's sounds (the user's asks, 2026-11-25), made with Web Audio, no files: a click as the D-pad moves (a soft
 * pitched "tock" like a media center's menus: a sine dropping from 1250 to 820 Hz in 35 ms, a 2 ms attack and a 22 ms
 * decay, with a faint noise click at its edge; about −20 dBFS at its peak and 90 ms long; a 20 ms noise tick before it
 * was too short), and a whoosh as LB/RB step through the tabs (noise swept up through a
 * band-pass over 320 ms, panned the way it goes, about −18 dBFS at its peak). Silent until the page has had a key or
 * click: browsers only start audio after one.
 */
const CLICK = {
  volume: 0.1,
  seconds: 0.09,
  /** The tone's pitch drops from high to low over `drop` seconds. */
  high: 1250,
  low: 820,
  drop: 0.035,
  attack: 0.002,
  /** The decay's time constant. */
  decay: 0.022,
  /** The noise click at the edge, against the tone. */
  edge: 0.25,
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

/** White noise, made once per sound; with `decay`, dying away from its start. */
function noise(
  ctx: BaseAudioContext,
  name: string,
  seconds: number,
  decay?: number
) {
  let buffer = buffers.get(name)
  if (buffer) return buffer
  const rate = ctx.sampleRate
  buffer = ctx.createBuffer(1, Math.round(rate * seconds), rate)
  const data = buffer.getChannelData(0)
  for (let i = 0; i < data.length; i++)
    data[i] =
      (Math.random() * 2 - 1) * (decay ? Math.exp(-i / rate / decay) : 1)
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
    const start = ctx.currentTime
    const tone = new OscillatorNode(ctx, { frequency: CLICK.high })
    tone.frequency.setValueAtTime(CLICK.high, start)
    tone.frequency.exponentialRampToValueAtTime(CLICK.low, start + CLICK.drop)
    const envelope = new GainNode(ctx, { gain: 0 })
    envelope.gain.setValueAtTime(0, start)
    envelope.gain.linearRampToValueAtTime(CLICK.volume, start + CLICK.attack)
    envelope.gain.setTargetAtTime(0, start + CLICK.attack, CLICK.decay)
    tone.connect(envelope).connect(ctx.destination)
    tone.start(start)
    tone.stop(start + CLICK.seconds)

    const edge = new AudioBufferSourceNode(ctx, {
      buffer: noise(ctx, "edge", 0.01, 0.0015),
    })
    const filter = new BiquadFilterNode(ctx, {
      type: "bandpass",
      frequency: 3000,
      Q: 1,
    })
    const gain = new GainNode(ctx, { gain: CLICK.volume * CLICK.edge })
    edge.connect(filter).connect(gain).connect(ctx.destination)
    edge.start(start)
  })
}

/** A step through the tabs: 1 to the next (panned left to right), −1 to the previous (right to left). */
export function whoosh(direction: 1 | -1) {
  output((ctx) => {
    const start = ctx.currentTime
    const end = start + WHOOSH.seconds
    const source = new AudioBufferSourceNode(ctx, {
      buffer: noise(ctx, "whoosh", WHOOSH.seconds),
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
