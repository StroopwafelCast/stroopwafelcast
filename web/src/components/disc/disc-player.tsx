import { useCallback, useEffect, useMemo, useRef, useState } from "react"
import { useQuery, useQueryClient } from "@tanstack/react-query"
import { useNavigate, useRouter } from "@tanstack/react-router"
import { fetchClient } from "@/api/client"
import { discCellQuery, discQuery, playbackQuery } from "@/api/queries"
import { problemMessage } from "@/components/metadata/use-refresh-item"
import { Failure, Screen } from "@/components/player/chrome"
import { Player } from "@/components/player/player"
import { Spinner } from "@/components/ui/spinner"
import { assetUrl, MenuView } from "./menu-view"
import { buttonsFor, type MenuCell } from "./overlay"
import {
  DvdMachine,
  Menu,
  type Output,
  type Program,
  type Snapshot,
} from "./vm"

/** In the intro, titles at least this long are the film itself: not played, the menu is shown instead. */
const FILM = 600

/** A disc whose intro never reaches a menu gives up after this many steps. */
const INTRO_STEPS = 400

/**
 * What's kept per user: the machine's registers and resume point, and the intro menus' answers (by cell). `entered`
 * false: only its film was played, so the disc hasn't set its registers yet.
 */
type Saved = Snapshot & { answers?: Record<string, number>; entered?: boolean }

function parseSaved(state: string | null | undefined): Saved | null {
  if (!state) return null
  try {
    const saved = JSON.parse(state) as Saved
    return Array.isArray(saved.gprm) && Array.isArray(saved.sprm) ? saved : null
  } catch {
    return null
  }
}

/**
 * Plays a DVD: its film straight away, and from the Disc menu button the way a player does: its menus here (pictures,
 * music, buttons), its titles in the film player, the disc's own commands deciding what comes next. The intro (warnings, idents, trailers) is skipped; a menu the intro
 * asks something in (a country) is answered once and the answer replayed on later visits.
 */
export function DiscPlayer({
  itemId,
  fileId: chosen,
  startAt,
  title,
}: {
  itemId: string
  fileId?: string
  startAt: number
  /** One of the disc's titles ("1:3"), played straight away (the item page's extras); its end goes back. */
  title?: string
}) {
  const info = useQuery(playbackQuery(itemId, chosen))
  const fileId = info.data?.disc ? info.data.fileId : undefined
  const program = useQuery({ ...discQuery(fileId ?? ""), enabled: !!fileId })
  const back = useLeave(itemId)

  // The disc's program couldn't be read: its film (or the title asked for) plays straight away, reported for the log.
  if (program.isError && info.data?.disc && fileId)
    return (
      <FilmInstead
        itemId={itemId}
        fileId={fileId}
        title={title ?? info.data.disc.title}
        main={!title || title === info.data.disc.title}
        startAt={startAt}
        problem={`program: ${problemMessage(program.error, "couldn't be read")}`}
        onLeave={back}
      />
    )
  if (info.isError || program.isError)
    return (
      <Failure
        message={problemMessage(
          info.error ?? program.error,
          "This disc can't be played."
        )}
        onBack={back}
      />
    )
  if (info.data && !info.data.disc)
    return <Failure message="This movie isn't a disc." onBack={back} />
  if (!program.data || !fileId)
    return (
      <Screen>
        <Spinner className="size-6 text-white" />
      </Screen>
    )
  return (
    <Disc
      key={fileId}
      itemId={itemId}
      fileId={fileId}
      program={program.data}
      startAt={startAt}
      title={title}
      onLeave={back}
    />
  )
}

/**
 * A disc menu that couldn't be shown: written to the console and the server's log (a server without
 * `disc-problems` answers 404, ignored), so it can be looked into while the film plays instead.
 */
function reportProblem(fileId: string, problem: string) {
  console.warn(`The disc's menu failed, the movie plays instead: ${problem}`)
  void fetchClient
    .POST("/api/discs/{fileId}/problems", {
      params: { path: { fileId } },
      body: { problem },
    })
    .catch(() => {})
}

/** A disc whose program couldn't be read: one of its titles in the film player, no Disc menu. */
function FilmInstead({
  itemId,
  fileId,
  title,
  main,
  startAt,
  problem,
  onLeave,
}: {
  itemId: string
  fileId: string
  title: string
  main: boolean
  startAt: number
  problem: string
  onLeave: () => void
}) {
  useEffect(() => reportProblem(fileId, problem), [fileId, problem])
  return (
    <Player
      itemId={itemId}
      fileId={fileId}
      startAt={startAt}
      disc={{
        title,
        audio: null,
        reportProgress: main,
        onEnded: onLeave,
        onBack: onLeave,
      }}
    />
  )
}

function useLeave(itemId: string) {
  const router = useRouter()
  const navigate = useNavigate()
  return useCallback(() => {
    if (router.history.canGoBack()) router.history.back()
    else void navigate({ to: "/items/$itemId", params: { itemId } })
  }, [router, navigate, itemId])
}

function Disc({
  itemId,
  fileId,
  program,
  startAt,
  title,
  onLeave,
}: {
  itemId: string
  fileId: string
  program: Program
  startAt: number
  title?: string
  onLeave: () => void
}) {
  const queryClient = useQueryClient()
  const [saved] = useState(() => parseSaved(program.state))
  const answers = useRef<Record<string, number>>(saved?.answers ?? {})
  const main = program.mainTitle?.split(":").map(Number) ?? null
  const mainVts = main?.[0] ?? 0
  // The machine and where it starts, made together (React may run this twice; one pair is kept): the film, or for a
  // disc without a main title its menu (first play, then the intro).
  const [first] = useState(() => {
    const machine = new DvdMachine(program, { languages: navigator.languages })
    const direct = title?.split(":").map(Number)
    if (direct?.length === 2) {
      // An extra from the item page: the disc's own choices (sound, subtitles), its Resume left alone.
      if (saved) machine.restore(saved)
      const rsm = machine.rsm
      const output = machine.playAt(direct[0], direct[1], 0)
      machine.setResume(rsm)
      return { vm: machine, output, intro: false }
    }
    if (main) {
      if (saved) machine.restore(saved)
      return {
        vm: machine,
        output: machine.playAt(main[0], main[1], startAt),
        intro: false,
      }
    }
    return { vm: machine, output: machine.start(), intro: true }
  })
  const vm = first.vm
  /** Playing an extra opened from the item page (until the Disc menu button takes the disc elsewhere). */
  const direct = useRef(!!title)
  const [view, setView] = useState<{
    output: Output
    button: number
    count: number
    intro: boolean
  }>(() => ({
    output: first.output,
    button: first.vm.button,
    count: 0,
    intro: first.intro,
  }))
  const [failure, setFailure] = useState<string | null>(null)
  const { output, intro } = view

  const show = useCallback(
    (next: Output, { endIntro = false } = {}) =>
      setView((v) => ({
        output: next,
        button: vm.button,
        count: v.count + 1,
        intro: v.intro && !endIntro,
      })),
    [vm]
  )

  const cellOf = useCallback(
    (key: string) => queryClient.fetchQuery(discCellQuery(fileId, key)),
    [queryClient, fileId]
  )

  /** The disc went in as in a player at some visit, so its registers are what its menus expect. */
  const entered = useRef(first.intro || (!!saved && saved.entered !== false))
  const save = useCallback(() => {
    const state: Saved = {
      ...vm.snapshot(),
      answers: answers.current,
      entered: entered.current,
    }
    void fetchClient.PUT("/api/discs/{fileId}/state", {
      params: { path: { fileId } },
      body: { state: JSON.stringify(state) },
    })
  }, [vm, fileId])

  /**
   * The intro is over (the disc's own menu): bring back what this user's last visit left, once (later choices on the
   * disc, like another audio track, must stay).
   */
  const restored = useRef(!first.intro)
  /** What was playing when the disc was first entered: its place, sound, subtitles and angle. */
  const watched = useRef<Snapshot | null>(null)
  const restore = useCallback(() => {
    if (restored.current) return
    restored.current = true
    if (watched.current) {
      vm.restore(watched.current)
      return
    }
    if (saved) vm.restore(saved)
    if (!vm.rsm && main && program.position > 0)
      vm.setResume({ vts: main[0], pgcn: main[1], time: program.position })
  }, [vm, saved, main, program.position])

  /**
   * The disc's menu couldn't be shown (the disc's data, a menu the server couldn't prepare, a disc that stops in its
   * intro): its film plays instead, from where it was left, and the problem goes to the log. Its end then leaves the
   * disc (its menu would fail again); the Disc menu button tries the menu again.
   */
  /** The film plays without the disc around it (Play, or a menu that failed): its end leaves. */
  const filmOnly = useRef(!first.intro && !title)
  const toFilm = useCallback(
    (problem: string) => {
      if (!main) return false
      reportProblem(fileId, problem)
      filmOnly.current = true
      restore()
      const rsm = vm.rsm
      const at =
        rsm && rsm.vts === main[0] && rsm.pgcn === main[1]
          ? rsm.time
          : program.position
      show(vm.playAt(main[0], main[1], at), { endIntro: true })
      return true
    },
    // eslint-disable-next-line react-hooks/exhaustive-deps -- main is derived from the program each render
    [fileId, restore, vm, program.position, show, program.mainTitle]
  )

  /**
   * The Disc menu button, `position` into a title. The first time, the disc goes in as in a player (first play, then
   * the intro): its menus can need what that sets, like a country. The place and the sound are brought back after it.
   */
  const toMenu = (position: number, isMain: boolean) => {
    filmOnly.current = false
    if (entered.current) {
      show(vm.menuCall(position))
      save()
      return
    }
    entered.current = true
    const { sprm, rsm } = vm.snapshot()
    watched.current = {
      gprm: [],
      sprm: sprm.slice(0, 4), // sound, subtitles and angle: the rest is the disc's
      rsm: isMain
        ? { vts: vm.position.vts, pgcn: vm.position.pgcn, time: position }
        : rsm,
    }
    restored.current = false
    steps.current = 0
    const output = vm.start()
    setView((v) => ({
      output,
      button: vm.button,
      count: v.count + 1,
      intro: true,
    }))
  }

  // Fetch the main title set's menus meanwhile, so moving between them doesn't wait.
  useEffect(() => {
    for (const language of program.titleSets[mainVts - 1]?.menus ?? []) {
      for (const menu of language.pgcs) {
        for (const c of menu.pgc.cells) {
          if (c.key)
            void cellOf(c.key)
              .then(
                (cell) =>
                  cell.picture && preload(assetUrl(fileId, cell.picture))
              )
              .catch(() => {})
        }
      }
    }
  }, [program, mainVts, cellOf, fileId])

  // The intro: run through what plays before the disc's menu, showing only menus that ask something.
  const steps = useRef(0)
  const run = useRef(0)
  // Each output is advanced once: the machine moves on, so doing it twice (React runs effects twice in development)
  // would skip what the disc shows next.
  const advanced = useRef<Output | null>(null)
  useEffect(() => {
    if (!intro || advanced.current === output) return
    advanced.current = output
    const token = ++run.current
    const advance = async () => {
      if (++steps.current > INTRO_STEPS) {
        restore()
        show(vm.menu(mainVts, Menu.Root), { endIntro: true })
        return
      }
      if (output.kind === "title") {
        if (output.pgc.duration >= FILM) {
          restore()
          show(vm.menu(output.vts, Menu.Root), { endIntro: true })
        } else show(vm.titleEnded())
        return
      }
      if (output.kind !== "menu" || !output.cell.key) {
        if (output.kind === "stop" && toFilm("the disc stopped in its intro"))
          return
        show(output, { endIntro: true })
        return
      }
      const key = output.cell.key
      const cell = await cellOf(key).catch((e: unknown) => {
        throw new Error(
          `menu ${key}: ${problemMessage(e, "couldn't be prepared")}`
        )
      })
      if (run.current !== token) return
      if (!cell.highlights.length) {
        show(vm.cellEnded())
        return
      }
      if (output.vts === mainVts || (output.vts === 0 && isTitleMenu(vm))) {
        restore()
        show(vm.current(), { endIntro: true }) // the disc's menu: show it
        return
      }
      // A menu in the intro (a country, a language): replay this user's answer, else let them answer.
      const answer = answers.current[output.cell.key]
      const button = buttonsFor(cell.highlights[0], true).find(
        (b) => b.number === answer
      )
      if (button) show(vm.activate(button.number, button.command))
    }
    advance().catch((e) => {
      if (!toFilm(`intro: ${problemMessage(e, "failed")}`))
        setFailure(problemMessage(e, "The disc's menu couldn't be prepared."))
    })
  }, [intro, output, vm, cellOf, show, restore, mainVts, toFilm])

  // The disc's navigation timer (SetNVTMR) runs while a title plays: when it's out, the disc jumps where it said.
  const timer = output.kind === "title" && !intro ? vm.navigationTimer() : 0
  useEffect(() => {
    if (timer <= 0) return
    const id = window.setTimeout(
      () => show(vm.navigationTimerExpired()),
      timer * 1000
    )
    return () => window.clearTimeout(id)
  }, [timer, view.count, vm, show])

  // A motion menu that plays itself again unchanged loops its clip in place.
  const loops = useMemo(
    () => output.kind === "menu" && vm.loopsBack(),
    [output, vm]
  )

  const current = output.kind === "menu" ? output : null
  const cell = useQuery({
    ...discCellQuery(fileId, current?.cell.key ?? ""),
    enabled: !!current?.cell.key,
  })
  // A menu the server couldn't prepare (after the intro, which handles its own): the film instead.
  useEffect(() => {
    if (intro || output.kind !== "menu" || !output.cell.key) return
    const key = output.cell.key
    cellOf(key).catch((e: unknown) =>
      toFilm(`menu ${key}: ${problemMessage(e, "couldn't be prepared")}`)
    )
  }, [intro, output, cellOf, toFilm])

  if (failure) return <Failure message={failure} onBack={onLeave} />
  if (output.kind === "stop") {
    return (
      <Failure
        message="The disc stopped."
        onBack={onLeave}
        onRetry={() => show(vm.menu(mainVts, Menu.Root), { endIntro: true })}
        retryLabel="Main menu"
      />
    )
  }

  if (output.kind === "title") {
    if (intro) return <Waiting />
    const title = `${output.vts}:${output.pgcn}`
    return (
      <Player
        key={`${title}:${view.count}`}
        itemId={itemId}
        fileId={fileId}
        startAt={output.start}
        disc={{
          title,
          audio: output.audio === null ? null : output.audio + 1,
          angle: output.angle,
          subtitle: output.subtitle,
          reportProgress: output.main,
          onTracks: ({ audio, angle, subtitle }) => {
            vm.setStreams({
              audio: audio === null ? null : audio - 1,
              angle,
              subtitle,
            })
            save()
          },
          onEnded: () => {
            // An extra opened from the item page goes back there, and so does the film when it plays without the menu.
            if (direct.current || filmOnly.current) {
              onLeave()
              return
            }
            save()
            show(vm.titleEnded())
          },
          onMenu: (position) => {
            direct.current = false
            toMenu(position, output.main)
          },
          onBack: (position) => {
            if (!direct.current) {
              vm.setResume({
                vts: output.vts,
                pgcn: output.pgcn,
                time: position,
              })
              save()
            }
            onLeave()
          },
        }}
      />
    )
  }

  if (cell.isError && main) return <Waiting />
  if (cell.isError)
    return (
      <Failure
        message={problemMessage(cell.error, "This menu couldn't be prepared.")}
        onBack={onLeave}
      />
    )
  const menuCell: MenuCell | undefined = cell.data
  if (!menuCell || (intro && !menuCell.highlights.length)) return <Waiting />
  const video =
    output.vts === 0
      ? program.vmg.menuVideo
      : program.titleSets[output.vts - 1]?.menuVideo
  return (
    <MenuView
      key={`${output.vts}:${output.cell.key}`}
      round={view.count}
      loop={loops}
      fileId={fileId}
      output={output}
      cell={menuCell}
      widescreen={video?.widescreen ?? true}
      remembered={view.button}
      onSelect={(n) => vm.select(n)}
      onActivate={(n, command) => {
        if (intro && output.cell.key) answers.current[output.cell.key] = n
        show(vm.activate(n, command))
      }}
      onEnded={() => show(vm.cellEnded())}
      onBack={() => {
        save()
        onLeave()
      }}
      onRootMenu={() => {
        restore()
        show(vm.menu(mainVts, Menu.Root), { endIntro: true })
      }}
    />
  )
}

function Waiting() {
  return (
    <Screen>
      <Spinner className="size-6 text-white" />
    </Screen>
  )
}

/** The disc's title menu (VMGM) counts as its own menu too: some discs have no title set menus. */
function isTitleMenu(vm: DvdMachine) {
  const menus =
    vm.program.vmg.menus.find((l) => l.language === vm.language) ??
    vm.program.vmg.menus[0]
  const menu = menus?.pgcs[vm.position.pgcn - 1]
  return !!menu && menu.entry && menu.menuType === Menu.Title
}

function preload(url: string) {
  const image = new Image()
  image.src = url
}
