import { describe, expect, it } from "vitest"
import { issuerOf, partsOf, presetOf } from "./sign-in-provider"

const authentik = presetOf("authentik")
const keycloak = presetOf("keycloak")

describe("issuerOf", () => {
  it("puts the address and the part together", () => {
    expect(issuerOf(authentik, "auth.test/", " films ")).toBe(
      "https://auth.test/application/o/films/"
    )
    expect(issuerOf(keycloak, "http://auth.test:8080", "thuis")).toBe(
      "http://auth.test:8080/realms/thuis"
    )
    expect(issuerOf(presetOf("authelia"), "https://auth.test/", "")).toBe(
      "https://auth.test"
    )
  })

  it("takes a pasted issuer or configuration address", () => {
    expect(
      issuerOf(
        authentik,
        "https://auth.test/application/o/films/.well-known/openid-configuration",
        "stroopwafelcast"
      )
    ).toBe("https://auth.test/application/o/films")
    expect(issuerOf(keycloak, "https://auth.test/realms/thuis", "")).toBe(
      "https://auth.test/realms/thuis"
    )
  })

  it("is empty without an address", () =>
    expect(issuerOf(authentik, " ", "films")).toBe(""))
})

describe("partsOf", () => {
  it("gives back what was typed", () => {
    for (const [preset, address, part] of [
      [authentik, "https://auth.test", "films"],
      [keycloak, "https://auth.test/auth", "mijn huis"],
      [presetOf("pocket-id"), "https://id.test", ""],
    ] as const)
      expect(partsOf(preset, issuerOf(preset, address, part))).toEqual({
        address,
        part,
      })
  })
})
