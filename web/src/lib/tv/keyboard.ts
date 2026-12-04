/**
 * The console's keyboard on text fields in the TV layout. It comes up when focus moves onto a field during a press,
 * and then has the D-pad until B: moved onto by the D-pad, every field opened it, ↑ stopped at the keyboard's top
 * row, and A on a field already focused (the sign-in page's username) opened nothing (the user's Xbox, 2026-12-04).
 * So the D-pad moves onto a field quietly (`inputmode="none"` while it's there), A opens the keyboard (the field
 * focused again during the press), and Enter on it goes on to the form's next field with its keyboard.
 */

const NOT_TEXT = new Set([
  "button",
  "checkbox",
  "color",
  "file",
  "hidden",
  "image",
  "radio",
  "range",
  "reset",
  "submit",
])

export type TextField = HTMLInputElement | HTMLTextAreaElement

/** A field the keyboard types into (not a checkbox, button and the like), that can be typed into now. */
export function isTextField(el: unknown): el is TextField {
  if (el instanceof HTMLTextAreaElement) return !el.readOnly && !el.disabled
  return (
    el instanceof HTMLInputElement &&
    !NOT_TEXT.has(el.type) &&
    !el.readOnly &&
    !el.disabled
  )
}

/** The field's own inputmode ("" for none) while the D-pad keeps it at "none". */
const OWN_MODE = "tvInputmode"

function speak(el: TextField) {
  const own = el.dataset[OWN_MODE]
  if (own === undefined) return
  delete el.dataset[OWN_MODE]
  if (own) el.setAttribute("inputmode", own)
  else el.removeAttribute("inputmode")
}

/** Before the D-pad focuses a field: no keyboard for it until A (its own inputmode back when focus leaves). */
export function quiet(el: TextField) {
  if (el.dataset[OWN_MODE] !== undefined) return
  el.dataset[OWN_MODE] = el.getAttribute("inputmode") ?? ""
  el.setAttribute("inputmode", "none")
  el.addEventListener("blur", () => speak(el), { once: true })
}

/** A on a field, or Enter on the one before: its keyboard, by focusing it during the press. */
export function openKeyboard(el: TextField) {
  speak(el)
  if (document.activeElement === el) el.blur()
  el.focus({ preventScroll: true })
  el.click()
}

/** The form's next text field after this one, if any (where Enter on the keyboard goes instead of sending it). */
export function nextField(el: TextField): TextField | null {
  const form = el.form
  if (!form) return null
  const fields = Array.from(form.elements).filter(
    (f): f is TextField => isTextField(f) && f.getClientRects().length > 0
  )
  const at = fields.indexOf(el)
  return at < 0 ? null : (fields[at + 1] ?? null)
}
