/**
 * DVD-Video navigation commands: 8 bytes each (16 hex digits from the server), run against 16 general registers
 * (GPRM) and 24 system registers (SPRM). A command can compare, set registers, and end the list by linking or jumping
 * somewhere; `run` evaluates a list (pre, post, cell or button commands) and returns that link, or null.
 *
 * Bit layouts follow the public DVD-Video documentation (mpucoder's "DVD-Video Information"). Bits are numbered
 * 63 (the first byte's top bit) down to 0, as that documentation does.
 */

/** Where a command list sends the player. `button`: the button to highlight there (0: unchanged). */
export type Link =
  | { op: "subset"; code: LinkCode; button: number }
  | { op: "pgcn"; pgcn: number }
  | { op: "pttn"; pttn: number; button: number }
  | { op: "pgn"; pgn: number; button: number }
  | { op: "cn"; cn: number; button: number }
  | { op: "exit" }
  | { op: "jumpTT"; title: number }
  | { op: "jumpVtsTT"; title: number }
  | { op: "jumpVtsPtt"; title: number; ptt: number }
  | { op: "jumpSS"; to: "fp" }
  | { op: "jumpSS"; to: "vmgm"; menu: number }
  | { op: "jumpSS"; to: "vtsm"; vts: number; title: number; menu: number }
  | { op: "jumpSS"; to: "vmgmPgc"; pgcn: number }
  | { op: "callSS"; to: "fp"; rsmCell: number }
  | { op: "callSS"; to: "vmgm"; menu: number; rsmCell: number }
  | { op: "callSS"; to: "vtsm"; menu: number; rsmCell: number }
  | { op: "callSS"; to: "vmgmPgc"; pgcn: number; rsmCell: number }

/** Link sub-instructions (LinkTopC … LinkRSM). */
export const LinkCode = {
  NoLink: 0,
  TopC: 1,
  NextC: 2,
  PrevC: 3,
  TopPG: 5,
  NextPG: 6,
  PrevPG: 7,
  TopPGC: 9,
  NextPGC: 10,
  PrevPGC: 11,
  GoUpPGC: 12,
  TailPGC: 13,
  RSM: 16,
} as const

export type LinkCode = (typeof LinkCode)[keyof typeof LinkCode]

/** The registers a command list reads and writes. */
export type Registers = {
  gprm: number[]
  sprm: number[]
  /** GPRMs in counter mode: they count up once a second from when they were set (`counterAt`, ms). */
  counter: boolean[]
  counterAt: number[]
}

export function newRegisters(): Registers {
  return {
    gprm: new Array(16).fill(0),
    sprm: new Array(24).fill(0),
    counter: new Array(16).fill(false),
    counterAt: new Array(16).fill(0),
  }
}

/** A command as a 64-bit number, with a reader for bit fields. */
class Command {
  readonly value: bigint
  constructor(hex: string) {
    this.value = BigInt(`0x${hex.padStart(16, "0").slice(0, 16)}`)
  }
  /** `count` bits whose top bit is `start` (63 = the first byte's top bit). */
  bits(start: number, count: number): number {
    return Number(
      (this.value >> BigInt(start - count + 1)) & ((1n << BigInt(count)) - 1n)
    )
  }
}

type Context = { regs: Registers; now: () => number; random: () => number }

function gprm(c: Context, n: number) {
  const r = c.regs
  if (!r.counter[n]) return r.gprm[n]
  const elapsed = Math.floor((c.now() - r.counterAt[n]) / 1000)
  return (r.gprm[n] + elapsed) & 0xffff
}

function setGprm(c: Context, n: number, value: number) {
  const r = c.regs
  r.gprm[n] = value & 0xffff
  if (r.counter[n]) r.counterAt[n] = c.now()
}

/** A register operand: bit 7 set is a system register (its low 5 bits), else a general one (low 4 bits). */
function reg(c: Context, code: number) {
  if (code & 0x80) return c.regs.sprm[code & 0x1f] ?? 0
  return gprm(c, code & 0x0f)
}

/** Immediate 16 bits at `start`, or (not immediate) the register whose code is the low byte there. */
function regOrData(
  c: Context,
  cmd: Command,
  immediate: boolean,
  start: number
) {
  return immediate ? cmd.bits(start, 16) : reg(c, cmd.bits(start - 8, 8))
}

/** Immediate 7 bits, or (not immediate) the general register in the low 4 bits; the byte's top bit says "set it". */
function regOrData7(
  c: Context,
  cmd: Command,
  immediate: boolean,
  start: number
) {
  return immediate ? cmd.bits(start - 1, 7) : gprm(c, cmd.bits(start - 4, 4))
}

function compare(op: number, a: number, b: number) {
  switch (op) {
    case 1:
      return (a & b) !== 0
    case 2:
      return a === b
    case 3:
      return a !== b
    case 4:
      return a >= b
    case 5:
      return a > b
    case 6:
      return a <= b
    case 7:
      return a < b
  }
  return true
}

/** The compare forms: which bytes hold the two operands differs per command group. */
function condition(c: Context, cmd: Command, form: 1 | 2 | 3 | 4) {
  const op = cmd.bits(54, 3)
  if (!op) return true
  const immediate = cmd.bits(55, 1) === 1
  switch (form) {
    case 1: // register in byte 3, the other in bytes 4–5
      return compare(
        op,
        reg(c, cmd.bits(39, 8)),
        regOrData(c, cmd, immediate, 31)
      )
    case 2: // registers in bytes 6 and 7
      return compare(op, reg(c, cmd.bits(15, 8)), reg(c, cmd.bits(7, 8)))
    case 3: // register in byte 2, the other in bytes 6–7
      return compare(
        op,
        reg(c, cmd.bits(47, 8)),
        regOrData(c, cmd, immediate, 15)
      )
    case 4: // general register in byte 1's low nibble, the other in bytes 4–5
      return compare(
        op,
        gprm(c, cmd.bits(51, 4)),
        regOrData(c, cmd, immediate, 31)
      )
  }
}

function linkSubset(cmd: Command): Link | null {
  const code = cmd.bits(4, 5)
  if (code > 0x10) return null
  return { op: "subset", code: code as LinkCode, button: cmd.bits(15, 6) }
}

function link(cmd: Command): Link | null {
  const button = cmd.bits(15, 6)
  switch (cmd.bits(51, 4)) {
    case 1:
      return linkSubset(cmd)
    case 4:
      return { op: "pgcn", pgcn: cmd.bits(14, 15) }
    case 5:
      return { op: "pttn", pttn: cmd.bits(9, 10), button }
    case 6:
      return { op: "pgn", pgn: cmd.bits(6, 7), button }
    case 7:
      return { op: "cn", cn: cmd.bits(7, 8), button }
  }
  return null
}

function jump(cmd: Command): Link | null {
  switch (cmd.bits(51, 4)) {
    case 1:
      return { op: "exit" }
    case 2:
      return { op: "jumpTT", title: cmd.bits(22, 7) }
    case 3:
      return { op: "jumpVtsTT", title: cmd.bits(22, 7) }
    case 5:
      return { op: "jumpVtsPtt", title: cmd.bits(22, 7), ptt: cmd.bits(41, 10) }
    case 6:
      switch (cmd.bits(23, 2)) {
        case 0:
          return { op: "jumpSS", to: "fp" }
        case 1:
          return { op: "jumpSS", to: "vmgm", menu: cmd.bits(19, 4) }
        case 2:
          return {
            op: "jumpSS",
            to: "vtsm",
            vts: cmd.bits(31, 8),
            title: cmd.bits(39, 8),
            menu: cmd.bits(19, 4),
          }
        case 3:
          return { op: "jumpSS", to: "vmgmPgc", pgcn: cmd.bits(46, 15) }
      }
      return null
    case 8: {
      const rsmCell = cmd.bits(31, 8)
      switch (cmd.bits(23, 2)) {
        case 0:
          return { op: "callSS", to: "fp", rsmCell }
        case 1:
          return { op: "callSS", to: "vmgm", menu: cmd.bits(19, 4), rsmCell }
        case 2:
          return { op: "callSS", to: "vtsm", menu: cmd.bits(19, 4), rsmCell }
        case 3:
          return {
            op: "callSS",
            to: "vmgmPgc",
            pgcn: cmd.bits(46, 15),
            rsmCell,
          }
      }
      return null
    }
  }
  return null
}

/** Set operations on a general register: mov, swp, add, sub, mul, div, mod, rnd, and, or, xor. */
function setOp(
  c: Context,
  op: number,
  target: number,
  swapWith: number,
  data: number
) {
  const value = gprm(c, target)
  switch (op) {
    case 1:
      setGprm(c, target, data)
      break
    case 2: // swap: the other register gets this one's value
      setGprm(c, swapWith, value)
      setGprm(c, target, data)
      break
    case 3:
      setGprm(c, target, Math.min(0xffff, value + data))
      break
    case 4:
      setGprm(c, target, Math.max(0, value - data))
      break
    case 5:
      setGprm(c, target, Math.min(0xffff, value * data))
      break
    case 6:
      setGprm(c, target, data ? Math.floor(value / data) : 0xffff)
      break
    case 7:
      setGprm(c, target, data ? value % data : 0xffff)
      break
    case 8: // a random number from 1 to data
      setGprm(c, target, 1 + Math.floor(c.random() * Math.max(1, data)))
      break
    case 9:
      setGprm(c, target, value & data)
      break
    case 10:
      setGprm(c, target, value | data)
      break
    case 11:
      setGprm(c, target, value ^ data)
      break
  }
}

/** Set system registers (audio/subpicture/angle, the navigation timer, register mode, the highlighted button). */
function systemSet(c: Context, cmd: Command, cond: boolean): Link | null {
  const immediate = cmd.bits(60, 1) === 1
  switch (cmd.bits(59, 4)) {
    case 1: // SetSTN: SPRM 1–3 (audio, subpicture, angle), each when its byte's top bit is set
      for (let i = 1; i <= 3; i++) {
        if (cmd.bits(63 - (2 + i) * 8, 1)) {
          const value = regOrData7(c, cmd, immediate, 47 - i * 8)
          if (cond) c.regs.sprm[i] = value
        }
      }
      break
    case 2: {
      // SetNVTMR: the navigation timer (seconds) and the title PGC it jumps to
      const time = regOrData(c, cmd, immediate, 47)
      const pgcn = cmd.bits(23, 8)
      if (cond) {
        c.regs.sprm[9] = time
        c.regs.sprm[10] = pgcn
      }
      break
    }
    case 3: {
      // SetGPRMMD: a general register's mode (counter or register) and value
      const value = regOrData(c, cmd, immediate, 47)
      const n = cmd.bits(19, 4)
      c.regs.counter[n] = cmd.bits(23, 1) === 1
      if (cond) setGprm(c, n, value)
      break
    }
    case 6: // SetHL_BTNN: the highlighted button (× 1024)
      if (cond) c.regs.sprm[8] = regOrData(c, cmd, immediate, 31)
      break
  }
  return cmd.bits(51, 4) ? link(cmd) : null
}

/** One command: a link (end of the list), a line to go to, "break", or null to go on. */
function step(
  c: Context,
  hex: string
): Link | { goto: number } | "break" | null {
  const cmd = new Command(hex)
  switch (cmd.bits(63, 3)) {
    case 0: {
      // Special: nop, goto, break, set temporary parental level and goto
      const cond = condition(c, cmd, 1)
      if (!cond) return null
      switch (cmd.bits(51, 4)) {
        case 1:
          return { goto: cmd.bits(7, 8) }
        case 2:
          return "break"
        case 3:
          c.regs.sprm[13] = cmd.bits(11, 4)
          return { goto: cmd.bits(7, 8) }
      }
      return null
    }
    case 1: {
      // Link or jump (bit 60)
      if (cmd.bits(60, 1)) return condition(c, cmd, 2) ? jump(cmd) : null
      return condition(c, cmd, 1) ? link(cmd) : null
    }
    case 2:
      return systemSet(c, cmd, condition(c, cmd, 2))
    case 3: {
      // Set (then maybe link), compared first
      const cond = condition(c, cmd, 3)
      const immediate = cmd.bits(60, 1) === 1
      if (cond)
        setOp(
          c,
          cmd.bits(59, 4),
          cmd.bits(35, 4),
          cmd.bits(19, 4),
          regOrData(c, cmd, immediate, 31)
        )
      return cond && cmd.bits(51, 4) ? link(cmd) : null
    }
    case 4: {
      // Set, then compare and link by sub-instruction
      const immediate = cmd.bits(60, 1) === 1
      setOp(
        c,
        cmd.bits(59, 4),
        cmd.bits(51, 4),
        cmd.bits(35, 4),
        regOrData(c, cmd, immediate, 47)
      )
      return condition(c, cmd, 4) ? linkSubset(cmd) : null
    }
    case 5: {
      // Compare, then set and link by sub-instruction
      const cond = condition(c, cmd, 4)
      if (!cond) return null
      const immediate = cmd.bits(60, 1) === 1
      setOp(
        c,
        cmd.bits(59, 4),
        cmd.bits(51, 4),
        cmd.bits(35, 4),
        regOrData(c, cmd, immediate, 47)
      )
      return linkSubset(cmd)
    }
    case 6: {
      // Compare then set; link by sub-instruction always
      const cond = condition(c, cmd, 4)
      const immediate = cmd.bits(60, 1) === 1
      if (cond)
        setOp(
          c,
          cmd.bits(59, 4),
          cmd.bits(51, 4),
          cmd.bits(35, 4),
          regOrData(c, cmd, immediate, 47)
        )
      return linkSubset(cmd)
    }
  }
  return null
}

/**
 * Runs a command list; returns the link that ends it, or null when it runs off the end (or breaks). Lines are
 * 1-based for goto. A list that loops is stopped after `budget` commands.
 */
export function run(
  commands: readonly string[],
  regs: Registers,
  {
    now = Date.now,
    random = Math.random,
    budget = 10_000,
  }: { now?: () => number; random?: () => number; budget?: number } = {}
): Link | null {
  const c: Context = { regs, now, random }
  let i = 0
  for (let steps = 0; i < commands.length && steps < budget; steps++) {
    const result = step(c, commands[i])
    if (result === "break") return null
    if (result === null) {
      i++
      continue
    }
    if ("goto" in result) {
      i = result.goto - 1
      continue
    }
    if (result.op === "subset" && result.code === LinkCode.NoLink) {
      // LinkNoLink with a button: just highlight it
      if (result.button) regs.sprm[8] = result.button << 10
      i++
      continue
    }
    return result
  }
  return null
}

/** A command as text, for logs and tests ("LinkPGCN 8", "JumpVTS_PTT 1:3"…). */
export function describe(hex: string): string {
  const regs = newRegisters()
  const link = run([hex], regs, { now: () => 0, random: () => 0 })
  if (!link) return "(no link)"
  switch (link.op) {
    case "subset":
      return `Link ${LINK_NAMES[link.code] ?? link.code}${link.button ? ` button ${link.button}` : ""}`
    case "pgcn":
      return `LinkPGCN ${link.pgcn}`
    case "pttn":
      return `LinkPTTN ${link.pttn}`
    case "pgn":
      return `LinkPGN ${link.pgn}`
    case "cn":
      return `LinkCN ${link.cn}`
    case "exit":
      return "Exit"
    case "jumpTT":
      return `JumpTT ${link.title}`
    case "jumpVtsTT":
      return `JumpVTS_TT ${link.title}`
    case "jumpVtsPtt":
      return `JumpVTS_PTT ${link.title}:${link.ptt}`
    case "jumpSS":
    case "callSS": {
      const name = link.op === "jumpSS" ? "JumpSS" : "CallSS"
      if (link.to === "fp") return `${name} FP`
      if (link.to === "vmgm") return `${name} VMGM menu ${link.menu}`
      if (link.to === "vmgmPgc") return `${name} VMGM PGC ${link.pgcn}`
      return `${name} VTSM menu ${link.menu}`
    }
  }
}

const LINK_NAMES: Record<number, string> = {
  1: "TopC",
  2: "NextC",
  3: "PrevC",
  5: "TopPG",
  6: "NextPG",
  7: "PrevPG",
  9: "TopPGC",
  10: "NextPGC",
  11: "PrevPGC",
  12: "GoUpPGC",
  13: "TailPGC",
  16: "RSM",
}
