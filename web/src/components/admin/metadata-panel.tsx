import { useId, useState } from "react"
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query"
import { toast } from "sonner"
import { $api, ApiError, fetchClient, unwrap, type Schemas } from "@/api/client"
import { Button } from "@/components/ui/button"
import {
  Field,
  FieldError,
  FieldGroup,
  FieldLabel,
  FieldLegend,
  FieldSet,
} from "@/components/ui/field"
import { Input } from "@/components/ui/input"
import {
  Select,
  SelectContent,
  SelectItem,
  SelectTrigger,
  SelectValue,
} from "@/components/ui/select"
import { Skeleton } from "@/components/ui/skeleton"
import { Spinner } from "@/components/ui/spinner"
import { Switch } from "@/components/ui/switch"
import { METADATA_LANGUAGES } from "@/lib/metadata-languages"

type MetadataSettings = Schemas["MetadataSettingsDto"]

const LRCLIB = "https://lrclib.net/"

/** Administration → Metadata fetching: the default language, TMDB's key, and which LRCLIB lyrics come from. */
export function MetadataPanel() {
  const settings = useQuery($api.queryOptions("get", "/api/admin/metadata"))
  if (settings.isPending)
    return (
      <div className="flex flex-col gap-2 p-4">
        <Skeleton className="h-8 w-64" />
        <Skeleton className="h-8 w-96" />
      </div>
    )
  if (!settings.data)
    return (
      <p className="p-4 text-xs text-muted-foreground">
        The metadata settings couldn&apos;t be loaded.
      </p>
    )
  return (
    <MetadataForm
      key={JSON.stringify(settings.data)}
      settings={settings.data}
    />
  )
}

function MetadataForm({ settings }: { settings: MetadataSettings }) {
  const id = useId()
  const queryClient = useQueryClient()
  const [language, setLanguage] = useState(settings.defaultLanguage)
  const [tmdb, setTmdb] = useState(settings.tmdb)
  const [key, setKey] = useState(settings.tmdbApiKey ?? "")
  const [lyrics, setLyrics] = useState(settings.lyrics)
  const [lrclib, setLrclib] = useState(settings.lrclibUrl ?? "")
  const save = useMutation({
    mutationFn: () =>
      unwrap(
        fetchClient.PUT("/api/admin/metadata", {
          body: {
            defaultLanguage: language,
            tmdb,
            tmdbApiKey: key.trim() || null,
            lyrics,
            lrclibUrl: lrclib.trim() || null,
          },
        })
      ),
    onSuccess: (saved) => {
      queryClient.setQueryData(
        $api.queryOptions("get", "/api/admin/metadata").queryKey,
        saved
      )
      // The header's and Status's TMDB state follow the key.
      void queryClient.invalidateQueries({ queryKey: ["get", "/api/scans"] })
      void queryClient.invalidateQueries({
        queryKey: ["get", "/api/system/status"],
      })
      toast.success("Metadata settings saved")
    },
  })
  const error = save.error instanceof ApiError ? save.error : null

  return (
    <form
      className="flex max-w-xl flex-col gap-6 p-4"
      onSubmit={(e) => {
        e.preventDefault()
        save.mutate()
      }}
    >
      <FieldSet>
        <FieldLegend variant="label">Libraries</FieldLegend>
        <Field>
          <FieldLabel htmlFor={`${id}-language`}>
            Default language for new libraries
          </FieldLabel>
          <Select
            items={METADATA_LANGUAGES}
            value={language}
            onValueChange={(v) => v && setLanguage(v as string)}
          >
            <SelectTrigger id={`${id}-language`} className="w-48">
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
        </Field>
      </FieldSet>

      <FieldSet>
        <FieldLegend variant="label">TMDB (films and shows)</FieldLegend>
        <FieldGroup className="gap-4">
          <Field orientation="horizontal">
            <Switch
              id={`${id}-tmdb`}
              checked={tmdb}
              onCheckedChange={setTmdb}
            />
            <FieldLabel htmlFor={`${id}-tmdb`} className="font-normal">
              Fetch posters, descriptions and cast from TMDB
            </FieldLabel>
          </Field>
          <Field data-invalid={!!error?.fieldError("tmdbApiKey") || undefined}>
            <FieldLabel htmlFor={`${id}-key`}>API key</FieldLabel>
            <Input
              id={`${id}-key`}
              value={key}
              onChange={(e) => setKey(e.target.value)}
              placeholder="Built-in key"
              disabled={!tmdb}
              autoComplete="off"
              spellCheck={false}
              className="font-mono text-[0.6875rem]"
              aria-invalid={!!error?.fieldError("tmdbApiKey") || undefined}
            />
            <FieldError>{error?.fieldError("tmdbApiKey")}</FieldError>
          </Field>
        </FieldGroup>
      </FieldSet>

      <FieldSet>
        <FieldLegend variant="label">Lyrics (music)</FieldLegend>
        <FieldGroup className="gap-4">
          <Field orientation="horizontal">
            <Switch
              id={`${id}-lyrics`}
              checked={lyrics}
              onCheckedChange={setLyrics}
            />
            <FieldLabel htmlFor={`${id}-lyrics`} className="font-normal">
              Look up lyrics on LRCLIB
            </FieldLabel>
          </Field>
          <Field data-invalid={!!error?.fieldError("lrclibUrl") || undefined}>
            <FieldLabel htmlFor={`${id}-lrclib`}>LRCLIB server</FieldLabel>
            <Input
              id={`${id}-lrclib`}
              value={lrclib}
              onChange={(e) => setLrclib(e.target.value)}
              placeholder={LRCLIB}
              disabled={!lyrics}
              autoComplete="off"
              spellCheck={false}
              className="font-mono text-[0.6875rem]"
              aria-invalid={!!error?.fieldError("lrclibUrl") || undefined}
            />
            <FieldError>{error?.fieldError("lrclibUrl")}</FieldError>
          </Field>
        </FieldGroup>
      </FieldSet>

      {error && !error.problem?.errors && (
        <p className="text-xs text-destructive">{error.message}</p>
      )}
      <Button type="submit" className="self-start" disabled={save.isPending}>
        {save.isPending && <Spinner data-icon="inline-start" />}
        Save
      </Button>
    </form>
  )
}
