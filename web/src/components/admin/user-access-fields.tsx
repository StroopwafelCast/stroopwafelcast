import { useId } from "react"
import { $api, type Schemas } from "@/api/client"
import { Checkbox } from "@/components/ui/checkbox"
import { Field, FieldLabel } from "@/components/ui/field"
import { RadioGroup, RadioGroupItem } from "@/components/ui/radio-group"
import {
  Select,
  SelectContent,
  SelectItem,
  SelectTrigger,
  SelectValue,
} from "@/components/ui/select"

export type UserAccess = Schemas["UserAccess"]

export const EVERYTHING: UserAccess = {
  allLibraries: true,
  libraryIds: [],
  liveTv: true,
  radio: true,
  maxAge: null,
  showUnrated: false,
}

/** The ages ratings use (Kijkwijzer, FSK, BBFC, MPA, TV Parental Guidelines…). */
const AGES = [0, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17]
const NO_LIMIT = "none"
const ageLabel = (value: string) =>
  value === NO_LIMIT
    ? "No limit"
    : value === "0"
      ? "All ages only"
      : `Up to ${value}`

function Row({
  label,
  checked,
  disabled,
  onChange,
}: {
  label: string
  checked: boolean
  disabled?: boolean
  onChange: (on: boolean) => void
}) {
  return (
    <label className="flex cursor-pointer items-center gap-2 px-2 py-1 text-xs hover:bg-muted/60 has-disabled:cursor-default has-disabled:opacity-60">
      <Checkbox
        checked={checked}
        disabled={disabled}
        onCheckedChange={onChange}
      />
      <span className="min-w-0 truncate">{label}</span>
    </label>
  )
}

/** What a person sees and plays: all libraries (also later ones) or some, Live TV and Radio. */
export function UserAccessFields({
  value,
  onChange,
}: {
  value: UserAccess
  onChange: (value: UserAccess) => void
}) {
  const id = useId()
  const libraries = $api.useQuery("get", "/api/libraries")
  return (
    <>
      <Field>
        <FieldLabel>Access</FieldLabel>
        <div
          className="max-h-56 overflow-y-auto rounded-md border py-1"
          data-testid="user-access"
        >
          <Row
            label="All libraries"
            checked={value.allLibraries}
            disabled={!libraries.data}
            onChange={(on) =>
              onChange({
                ...value,
                allLibraries: on,
                // Turned off: starts from all of them ticked, to take some away.
                libraryIds: on ? [] : (libraries.data ?? []).map((l) => l.id),
              })
            }
          />
          <div className="pl-5">
            {libraries.data?.map((l) => (
              <Row
                key={l.id}
                label={l.name}
                checked={value.allLibraries || value.libraryIds.includes(l.id)}
                disabled={value.allLibraries}
                onChange={(on) =>
                  onChange({
                    ...value,
                    libraryIds: on
                      ? [...value.libraryIds, l.id]
                      : value.libraryIds.filter((id) => id !== l.id),
                  })
                }
              />
            ))}
          </div>
          <Row
            label="Live TV"
            checked={value.liveTv}
            onChange={(liveTv) => onChange({ ...value, liveTv })}
          />
          <Row
            label="Radio"
            checked={value.radio}
            onChange={(radio) => onChange({ ...value, radio })}
          />
        </div>
      </Field>
      <Field>
        <FieldLabel htmlFor={`${id}-age`}>Age limit</FieldLabel>
        <Select
          value={value.maxAge == null ? NO_LIMIT : String(value.maxAge)}
          onValueChange={(v) =>
            v &&
            onChange({ ...value, maxAge: v === NO_LIMIT ? null : Number(v) })
          }
        >
          <SelectTrigger id={`${id}-age`} className="w-full">
            <SelectValue>{ageLabel}</SelectValue>
          </SelectTrigger>
          <SelectContent>
            {[NO_LIMIT, ...AGES.map(String)].map((v) => (
              <SelectItem key={v} value={v}>
                {ageLabel(v)}
              </SelectItem>
            ))}
          </SelectContent>
        </Select>
      </Field>
      {value.maxAge != null && (
        <Field>
          <FieldLabel id={`${id}-unrated`}>
            Movies and shows without a rating
          </FieldLabel>
          <RadioGroup
            aria-labelledby={`${id}-unrated`}
            value={value.showUnrated ? "show" : "hide"}
            onValueChange={(v) =>
              onChange({ ...value, showUnrated: v === "show" })
            }
            className="flex gap-4"
          >
            {(["hide", "show"] as const).map((v) => (
              <label
                key={v}
                className="flex cursor-pointer items-center gap-2 text-xs"
              >
                <RadioGroupItem value={v} />
                {v === "hide" ? "Hide" : "Show"}
              </label>
            ))}
          </RadioGroup>
        </Field>
      )}
    </>
  )
}
