import { useEffect, useId, useState } from "react"
import { useQueries } from "@tanstack/react-query"
import { $api, fetchClient, unwrap, type LibraryType } from "@/api/client"
import { Icon } from "@/components/icon"
import { Field, FieldDescription, FieldLabel } from "@/components/ui/field"
import {
  Select,
  SelectContent,
  SelectItem,
  SelectTrigger,
  SelectValue,
} from "@/components/ui/select"
import { Switch } from "@/components/ui/switch"
import {
  Tooltip,
  TooltipContent,
  TooltipTrigger,
} from "@/components/ui/tooltip"
import { InfoIcon } from "@/lib/icons"
import type { LibraryOptions } from "@/lib/library-options"
import { METADATA_LANGUAGES } from "@/lib/metadata-languages"

interface Props {
  type: LibraryType
  options: LibraryOptions
  onChange: (options: LibraryOptions) => void
}

/** The library's folders as filled in. */
type Paths = { paths: string[] }

type Toggle = Exclude<keyof LibraryOptions, "metadataLanguage">

/** Makes the rows of switches, one for an option. */
function useSwitchRow({ options, onChange }: Props) {
  const formId = useId()
  return (
    id: string,
    option: Toggle,
    label: React.ReactNode,
    { testId, tip }: { testId?: string; tip?: React.ReactNode } = {}
  ) => (
    <Field orientation="horizontal">
      <Switch
        id={`${formId}-${id}`}
        checked={options[option]}
        onCheckedChange={(on) => onChange({ ...options, [option]: on })}
        data-testid={testId}
      />
      {tip ? (
        <Tooltip>
          <TooltipTrigger
            render={
              <FieldLabel htmlFor={`${formId}-${id}`} className="font-normal" />
            }
          >
            {label}
            <Icon icon={InfoIcon} className="size-3.5 text-muted-foreground" />
          </TooltipTrigger>
          <TooltipContent className="block">{tip}</TooltipContent>
        </Tooltip>
      ) : (
        <FieldLabel htmlFor={`${formId}-${id}`} className="font-normal">
          {label}
        </FieldLabel>
      )}
    </Field>
  )
}

/** Where a library's descriptions and pictures come from. */
export function LibraryMetadataOptions(props: Props) {
  const { type, options, onChange } = props
  const switchRow = useSwitchRow(props)
  const defaults = $api.useQuery("get", "/api/admin/metadata", undefined, {
    enabled: !options.metadataLanguage,
  })
  const language =
    options.metadataLanguage ?? defaults.data?.defaultLanguage ?? "en-US"
  return (
    <>
      <Field>
        <FieldLabel>Metadata language</FieldLabel>
        <Select
          items={METADATA_LANGUAGES}
          value={language}
          onValueChange={(v) =>
            v && onChange({ ...options, metadataLanguage: v as string })
          }
        >
          <SelectTrigger className="w-48">
            <SelectValue />
          </SelectTrigger>
          <SelectContent>
            {METADATA_LANGUAGES.map((l) => (
              <SelectItem key={l.value} value={l.value}>
                {l.label}
              </SelectItem>
            ))}
          </SelectContent>
        </Select>
        <FieldDescription>
          Missing descriptions fall back to English.
        </FieldDescription>
      </Field>

      {type === "Music" ? (
        <>
          {switchRow(
            "fetch",
            "fetchFromInternet",
            "Fetch artist pictures and info (MusicBrainz, Wikipedia, Deezer)",
            { testId: "library-fetch" }
          )}
          {switchRow("lyrics", "fetchLyrics", "Fetch lyrics (LRCLIB)", {
            testId: "library-lyrics",
          })}
        </>
      ) : (
        switchRow(
          "fetch",
          "fetchFromInternet",
          "Fetch posters, descriptions and cast from TMDB",
          { testId: "library-fetch" }
        )
      )}

      {type === "Movies" &&
        switchRow(
          "collections",
          "autoCollections",
          "Automatically add to collection",
          {
            tip: "Puts each movie in the collection TMDB says it belongs to (a movie and its sequels). A collection shows once two of its movies are here. Switched off, new movies aren't added; the collections there are stay, and you can still add movies by hand.",
          }
        )}

      {type !== "Music" &&
        switchRow(
          "local-art",
          "preferLocalArt",
          <>
            Prefer artwork stored with the media (folder.jpg, fanart.jpg) over
            TMDB&apos;s
          </>
        )}
    </>
  )
}

const shareReason = (type: string) =>
  `A network share (${type}) doesn't report files copied onto its server. New files show up at the next scan.`

/** Off and grey, with the reason, when every folder is on a network share; the choice itself is kept. */
function WatchSwitch({ options, onChange, paths }: Props & Paths) {
  const id = useId()
  // Not at every key while a path is typed.
  const typed = paths.join("\n")
  const [settled, setSettled] = useState(typed)
  useEffect(() => {
    const timer = setTimeout(() => setSettled(typed), 350)
    return () => clearTimeout(timer)
  }, [typed])
  const shares = useQueries({
    queries: (settled ? settled.split("\n") : []).map((path) => ({
      queryKey: ["validate-path", path],
      queryFn: () =>
        unwrap(
          fetchClient.POST("/api/libraries/validate-path", { body: { path } })
        ),
      staleTime: 60_000,
    })),
    combine: (all) => all.map((q) => q.data?.networkShare ?? null),
  })
  const share = shares.find((s) => s !== null)
  const unsupported = !!share && shares.every((s) => s !== null)
  const row = (
    <>
      <Switch
        id={id}
        checked={options.watchFolders && !unsupported}
        disabled={unsupported}
        onCheckedChange={(on) => onChange({ ...options, watchFolders: on })}
        data-testid="library-watch"
      />
      <FieldLabel htmlFor={id} className="font-normal">
        Watch for library changes in the filesystem
      </FieldLabel>
    </>
  )
  if (!unsupported) return <Field orientation="horizontal">{row}</Field>
  return (
    <Tooltip>
      <TooltipTrigger
        render={
          <Field orientation="horizontal" data-disabled className="w-fit" />
        }
      >
        {row}
      </TooltipTrigger>
      <TooltipContent className="block">{shareReason(share)}</TooltipContent>
    </Tooltip>
  )
}

/** What the server does in the background for a library. */
export function LibraryAdvancedOptions(props: Props & Paths) {
  const { type } = props
  const switchRow = useSwitchRow(props)
  return (
    <>
      <WatchSwitch {...props} />

      {type !== "Music" &&
        switchRow("previews", "seekPreviews", "Make seek bar thumbnails", {
          testId: "library-previews",
          tip: "Small pictures of the video that show above the seek bar while you hover over it or drag it, so you can find a moment. They're made in the background, one video at a time.",
        })}

      {type === "Shows" &&
        switchRow("intros", "findIntros", "Find intros and credits", {
          testId: "library-intros",
          tip: "Finds where episodes' intros and end credits are, for Skip intro and for Up next when the credits start. This runs in the background, one season at a time.",
        })}

      {type === "Music" &&
        switchRow(
          "loudness",
          "measureLoudness",
          "Measure loudness for auto-gain",
          {
            testId: "library-loudness",
            tip: "Measures how loud each song is, so songs from different albums play about as loud. Songs with ReplayGain tags use those instead. This runs in the background, one song at a time.",
          }
        )}
    </>
  )
}
