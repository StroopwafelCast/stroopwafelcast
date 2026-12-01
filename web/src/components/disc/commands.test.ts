import { describe, expect, it } from "vitest"
import { describe as text, LinkCode, newRegisters, run } from "./commands"

const fixed = { now: () => 0, random: () => 0.5 }

describe("DVD commands", () => {
  it("decodes the links of Man of Steel's menu buttons", () => {
    expect(text("2004000000000008")).toBe("LinkPGCN 8") // Play
    expect(text("3005000100010000")).toBe("JumpVTS_PTT 1:1") // scene 1
    expect(text("3005000600010000")).toBe("JumpVTS_PTT 1:6")
    expect(text("200100000000000d")).toBe("Link TailPGC") // Main menu
    expect(text("2006000000000002")).toBe("LinkPGN 2") // Next page
  })

  it("sets the audio stream and links in one command", () => {
    const regs = newRegisters()
    regs.sprm[1] = 3
    expect(run(["5104008100000004"], regs, fixed)).toEqual({
      op: "pgcn",
      pgcn: 4,
    })
    expect(regs.sprm[1]).toBe(1)
  })

  it("moves a value into a register, then links by sub-instruction", () => {
    const regs = newRegisters()
    expect(run(["710100080015000d"], regs, fixed)).toEqual({
      op: "subset",
      code: LinkCode.TailPGC,
      button: 0,
    })
    expect(regs.gprm[8]).toBe(21)
  })

  it("compares and goes to a line", () => {
    // if (GPRM1 == 5) goto 3; LinkPGCN 1; LinkPGCN 2
    const list = ["00a1000100050003", "2004000000000001", "2004000000000002"]
    const regs = newRegisters()
    regs.gprm[1] = 5
    expect(run(list, regs, fixed)).toEqual({ op: "pgcn", pgcn: 2 })
    regs.gprm[1] = 4
    expect(run(list, regs, fixed)).toEqual({ op: "pgcn", pgcn: 1 })
  })

  it("adds without passing 0xffff and stops a list that loops", () => {
    const regs = newRegisters()
    regs.gprm[2] = 0xfffe
    expect(run(["73000002000a0000"], regs, fixed)).toBeNull()
    expect(regs.gprm[2]).toBe(0xffff)
    // goto 1 forever
    expect(run(["0001000000000001"], regs, { ...fixed, budget: 50 })).toBeNull()
  })

  it("reads system registers as operands", () => {
    // if (SPRM1 == 2) LinkPGCN 7: link with compare form 1, register 0x81 against immediate 2
    const regs = newRegisters()
    regs.sprm[1] = 2
    expect(run(["20a4008100020007"], regs, fixed)).toEqual({
      op: "pgcn",
      pgcn: 7,
    })
    regs.sprm[1] = 1
    expect(run(["20a4008100020007"], regs, fixed)).toBeNull()
  })
})
