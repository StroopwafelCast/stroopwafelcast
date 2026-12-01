import type { Schemas } from "@/api/client"
import {
  LinkCode,
  newRegisters,
  run,
  type Link,
  type Registers,
} from "./commands"

export type Program = Schemas["DvdProgram"]
export type Pgc = Schemas["DvdProgramPgc"]
export type Cell = Schemas["DvdProgramCell"]

/** First play, the disc's top menus (VMG), a title set's menus, or a title. */
export type Domain = "FP" | "VMGM" | "VTSM" | "TT"

/** Menu types of entry PGCs. */
export const Menu = {
  Title: 2,
  Root: 3,
  Subpicture: 4,
  Audio: 5,
  Angle: 6,
  Chapters: 7,
} as const

/**
 * What the page shows next:
 * - a menu cell (its picture, music and buttons come from the server, prepared by `key`); after it plays, it holds for
 *   `still` seconds (255: until a button is pressed), then the page calls `cellEnded`;
 * - a title, played by the film player from `start` (seconds into the PGC) with logical audio stream `audio`; the page
 *   calls `titleEnded` at its end or `menuCall` from its Disc menu button;
 * - nothing more (the disc stopped).
 */
export type Output =
  | {
      kind: "menu"
      vts: number
      pgc: Pgc
      cell: Cell
      cellNumber: number
      still: number
    }
  | {
      kind: "title"
      vts: number
      pgcn: number
      pgc: Pgc
      start: number
      audio: number | null
      /** The angle its angle blocks play (SPRM 3). */
      angle: number
      /** The subtitles (SPRM 2): the logical stream, and whether they're on (else only its forced lines). */
      subtitle: { stream: number; shown: boolean } | null
      main: boolean
    }
  | { kind: "stop" }

export type MenuOutput = Extract<Output, { kind: "menu" }>

/** Where the disc returns to after a menu called from a title (LinkRSM). */
export type Resume = { vts: number; pgcn: number; time: number }

/** What's kept per user between visits: the registers and where to resume. */
export type Snapshot = { gprm: number[]; sprm: number[]; rsm: Resume | null }

type Position = { domain: Domain; vts: number; pgcn: number; cell: number }

/** A disc whose commands loop or link endlessly gives up after this many links in one step. */
const LINK_BUDGET = 500

/** Title PGCs shorter than this (dispatchers between menus) run without the film player. */
export const SHORT_TITLE = 2

/** The language as a DVD register holds it: two ASCII letters. */
export function languageCode(lang: string) {
  return lang.length >= 2 ? (lang.charCodeAt(0) << 8) | lang.charCodeAt(1) : 0
}

export function programStart(pgc: Pgc, pgn: number) {
  const first = pgc.programs[pgn - 1] ?? 1
  return cellStart(pgc, first)
}

/** SPRM 2: subpicture stream 0–31 (62: none) and, in bit 6, whether it's shown. */
function subtitleOf(sprm2: number) {
  const stream = sprm2 & 0x3f
  return stream < 32 ? { stream, shown: (sprm2 & 0x40) !== 0 } : null
}

/** An angle block's second or later cell: the same stretch of the title as its first cell, another angle. */
function otherAngle(cell: Cell | undefined) {
  return cell?.blockType === 1 && (cell.blockMode ?? 0) >= 2
}

/** Seconds into the PGC that cell `n` (1-based) starts at. An angle block counts once. */
export function cellStart(pgc: Pgc, n: number) {
  // Another angle's cell starts where its block does.
  while (n > 1 && otherAngle(pgc.cells[n - 1])) n--
  let t = 0
  for (let i = 0; i < n - 1 && i < pgc.cells.length; i++)
    if (!otherAngle(pgc.cells[i])) t += pgc.cells[i].duration
  return t
}

/** The cell (1-based) playing at `time` seconds into the PGC (of an angle block, its first cell). */
export function cellAt(pgc: Pgc, time: number) {
  let t = 0
  for (let i = 0; i < pgc.cells.length; i++) {
    if (otherAngle(pgc.cells[i])) continue
    t += pgc.cells[i].duration
    if (time < t) return i + 1
  }
  return Math.max(1, pgc.cells.length)
}

/**
 * The cell (1-based) to play for angle `angle` when the disc reaches cell `n`: of an angle block (`n` its first cell),
 * the block's `angle`th cell, or its last when it has fewer; any other cell is itself.
 */
export function angleCell(pgc: Pgc, n: number, angle: number) {
  const first = pgc.cells[n - 1]
  if (first?.blockType !== 1 || first.blockMode !== 1) return n
  let last = n
  while (last < pgc.cells.length && otherAngle(pgc.cells[last])) {
    last++
    if (pgc.cells[last - 1].blockMode === 3) break
  }
  return Math.min(last, n + Math.max(1, angle) - 1)
}

/**
 * The DVD virtual machine: registers, where the disc is (domain, title set, PGC, cell), resume information, and the
 * rules that move between them. Pure: the page feeds it what happened (a cell ended, a button was pressed, a title
 * ended) and shows what it returns.
 */
export class DvdMachine {
  readonly program: Program
  regs: Registers
  rsm: Resume | null = null
  private pos: Position = { domain: "FP", vts: 0, pgcn: 0, cell: 0 }
  private links = 0
  private readonly now: () => number
  private readonly random: () => number

  constructor(
    program: Program,
    {
      languages = ["en"],
      now = Date.now,
      random = Math.random,
    }: {
      languages?: readonly string[]
      now?: () => number
      random?: () => number
    } = {}
  ) {
    this.program = program
    this.now = now
    this.random = random
    this.regs = newRegisters()
    const menuLanguages = new Set(
      [...program.vmg.menus, ...program.titleSets.flatMap((s) => s.menus)].map(
        (l) => l.language
      )
    )
    const audioLanguages = new Set(
      program.titleSets.flatMap((s) => s.audio.map((a) => a.language))
    )
    const pick = (have: Set<string | null>) =>
      languages
        .map((l) => l.slice(0, 2).toLowerCase())
        .find((l) => have.has(l)) ??
      (have.has("en") ? "en" : ([...have].find(Boolean) ?? "en"))
    const s = this.regs.sprm
    s[0] = languageCode(pick(menuLanguages)) // menu language
    s[1] = 0 // audio stream
    s[2] = 62 // subpicture: none, not shown
    s[3] = 1 // angle
    s[4] = 1 // title
    s[5] = 1 // title in its title set
    s[7] = 1 // chapter
    s[8] = 1 << 10 // highlighted button
    s[12] = languageCode("nl") // parental country
    s[13] = 15 // parental level: no limit
    s[14] = 3 << 10 // player video: 16:9, normal display
    s[15] = 0x5000 // audio capabilities: AC-3 and MPEG
    s[16] = languageCode(pick(audioLanguages)) // preferred audio language
    s[18] = languageCode(languages[0]?.slice(0, 2).toLowerCase() ?? "en") // preferred subtitle language
    s[20] = regionOf(program.vmg.regionMask)
  }

  /** Where the disc is (for the page and for tests). */
  get position(): Readonly<Position> {
    return this.pos
  }

  /** The menu language the disc shows (two letters). */
  get language() {
    const v = this.regs.sprm[0]
    return String.fromCharCode(v >> 8, v & 0xff)
  }

  /** The highlighted button (1-based). */
  get button() {
    return this.regs.sprm[8] >> 10
  }

  /** Highlights a button (the disc remembers it, SPRM 8). */
  select(n: number) {
    this.regs.sprm[8] = n << 10
  }

  /**
   * What the viewer picked in the film player, kept as the disc's own choice (SPRM 1–3), so its menus, Resume and the
   * saved state see it: the logical audio stream (0–7), the angle (1–9).
   */
  setStreams(streams: {
    audio?: number | null
    angle?: number
    subtitle?: { stream: number; shown: boolean } | null
  }) {
    if (streams.audio != null) this.regs.sprm[1] = streams.audio & 7
    if (streams.subtitle)
      this.regs.sprm[2] =
        (streams.subtitle.stream & 0x1f) | (streams.subtitle.shown ? 0x40 : 0)
    if (streams.angle != null)
      this.regs.sprm[3] = Math.min(9, Math.max(1, streams.angle))
  }

  /** Where Resume goes (leaving a title, or the film's resume point when nothing better is known). */
  setResume(rsm: Resume | null) {
    this.rsm = rsm
  }

  snapshot(): Snapshot {
    return {
      gprm: [...this.regs.gprm],
      sprm: [...this.regs.sprm],
      rsm: this.rsm,
    }
  }

  /** Brings back what a snapshot saved: the registers the disc sets and where to resume. */
  restore(snapshot: Snapshot) {
    snapshot.gprm.forEach((v, i) => {
      if (i < 16) this.regs.gprm[i] = v & 0xffff
    })
    // The disc's choices (audio, subtitles, angle, title context, button); the player's own settings stay ours.
    for (const i of [1, 2, 3, 4, 5, 6, 7, 8]) {
      if (snapshot.sprm[i] !== undefined)
        this.regs.sprm[i] = snapshot.sprm[i] & 0xffff
    }
    this.rsm = snapshot.rsm
  }

  // ---- Starting ------------------------------------------------------------------------------

  /** Inserting the disc: first play (or the title menu when there's none). */
  start(): Output {
    this.links = 0
    if (this.program.vmg.firstPlay) {
      this.pos = { domain: "FP", vts: 0, pgcn: 0, cell: 0 }
      return this.playPgc()
    }
    return this.follow({ op: "jumpSS", to: "vmgm", menu: Menu.Title })
  }

  /** A title set's menu of this type (root by default), else the disc's title menu: the remote's Menu button. */
  menu(vts: number, type: number = Menu.Root): Output {
    this.links = 0
    if (vts > 0 && this.findMenu(vts, type))
      return this.follow({
        op: "jumpSS",
        to: "vtsm",
        vts,
        title: 0,
        menu: type,
      })
    return this.follow({ op: "jumpSS", to: "vmgm", menu: Menu.Title })
  }

  // ---- Events from the page ------------------------------------------------------------------

  /** A menu cell played and held its still: its cell command, then the next cell. */
  cellEnded(): Output {
    this.links = 0
    return this.afterCell()
  }

  /** A button was pressed. */
  activate(button: number, command: string): Output {
    this.links = 0
    this.select(button)
    const link = run([command], this.regs, {
      now: this.now,
      random: this.random,
    })
    return link ? this.follow(link) : this.current()
  }

  /** The film player reached the end of the title: its post commands decide what's next. */
  titleEnded(): Output {
    this.links = 0
    return this.pgcEnd()
  }

  /**
   * Whether the menu cell on screen, once it ends, plays itself again with nothing else changed: a motion menu that
   * loops. The page can then loop its clip in place (no reload, no gap). Asked of a copy: nothing here changes.
   */
  loopsBack(): boolean {
    if (this.pos.domain === "TT") return false
    const saved = {
      regs: structuredClone(this.regs),
      pos: { ...this.pos },
      rsm: this.rsm,
      links: this.links,
    }
    const registers = (r: Registers) => JSON.stringify([r.gprm, r.sprm])
    try {
      const next = this.cellEnded()
      return (
        next.kind === "menu" &&
        this.pos.domain === saved.pos.domain &&
        this.pos.vts === saved.pos.vts &&
        this.pos.pgcn === saved.pos.pgcn &&
        this.pos.cell === saved.pos.cell &&
        registers(this.regs) === registers(saved.regs)
      )
    } finally {
      this.regs = saved.regs
      this.pos = saved.pos
      this.rsm = saved.rsm
      this.links = saved.links
    }
  }

  /** The navigation timer the disc set (SetNVTMR, SPRM 9): seconds until it jumps, 0 when it's off. */
  navigationTimer(): number {
    return this.pos.domain === "TT" ? this.regs.sprm[9] : 0
  }

  /** The navigation timer ran out while the title played: the disc goes to the PGC it named (SPRM 10). */
  navigationTimerExpired(): Output {
    this.links = 0
    const pgcn = this.regs.sprm[10]
    this.regs.sprm[9] = 0
    if (this.pos.domain !== "TT" || !pgcn) return this.current()
    return this.follow({ op: "pgcn", pgcn })
  }

  /** The Disc menu button during a title at `time` seconds into its PGC: resume there later. */
  menuCall(time: number): Output {
    this.links = 0
    const { vts, pgcn } = this.pos
    this.rsm = { vts, pgcn, time }
    return this.menu(vts, Menu.Root)
  }

  /** Straight into a title PGC at `time` (Continue Watching), with resume information for the menu. */
  playAt(vts: number, pgcn: number, time: number): Output {
    this.links = 0
    this.pos = { domain: "TT", vts, pgcn, cell: 0 }
    this.setTitleRegisters(vts, pgcn)
    this.rsm = { vts, pgcn, time }
    return this.titleOutput(time)
  }

  /** Shows the current cell again (a button that didn't link anywhere). */
  current(): Output {
    const pgc = this.pgc()
    if (!pgc) return { kind: "stop" }
    if (this.pos.domain === "TT") return this.titleOutput(this.rsm?.time ?? 0)
    const cell = pgc.cells[this.pos.cell - 1]
    return cell ? this.menuOutput(pgc, cell) : { kind: "stop" }
  }

  // ---- Program chains ------------------------------------------------------------------------

  private titleSet(vts: number) {
    return this.program.titleSets[vts - 1]
  }

  /** The menus of a domain in the menu language (else the first language). */
  private menus(vts: number) {
    const languages =
      vts === 0 ? this.program.vmg.menus : (this.titleSet(vts)?.menus ?? [])
    return (
      (languages.find((l) => l.language === this.language) ?? languages[0])
        ?.pgcs ?? []
    )
  }

  private findMenu(vts: number, type: number) {
    const index = this.menus(vts).findIndex(
      (m) => m.entry && m.menuType === type
    )
    return index >= 0 ? index + 1 : 0
  }

  private pgc(pos: Position = this.pos): Pgc | null {
    switch (pos.domain) {
      case "FP":
        return this.program.vmg.firstPlay ?? null
      case "VMGM":
        return this.menus(0)[pos.pgcn - 1]?.pgc ?? null
      case "VTSM":
        return this.menus(pos.vts)[pos.pgcn - 1]?.pgc ?? null
      case "TT":
        return this.titleSet(pos.vts)?.pgcs[pos.pgcn - 1] ?? null
    }
  }

  /** Runs the PGC's pre commands, then plays from `cell` (1-based). */
  private playPgc(cell = 1): Output {
    const pgc = this.pgc()
    if (!pgc) return this.fallback()
    if (this.pos.domain === "TT") this.regs.sprm[6] = this.pos.pgcn
    const link = this.runCommands(pgc.pre)
    if (link) return this.follow(link)
    this.pos.cell = cell
    return this.playCell()
  }

  private playCell(): Output {
    const pgc = this.pgc()
    if (!pgc) return this.fallback()
    if (this.pos.cell < 1) this.pos.cell = 1
    // The rest of an angle block whose angle has played, then of a block the angle in SPRM 3.
    while (otherAngle(pgc.cells[this.pos.cell - 1])) this.pos.cell++
    this.pos.cell = angleCell(pgc, this.pos.cell, this.regs.sprm[3])
    if (this.pos.cell > pgc.cells.length) return this.pgcEnd()
    if (this.pos.domain === "TT") {
      // The film player plays the whole PGC; a short dispatcher is "played" here, its cell commands included.
      if (pgc.duration >= SHORT_TITLE)
        return this.titleOutput(cellStart(pgc, this.pos.cell))
      return this.afterCell()
    }
    return this.menuOutput(pgc, pgc.cells[this.pos.cell - 1])
  }

  private afterCell(): Output {
    const pgc = this.pgc()
    if (!pgc) return this.fallback()
    const cell = pgc.cells[this.pos.cell - 1]
    if (cell && cell.command > 0) {
      const command = pgc.cellCommands[cell.command - 1]
      const link = command ? this.runCommands([command]) : null
      if (link) return this.follow(link)
    }
    this.pos.cell++
    return this.playCell()
  }

  private pgcEnd(): Output {
    const pgc = this.pgc()
    if (!pgc) return this.fallback()
    const link = this.runCommands(pgc.post)
    if (link) return this.follow(link)
    if (pgc.next > 0) return this.follow({ op: "pgcn", pgcn: pgc.next })
    if (this.pos.domain === "TT") return this.menu(this.pos.vts, Menu.Root)
    // A menu with nowhere to go holds its last cell.
    const last = pgc.cells[pgc.cells.length - 1]
    if (!last) return { kind: "stop" }
    this.pos.cell = pgc.cells.length
    return { ...this.menuOutput(pgc, last), still: 255 }
  }

  private menuOutput(pgc: Pgc, cell: Cell): MenuOutput {
    const isLast = this.pos.cell === pgc.cells.length
    // The PGC's own still comes after its last cell; shown as that cell holding longer.
    const still =
      cell.still === 255 || (isLast && pgc.still === 255)
        ? 255
        : Math.min(254, cell.still + (isLast ? pgc.still : 0))
    return {
      kind: "menu",
      vts: this.pos.vts,
      pgc,
      cell,
      cellNumber: this.pos.cell,
      still,
    }
  }

  private titleOutput(start: number): Output {
    const pgc = this.pgc()!
    const { vts, pgcn } = this.pos
    const logical = this.regs.sprm[1] & 0x0f
    const audio =
      logical < 8 &&
      pgc.audio[logical] !== null &&
      pgc.audio[logical] !== undefined
        ? logical
        : null
    return {
      kind: "title",
      vts,
      pgcn,
      pgc,
      start,
      audio,
      angle: Math.max(1, this.regs.sprm[3] || 1),
      subtitle: subtitleOf(this.regs.sprm[2]),
      main: this.program.mainTitle === `${vts}:${pgcn}`,
    }
  }

  private runCommands(commands: readonly string[]) {
    return run(commands, this.regs, { now: this.now, random: this.random })
  }

  // ---- Titles --------------------------------------------------------------------------------

  /** Title `ttn` of title set `vts` from chapter `ptt` (pre commands run, from that chapter's program). */
  private playTitle(vts: number, ttn: number, ptt: number): Output {
    const parts = this.titleSet(vts)?.parts[ttn - 1]
    const part = parts?.[ptt - 1] ?? parts?.[0]
    if (!part) return this.fallback()
    this.pos = { domain: "TT", vts, pgcn: part.pgcn, cell: 0 }
    const s = this.regs.sprm
    const global = this.program.vmg.titles.findIndex(
      (t) => t.vts === vts && t.vtsTitle === ttn
    )
    if (global >= 0) s[4] = global + 1
    s[5] = ttn
    s[7] = ptt
    const pgc = this.pgc()
    if (!pgc) return this.fallback()
    return this.playPgc(pgc.programs[part.pgn - 1] ?? 1)
  }

  private setTitleRegisters(vts: number, pgcn: number) {
    const sets = this.titleSet(vts)
    const ttn =
      (sets?.parts.findIndex((p) => p.some((x) => x.pgcn === pgcn)) ?? -1) + 1
    if (ttn > 0) {
      this.regs.sprm[5] = ttn
      const global = this.program.vmg.titles.findIndex(
        (t) => t.vts === vts && t.vtsTitle === ttn
      )
      if (global >= 0) this.regs.sprm[4] = global + 1
    }
    this.regs.sprm[6] = pgcn
  }

  // ---- Links ---------------------------------------------------------------------------------

  private follow(link: Link): Output {
    if (++this.links > LINK_BUDGET) return this.fallback()
    const pos = this.pos
    const pgc = this.pgc()
    if ("button" in link && link.button) this.select(link.button)
    switch (link.op) {
      case "subset":
        return this.subset(link.code)
      case "pgcn":
        this.pos = { ...pos, pgcn: link.pgcn, cell: 0 }
        return this.playPgc()
      case "pgn":
        if (!pgc) return this.fallback()
        if (pos.domain === "TT" && pgc.duration >= SHORT_TITLE)
          return this.titleOutput(programStart(pgc, link.pgn))
        this.pos = { ...pos, cell: pgc.programs[link.pgn - 1] ?? 1 }
        return this.playCell()
      case "cn":
        this.pos = { ...pos, cell: link.cn }
        return this.playCell()
      case "pttn":
        return pos.domain === "TT"
          ? this.playTitle(pos.vts, this.regs.sprm[5], link.pttn)
          : this.current()
      case "exit":
        return { kind: "stop" }
      case "jumpTT": {
        const title = this.program.vmg.titles[link.title - 1]
        return title
          ? this.playTitle(title.vts, title.vtsTitle, 1)
          : this.current()
      }
      case "jumpVtsTT":
        return this.playTitle(pos.vts, link.title, 1)
      case "jumpVtsPtt":
        return this.playTitle(pos.vts, link.title, link.ptt)
      case "jumpSS":
      case "callSS": {
        if (link.op === "callSS" && pos.domain === "TT" && pgc) {
          // Resume at the cell the command names, else where the title was (as far as the machine knows).
          const known =
            this.rsm?.vts === pos.vts && this.rsm.pgcn === pos.pgcn
              ? this.rsm.time
              : 0
          this.rsm = {
            vts: pos.vts,
            pgcn: pos.pgcn,
            time: link.rsmCell ? cellStart(pgc, link.rsmCell) : known,
          }
        }
        switch (link.to) {
          case "fp":
            this.pos = { domain: "FP", vts: 0, pgcn: 0, cell: 0 }
            return this.playPgc()
          case "vmgm": {
            const pgcn = this.findMenu(0, link.menu)
            if (!pgcn) return this.current()
            this.pos = { domain: "VMGM", vts: 0, pgcn, cell: 0 }
            return this.playPgc()
          }
          case "vmgmPgc":
            this.pos = { domain: "VMGM", vts: 0, pgcn: link.pgcn, cell: 0 }
            return this.playPgc()
          case "vtsm": {
            const vts = link.op === "jumpSS" ? link.vts || pos.vts : pos.vts
            if (link.op === "jumpSS" && link.title)
              this.regs.sprm[5] = link.title
            const pgcn = this.findMenu(vts, link.menu)
            if (!pgcn)
              return this.follow({ op: "jumpSS", to: "vmgm", menu: Menu.Title })
            this.pos = { domain: "VTSM", vts, pgcn, cell: 0 }
            return this.playPgc()
          }
        }
      }
    }
    return this.current()
  }

  private subset(code: LinkCode): Output {
    const pgc = this.pgc()
    if (!pgc) return this.fallback()
    const pos = this.pos
    const programOf = (cell: number) => {
      let pg = 1
      pgc.programs.forEach((first, i) => {
        if (first <= cell) pg = i + 1
      })
      return pg
    }
    switch (code) {
      case LinkCode.TopC:
        return this.playCell()
      case LinkCode.NextC:
        this.pos.cell++
        return this.playCell()
      case LinkCode.PrevC:
        this.pos.cell = Math.max(1, pos.cell - 1)
        return this.playCell()
      case LinkCode.TopPG:
        this.pos.cell = pgc.programs[programOf(pos.cell) - 1] ?? 1
        return this.playCell()
      case LinkCode.NextPG:
        this.pos.cell =
          pgc.programs[programOf(pos.cell)] ?? pgc.cells.length + 1
        return this.playCell()
      case LinkCode.PrevPG:
        this.pos.cell = pgc.programs[Math.max(0, programOf(pos.cell) - 2)] ?? 1
        return this.playCell()
      case LinkCode.TopPGC:
        return this.playPgc()
      case LinkCode.NextPGC:
        return pgc.next
          ? this.follow({ op: "pgcn", pgcn: pgc.next })
          : this.current()
      case LinkCode.PrevPGC:
        return pgc.prev
          ? this.follow({ op: "pgcn", pgcn: pgc.prev })
          : this.current()
      case LinkCode.GoUpPGC:
        return pgc.goUp
          ? this.follow({ op: "pgcn", pgcn: pgc.goUp })
          : this.current()
      case LinkCode.TailPGC:
        return this.pgcEnd()
      case LinkCode.RSM: {
        const rsm = this.rsm
        if (!rsm || !this.titleSet(rsm.vts)?.pgcs[rsm.pgcn - 1])
          return this.current()
        this.pos = { domain: "TT", vts: rsm.vts, pgcn: rsm.pgcn, cell: 0 }
        this.setTitleRegisters(rsm.vts, rsm.pgcn)
        return this.titleOutput(rsm.time)
      }
    }
    return this.current()
  }

  /**
   * When a disc's commands go nowhere (a loop, a missing PGC): the main title's root menu, else its title menu, else
   * stop.
   */
  private fallback(): Output {
    // Shown as it is, without running its commands again (they may be what loops).
    const vts = Number(this.program.mainTitle?.split(":")[0] ?? 0)
    const pgcn = vts ? this.findMenu(vts, Menu.Root) : 0
    if (pgcn) {
      this.links = 0
      this.pos = { domain: "VTSM", vts, pgcn, cell: 1 }
      const pgc = this.pgc()
      const cell = pgc?.cells[0]
      if (pgc && cell) return { ...this.menuOutput(pgc, cell), still: 255 }
    }
    return { kind: "stop" }
  }
}

/** The first region the disc allows (a set bit in its mask forbids that region), as SPRM 20 holds it. */
function regionOf(mask: number) {
  for (let i = 0; i < 8; i++) if (!(mask & (1 << i))) return 1 << i
  return 1
}
