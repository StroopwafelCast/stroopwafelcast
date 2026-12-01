import { useState } from "react"
import { Link } from "@tanstack/react-router"
import { $api, type Issue } from "@/api/client"
import { shortPath } from "@/components/library/library-list"
import { IdentifyDialog } from "@/components/metadata/identify-dialog"
import { Badge } from "@/components/ui/badge"
import { Button } from "@/components/ui/button"
import {
  Empty,
  EmptyDescription,
  EmptyHeader,
  EmptyTitle,
} from "@/components/ui/empty"
import {
  Select,
  SelectContent,
  SelectItem,
  SelectTrigger,
  SelectValue,
} from "@/components/ui/select"
import { Skeleton } from "@/components/ui/skeleton"
import {
  Table,
  TableBody,
  TableCell,
  TableHead,
  TableHeader,
  TableRow,
} from "@/components/ui/table"

const KINDS: Record<Issue["kind"], string> = {
  Unparsed: "Not recognised",
  Unnumbered: "No episode number",
  Duplicate: "Duplicate",
  OnlyExtras: "Only extras",
  EmptyFolder: "Empty folder",
  MultipleVideos: "Several videos",
  YearMismatch: "Year mismatch",
  Unreadable: "Unreadable",
  Offline: "Offline",
  ProbeFailed: "Probe failed",
  NoMatch: "No TMDB match",
  EpisodesNotOnTmdb: "Not on TMDB",
  PlaylistIncomplete: "Playlist incomplete",
}

const SERIOUS: Issue["kind"][] = [
  "Unparsed",
  "Unreadable",
  "Offline",
  "ProbeFailed",
  "Duplicate",
]

/** Files and folders the scanner couldn't place cleanly. Nothing here is hidden from the library. */
export function IssuesPanel() {
  const [libraryId, setLibraryId] = useState<string>("all")
  const [identifying, setIdentifying] = useState<string | null>(null)
  const libraries = $api.useQuery("get", "/api/libraries")
  const issues = $api.useQuery("get", "/api/issues", {
    params: { query: libraryId === "all" ? {} : { libraryId } },
  })
  const libraryItems = [
    { value: "all", label: "All libraries" },
    ...(libraries.data?.map((l) => ({ value: l.id, label: l.name })) ?? []),
  ]

  return (
    <section className="flex flex-col gap-2 p-4">
      <div className="flex items-center justify-between gap-2">
        <p className="text-xs text-muted-foreground">
          Files and folders the scanner couldn&apos;t place cleanly, and items
          TMDB couldn&apos;t match. Renaming on disk and rescanning, or
          Identify, fixes most of these.
        </p>
        <Select
          items={libraryItems}
          value={libraryId}
          onValueChange={(v) => v && setLibraryId(v)}
        >
          <SelectTrigger size="sm" className="w-40">
            <SelectValue />
          </SelectTrigger>
          <SelectContent>
            {libraryItems.map((l) => (
              <SelectItem key={l.value} value={l.value}>
                {l.label}
              </SelectItem>
            ))}
          </SelectContent>
        </Select>
      </div>
      {issues.isPending ? (
        <Skeleton className="h-24 w-full" />
      ) : issues.data?.length === 0 ? (
        <Empty className="border">
          <EmptyHeader>
            <EmptyTitle>Nothing needs attention</EmptyTitle>
            <EmptyDescription>Every file was recognised.</EmptyDescription>
          </EmptyHeader>
        </Empty>
      ) : (
        <div className="rounded-md border">
          <Table>
            <TableHeader>
              <TableRow>
                <TableHead className="w-36">Problem</TableHead>
                <TableHead>Path</TableHead>
                <TableHead>Details</TableHead>
                <TableHead className="w-28">Library</TableHead>
                <TableHead className="w-20" />
              </TableRow>
            </TableHeader>
            <TableBody>
              {issues.data?.map((issue) => (
                <TableRow key={issue.id}>
                  <TableCell>
                    <Badge
                      variant={
                        SERIOUS.includes(issue.kind)
                          ? "destructive"
                          : "secondary"
                      }
                    >
                      {KINDS[issue.kind]}
                    </Badge>
                  </TableCell>
                  <TableCell
                    className="max-w-96 truncate font-mono text-[0.6875rem]"
                    title={`${issue.folderPath}/${issue.path}`}
                  >
                    {issue.itemId ? (
                      <Link
                        to="/items/$itemId"
                        params={{ itemId: issue.itemId }}
                        className="hover:underline"
                      >
                        {shortPath(issue.path || issue.folderPath)}
                      </Link>
                    ) : (
                      shortPath(issue.path || issue.folderPath)
                    )}
                  </TableCell>
                  <TableCell
                    className="max-w-[28rem] truncate text-muted-foreground"
                    title={issue.message}
                  >
                    {issue.message}
                  </TableCell>
                  <TableCell className="text-muted-foreground">
                    {issue.libraryName}
                  </TableCell>
                  <TableCell className="py-0.5 text-right">
                    {issue.kind === "NoMatch" && issue.itemId && (
                      <Button
                        size="xs"
                        variant="outline"
                        onClick={() => setIdentifying(issue.itemId)}
                      >
                        Identify
                      </Button>
                    )}
                  </TableCell>
                </TableRow>
              ))}
            </TableBody>
          </Table>
        </div>
      )}
      {identifying && (
        <IdentifyDialog
          itemId={identifying}
          open
          onOpenChange={(open) => !open && setIdentifying(null)}
        />
      )}
    </section>
  )
}
