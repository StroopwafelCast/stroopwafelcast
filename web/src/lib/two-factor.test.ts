import { describe, expect, it } from "vitest"
import { cleanCode } from "./two-factor"

describe("cleanCode", () => {
  it("keeps six digits of the app's code, pasted with a space too", () => {
    expect(cleanCode("123 456", false)).toBe("123456")
    expect(cleanCode("12a34567", false)).toBe("123456")
  })
  it("keeps a recovery code as typed, in capitals", () => {
    expect(cleanCode("k7mq-4xrt-2hpw", true)).toBe("K7MQ-4XRT-2HPW")
  })
})
