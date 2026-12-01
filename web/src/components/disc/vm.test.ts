import { describe, expect, it } from "vitest"
import {
  angleCell,
  cellAt,
  cellStart,
  DvdMachine,
  type Cell,
  type Pgc,
  type Program,
} from "./vm"

// Commands, as a disc's buttons and chains carry them.
const JUMP_VTSM_ROOT = "3006000001830000" // JumpSS VTSM 1 menu 3
const CALL_VTSM_ROOT = "3008000000830000" // CallSS VTSM menu 3
const PLAY_CHAPTER_2 = "3005000200010000" // JumpVTS_PTT 1:2
const PLAY_EXTRA = "3003000000020000" // JumpVTS_TT 2
const PLAY_DISPATCHER = "3003000000030000" // JumpVTS_TT 3
const JUMP_TITLE_1 = "3003000000010000" // JumpVTS_TT 1
const LINK_RSM = "2001000000000010"
const LINK_PGCN_2 = "2004000000000002"
const LINK_PGCN_1 = "2004000000000001"
const LINK_PGN_2 = "2006000000000002"
const LINK_TAIL = "200100000000000d"
const AUDIO_1_THEN_PGCN_1 = "5104008100000001" // SetSTN audio 1; LinkPGCN 1

function cell(
  duration: number,
  still = 0,
  key: string | null = null,
  command = 0
): Cell {
  return { duration, still, command, key, blockMode: 0, blockType: 0 }
}

function pgc(
  cells: Cell[],
  { pre = [] as string[], post = [] as string[], programs = [1] } = {}
): Pgc {
  return {
    duration: cells.reduce((t, c) => t + c.duration, 0),
    programs,
    cells,
    pre,
    post,
    cellCommands: [],
    next: 0,
    prev: 0,
    goUp: 0,
    still: 0,
    mode: 0,
    audio: [0, 1, null, null, null, null, null, null],
    subpictures: [],
    palette: [],
  }
}

const video = { widescreen: true, pal: true, width: 720, height: 576 }

function disc({ rootPre = [] as string[] } = {}): Program {
  const root = pgc([cell(0.5, 255, "vtsm1-0-10")], { pre: rootPre })
  const chapters = pgc(
    [cell(0.5, 255, "vtsm1-11-20"), cell(0.5, 255, "vtsm1-21-30")],
    {
      programs: [1, 2],
      post: [LINK_PGCN_1],
    }
  )
  return {
    fileId: "f",
    itemId: "i",
    mainTitle: "1:1",
    state: null,
    position: 0,
    vmg: {
      firstPlay: pgc([], { pre: [JUMP_VTSM_ROOT] }),
      titles: [
        { vts: 1, vtsTitle: 1, parts: 3, angles: 1 },
        { vts: 1, vtsTitle: 2, parts: 1, angles: 1 },
        { vts: 1, vtsTitle: 3, parts: 1, angles: 1 },
      ],
      menus: [],
      menuVideo: video,
      regionMask: 0xfd,
    },
    titleSets: [
      {
        number: 1,
        menus: [
          { language: "fr", pgcs: [{ menuType: 3, entry: true, pgc: root }] },
          {
            language: "en",
            pgcs: [
              { menuType: 3, entry: true, pgc: root },
              { menuType: 0, entry: false, pgc: chapters },
            ],
          },
        ],
        pgcs: [
          pgc([cell(200), cell(200), cell(200)], {
            programs: [1, 2, 3],
            post: [CALL_VTSM_ROOT],
          }),
          pgc([cell(60)], { post: [CALL_VTSM_ROOT] }),
          pgc([cell(0.12)], { post: [JUMP_TITLE_1] }),
        ],
        parts: [
          [
            { pgcn: 1, pgn: 1 },
            { pgcn: 1, pgn: 2 },
            { pgcn: 1, pgn: 3 },
          ],
          [{ pgcn: 2, pgn: 1 }],
          [{ pgcn: 3, pgn: 1 }],
        ],
        video,
        menuVideo: video,
        audio: [
          { language: "en", coding: "ac3", channels: 6, extension: 1 },
          { language: "de", coding: "ac3", channels: 6, extension: 1 },
        ],
        subpictures: [],
      },
    ],
  }
}

const machine = (program = disc()) =>
  new DvdMachine(program, {
    languages: ["nl", "en"],
    now: () => 0,
    random: () => 0,
  })

describe("the DVD machine", () => {
  it("goes from first play to the root menu in the menu language", () => {
    const vm = machine()
    expect(vm.language).toBe("en") // no Dutch menus: English, not the first language unit (French)
    const out = vm.start()
    expect(out).toMatchObject({
      kind: "menu",
      vts: 1,
      still: 255,
      cell: { key: "vtsm1-0-10" },
    })
    expect(vm.position.domain).toBe("VTSM")
  })

  it("plays a chapter from a button, and its post commands bring back the menu", () => {
    const vm = machine()
    vm.start()
    expect(vm.activate(1, PLAY_CHAPTER_2)).toMatchObject({
      kind: "title",
      vts: 1,
      pgcn: 1,
      start: 200,
      main: true,
    })
    expect(vm.titleEnded()).toMatchObject({
      kind: "menu",
      cell: { key: "vtsm1-0-10" },
    })
  })

  it("resumes where the Disc menu was opened", () => {
    const vm = machine()
    vm.start()
    vm.activate(1, PLAY_CHAPTER_2)
    expect(vm.menuCall(321.5)).toMatchObject({
      kind: "menu",
      cell: { key: "vtsm1-0-10" },
    })
    expect(vm.activate(2, LINK_RSM)).toMatchObject({
      kind: "title",
      pgcn: 1,
      start: 321.5,
    })
    // A snapshot carries it to the next visit.
    const next = machine()
    next.restore(JSON.parse(JSON.stringify(vm.snapshot())))
    next.start()
    expect(next.activate(1, LINK_RSM)).toMatchObject({
      kind: "title",
      start: 321.5,
    })
  })

  it("ignores Resume when there's nothing to resume", () => {
    const vm = machine()
    vm.start()
    expect(vm.activate(1, LINK_RSM)).toMatchObject({
      kind: "menu",
      cell: { key: "vtsm1-0-10" },
    })
  })

  it("pages through a menu PGC and leaves it by its post commands", () => {
    const vm = machine()
    vm.start()
    expect(vm.activate(2, LINK_PGCN_2)).toMatchObject({
      kind: "menu",
      cell: { key: "vtsm1-11-20" },
    })
    expect(vm.activate(3, LINK_PGN_2)).toMatchObject({
      kind: "menu",
      cellNumber: 2,
      cell: { key: "vtsm1-21-30" },
    })
    expect(vm.button).toBe(3)
    expect(vm.activate(1, LINK_TAIL)).toMatchObject({
      kind: "menu",
      cell: { key: "vtsm1-0-10" },
    })
  })

  it("runs a short dispatcher title without the film player", () => {
    const vm = machine()
    vm.start()
    expect(vm.activate(1, PLAY_DISPATCHER)).toMatchObject({
      kind: "title",
      pgcn: 1,
      start: 0,
    })
  })

  it("plays an extra that isn't the main title", () => {
    const vm = machine()
    vm.start()
    expect(vm.activate(1, PLAY_EXTRA)).toMatchObject({
      kind: "title",
      pgcn: 2,
      main: false,
    })
  })

  it("passes the disc's audio choice to the title", () => {
    const vm = machine()
    vm.start()
    vm.activate(1, AUDIO_1_THEN_PGCN_1)
    expect(vm.activate(1, PLAY_CHAPTER_2)).toMatchObject({
      kind: "title",
      audio: 1,
    })
  })

  it("falls back to the root menu when a disc's commands loop", () => {
    // The root menu's pre commands link to itself forever.
    const vm = machine(disc({ rootPre: [LINK_PGCN_1] }))
    const out = vm.start()
    expect(out).toMatchObject({
      kind: "menu",
      cell: { key: "vtsm1-0-10" },
      still: 255,
    })
  })
})

describe("angle blocks", () => {
  // A 10 s cell, a two-angle block of 5 s, then 20 s.
  const angled = pgc([
    cell(10),
    { ...cell(5), blockType: 1, blockMode: 1 },
    { ...cell(5), blockType: 1, blockMode: 3 },
    cell(20),
  ])

  it("count once in the PGC's time, each angle starting with the block", () => {
    expect(cellStart(angled, 2)).toBe(10)
    expect(cellStart(angled, 3)).toBe(10)
    expect(cellStart(angled, 4)).toBe(15)
    expect(cellAt(angled, 12)).toBe(2)
    expect(cellAt(angled, 16)).toBe(4)
  })

  it("play the angle asked for, or the block's last when it has fewer", () => {
    expect(angleCell(angled, 2, 1)).toBe(2)
    expect(angleCell(angled, 2, 2)).toBe(3)
    expect(angleCell(angled, 2, 5)).toBe(3)
    expect(angleCell(angled, 1, 2)).toBe(1) // not a block
  })
})

describe("the navigation timer", () => {
  it("jumps to the PGC the disc named once it runs out during a title", () => {
    const vm = machine()
    const title = vm.playAt(1, 1, 30)
    expect(title.kind).toBe("title")
    expect(vm.navigationTimer()).toBe(0)
    vm.regs.sprm[9] = 60 // SetNVTMR 60 s → PGC 2
    vm.regs.sprm[10] = 2
    expect(vm.navigationTimer()).toBe(60)
    const next = vm.navigationTimerExpired()
    expect(next.kind === "title" && next.pgcn).toBe(2)
    expect(vm.navigationTimer()).toBe(0)
  })
})

describe("menus that loop", () => {
  it("are seen to come back to the same cell unchanged, so the page loops the clip itself", () => {
    const program = disc()
    const menus = program.titleSets[0].menus[1].pgcs
    // The second menu: a 2 s motion clip whose end plays it again.
    menus[1] = {
      ...menus[1],
      pgc: pgc([cell(2, 0, "vtsm1-40-50")], { post: [LINK_PGCN_2] }),
    }
    const vm = machine(program)
    vm.start()
    const looping = vm.activate(1, LINK_PGCN_2)
    expect(looping.kind === "menu" && looping.cell.key).toBe("vtsm1-40-50")
    const before = JSON.stringify([vm.regs, vm.position])
    expect(vm.loopsBack()).toBe(true)
    expect(JSON.stringify([vm.regs, vm.position])).toBe(before) // asked of a copy

    // The root menu holds its still: it never ends by itself.
    menus[1] = {
      ...menus[1],
      pgc: pgc([cell(2, 0, "vtsm1-40-50")], { post: [LINK_PGCN_1] }),
    }
    const other = machine(program)
    other.start()
    other.activate(1, LINK_PGCN_2)
    expect(other.loopsBack()).toBe(false)
  })
})
