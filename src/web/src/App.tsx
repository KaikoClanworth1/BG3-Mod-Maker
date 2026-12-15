import { useCallback, useEffect, useMemo, useRef, useState } from 'react'
import { api, subscribeEvents } from './api'
import type {
  Detected,
  BrowseResult,
  ModGod,
  ModTrait,
  BaseRaceTraits,
  PassiveInfo,
  RaceTraits,
  BuildResult,
  Catalog,
  GameItem,
  SaveCharacter,
  SaveInfo,
  InstallResult,
  MaterialOptions,
  ItemKind,
  ModItem,
  PhysicsSetting,
  SwingSetting,
  ModProject,
  ModRace,
  ModSpell,
  PreviewInfo,
  PreviewTexture,
  Status,
  StockHair,
  StockIcon,
} from './api'
import { Preview3D } from './Preview3D'
import { ConnectGameButton, GameFolderHelp, GameFolderLine } from './GameFolder'
import { inApp, pickNative } from './host'
import { restoreScroll, savePlace, savedPlace, watchForNewVersion } from './reload'
import { LiveLine, LivePanel, useLive } from './Live'
import type { LiveStatus, ScenePartner } from './api'
import { ModExtras, PowersEditor } from './Extras'
import { VoicesEditor } from './Voices'
import { SetFitting } from './Sets'
import { AnimationPicker } from './Anim'
import { AboutDialog, Experimental, GettingStarted, STEP_HELP, VERSION } from './About'
import { AdoptedModFiles, useInstalledMods } from './Installed'
import type { Preview3DHandle } from './Preview3D'

const STEPS = [
  'New Mod',
  'Game Content',
  'Choose What to Make',
  'Select Race',
  'Item Details',
  'Traits of This Mod',
  'Racial Traits',
  'Blender Integration',
  'Physics',
  'Face',
  'Textures',
  'Materials',
  'Item Spawn',
  'Voices',
  'Preview',
  'Test In Game',
] as const

/** The steps by name, so nothing has to remember their numbers. */
const S = {
  newMod: 0,
  content: 1,
  kind: 2,
  race: 3,
  details: 4,
  modTraits: 5,
  raceTraits: 6,
  blender: 7,
  physics: 8,
  face: 9,
  textures: 10,
  materials: 11,
  spawn: 12,
  voices: 13,
  preview: 14,
  test: 15,
} as const

const KINDS: { kind: ItemKind; label: string; hint: string }[] = [
  { kind: 'outfit', label: 'Outfits', hint: 'Camp clothing worn out of combat' },
  { kind: 'armor', label: 'Armor', hint: 'Body armour with an armour class' },
  { kind: 'helmet', label: 'Helmets', hint: 'Head slot' },
  { kind: 'gloves', label: 'Gloves', hint: 'Hand slot' },
  { kind: 'boots', label: 'Boots', hint: 'Foot slot' },
  { kind: 'cloak', label: 'Cloaks', hint: 'Back slot' },
  { kind: 'underwear', label: 'Underwear', hint: 'Worn under everything; shows when nothing covers it' },
  { kind: 'hair', label: 'Hair', hint: 'A hairstyle for character creation' },
]

const hasFit = (item: ModItem | null | undefined) => !!item && Object.keys(item.fits ?? {}).length > 0

export const RARITIES = ['Common', 'Uncommon', 'Rare', 'VeryRare', 'Legendary']

/** Items the user made as items; a race's own body is reached through its race instead. */
const ownItems = (p: ModProject) => p.items.filter((i) => i.kind !== 'body' && i.kind !== 'prop')

export function useAsync() {
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const run = useCallback(async <T,>(fn: () => Promise<T>): Promise<T | undefined> => {
    setBusy(true)
    setError(null)
    try {
      return await fn()
    } catch (e) {
      setError(e instanceof Error ? e.message : String(e))
      return undefined
    } finally {
      setBusy(false)
    }
  }, [])
  return { busy, error, run, setError }
}

export default function App() {
  const [status, setStatus] = useState<Status | null>(null)
  const [projects, setProjects] = useState<ModProject[]>([])
  const [project, setProject] = useState<ModProject | null>(null)
  const [itemId, setItemId] = useState<string | null>(null)
  const [step, setStep] = useState(0)
  const [catalog, setCatalog] = useState<Catalog | null>(null)
  const [catalogError, setCatalogError] = useState<string | null>(null)
  const [preview, setPreview] = useState<PreviewInfo | null>(null)
  const [showSettings, setShowSettings] = useState(false)
  const [showAbout, setShowAbout] = useState(false)
  const [fatal, setFatal] = useState<string | null>(null)
  const previewRef = useRef<Preview3DHandle>(null)
  // A model of an installed mod picked in one of its sections; shown in place of the selected entry's.
  const [modPreview, setModPreview] = useState<PreviewInfo | null>(null)
  useEffect(() => {
    const show = (e: Event) => setModPreview((e as CustomEvent<PreviewInfo | null>).detail ?? null)
    window.addEventListener('bg3mm-preview', show)
    return () => window.removeEventListener('bg3mm-preview', show)
  }, [])

  // Live fitting: changes go into the running game's folder as they are made.
  const { live, setLive, refresh: refreshLive } = useLive(project?.id)

  // One selection drives the workflow: an item (outfit, hair...) or a custom race.
  const item = useMemo(() => project?.items.find((i) => i.id === itemId) ?? null, [project, itemId])
  const race = useMemo(() => project?.races?.find((r) => r.id === itemId) ?? null, [project, itemId])
  // A race can have a body of its own; it goes through Blender and the preview like an item does.
  const bodyItem = useMemo(
    () => (race?.bodyItemId ? project?.items.find((i) => i.id === race.bodyItemId) ?? null : null),
    [project, race],
  )
  const meshItem = item ?? bodyItem
  // How a race's body is to be started, picked on the page before its body exists.
  const [bodyMode, setBodyMode] = useState<'stock' | 'own' | undefined>(undefined)

  const refreshStatus = useCallback(async () => {
    try {
      setStatus(await api.status())
      setProjects(await api.projects())
      setFatal(null)
    } catch (e) {
      setFatal(e instanceof Error ? e.message : String(e))
    }
  }, [])

  useEffect(() => {
    refreshStatus()
  }, [refreshStatus])

  // A newer page reloads itself; after any reload the page comes back where it was.
  const [placed, setPlaced] = useState(false)
  useEffect(() => {
    const place = savedPlace()
    if (!place?.projectId) {
      setPlaced(true)
    } else {
      api
        .project(place.projectId)
        .then((p) => {
          const there = p.items.some((i) => i.id === place.itemId) || !!p.races?.some((r) => r.id === place.itemId)
          setProject(p)
          setItemId(there ? place.itemId : null)
          setStep(place.step >= 0 && place.step < STEPS.length && (there || place.step <= S.kind) ? place.step : S.content)
          restoreScroll(place.scroll)
        })
        .catch(() => {})
        .finally(() => setPlaced(true))
    }
    return watchForNewVersion()
  }, [])
  useEffect(() => {
    if (placed) savePlace({ projectId: project?.id ?? null, itemId, step })
  }, [placed, project?.id, itemId, step])

  // Game catalog (races, vendors) loads once the game path is valid.
  useEffect(() => {
    if (!status?.gameOk) return
    let cancelled = false
    setCatalogError(null)
    api
      .catalog()
      .then((c) => !cancelled && setCatalog(c))
      .catch((e) => !cancelled && setCatalogError(e instanceof Error ? e.message : String(e)))
    return () => {
      cancelled = true
    }
  }, [status?.gameOk, status?.gamePath])

  // Bumped after each item save, so the preview is read again once the app has the change.
  const [savedCount, setSavedCount] = useState(0)

  const refreshPreview = useCallback(async () => {
    // A race without a body of its own yet is shown as its base race's model.
    if (project && race && !hasFit(bodyItem)) {
      try {
        setPreview(await api.racePreview(project.id, race.id))
      } catch (e) {
        setPreview({ message: e instanceof Error ? e.message : String(e) })
      }
      return
    }
    if (!project || !meshItem) {
      setPreview(null)
      return
    }
    try {
      setPreview(await api.preview(project.id, meshItem.id))
    } catch (e) {
      setPreview({ message: e instanceof Error ? e.message : String(e) })
    }
  }, [project, meshItem, race, bodyItem])

  useEffect(() => {
    refreshPreview()
    // Re-query when the fit body or mesh changes.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [
    project?.id,
    meshItem?.id,
    meshItem?.fitBody,
    meshItem?.forRaceId,
    meshItem?.mesh.receivedAt,
    JSON.stringify(meshItem?.materialOptions ?? {}),
    // which body parts the item hides shows in the viewer straight away
    JSON.stringify(meshItem?.hiddenAreas ?? null),
    meshItem?.stockItem?.templateId,
    meshItem?.seedBody,
    savedCount,
    race?.id,
    race?.baseRaceId,
    race?.startBody,
    race?.allowPrivateParts,
  ])

  // Blender pushes the mesh back to the server; the server notifies us over SSE.
  useEffect(() => {
    return subscribeEvents((type, data) => {
      if (type === 'mesh-received') {
        const d = data as { projectId: string }
        if (project && d.projectId === project.id) {
          api.project(project.id).then((p) => {
            setProject(p)
            setStep(S.preview)
          })
        }
      }
    })
  }, [project])

  const saveItem = useCallback(
    async (next: ModItem) => {
      if (!project) return
      // Optimistic update keeps typing responsive.
      setProject({ ...project, items: project.items.map((i) => (i.id === next.id ? next : i)) })
      try {
        setProject(await api.updateItem(project.id, next))
        // The preview was asked for the moment the edit showed, before the save had reached the app;
        // ask again now that it has.
        setSavedCount((n) => n + 1)
      } catch (e) {
        setFatal(e instanceof Error ? e.message : String(e))
      }
    },
    [project],
  )

  const saveRace = useCallback(
    async (next: ModRace) => {
      if (!project) return
      setProject({ ...project, races: project.races.map((r) => (r.id === next.id ? next : r)) })
      try {
        setProject(await api.updateRace(project.id, next))
      } catch (e) {
        setFatal(e instanceof Error ? e.message : String(e))
      }
    },
    [project],
  )

  const openProject = (p: ModProject) => {
    setProject(p)
    const first = ownItems(p)[0]?.id ?? p.races?.[0]?.id ?? null
    setItemId(first)
    setStep(first ? S.details : S.content)
  }

  // it goes away with the page or the selection it was picked on
  useEffect(() => {
    setModPreview(null)
  }, [step, itemId, project?.id])
  const shown = modPreview ?? preview
  // another animation than the idle stance, picked above the viewer
  const [animUrl, setAnimUrl] = useState<string | null>(null)
  // what the Animations panel wants done when the playing animation ends (the next clip of a cutscene)
  const animEndRef = useRef<(() => void) | null>(null)
  const [animPartners, setAnimPartners] = useState<ScenePartner[]>([])
  const [animHeld, setAnimHeld] = useState<{ bone?: string | null; url?: string | null; position?: number[]; turn?: number[] }[]>([])

  const stepEnabled = (i: number) => {
    if (i === S.newMod) return true
    if (!project) return false
    // what belongs to the mod as a whole is always open
    if (i <= S.kind || i === S.test || i === S.modTraits || i === S.voices) return true
    // racial traits only make sense with a race picked
    if (i === S.raceTraits) return !!race
    // The model of a weapon or shield: only made in Blender and looked at; the rest is set on the item itself.
    if (item?.kind === 'prop') return i === S.blender || i === S.textures || i === S.materials || i === S.preview
    // The face settings belong to a race's own body (its head part); nothing else has a face.
    if (i === S.face) return !!bodyItem
    // A race that came with an installed mod is only described here; its looks are the mod's own files.
    if (race?.importedId) return i === S.details
    // A race has nothing to spawn; its optional own body uses the Blender, physics, face, textures, materials and preview steps.
    if (race) return i !== S.spawn
    // An in-game item is already in the game, so there is nothing to place.
    if (item?.stockItem && i === S.spawn) return false
    return !!item
  }
  const nextStep = STEPS.map((_, i) => i).find((i) => i > step && stepEnabled(i))
  const prevStep = STEPS.map((_, i) => i).reverse().find((i) => i < step && stepEnabled(i))

  const progress = [
    { label: 'Mod Created', done: !!project },
    { label: 'Item Configured', done: (!!item && !!item.fitBody && item.displayName.trim().length > 0) || !!race },
    { label: 'Preview Ready', done: hasFit(item) },
    {
      label: 'Spawns Set',
      done: !!item && (item.spawn.tutorialChest || item.spawn.debugSpell || item.spawn.vendors.length > 0) && hasFit(item),
    },
    { label: 'Ready to Test', done: !!project?.lastBuiltPak },
  ]

  return (
    <div className="app">
      <aside className="sidebar">
        <div className="brand">
          <span className="brand-mark" />
          BG3 Mod Maker
        </div>
        <nav>
          {STEPS.map((s, i) => (
            <button
              key={s}
              className={`nav-item${i === step ? ' active' : ''}`}
              disabled={!stepEnabled(i)}
              onClick={() => setStep(i)}
            >
              <span className="nav-num">{i + 1}</span>
              {s}
              {STEP_HELP[i]?.experimental && <span className="exp-dot" title="Experimental" />}
            </button>
          ))}
        </nav>
        <div className="sidebar-foot">
          {project && (
            <button className="btn ghost" onClick={() => api.openProjectFolder(project.id)}>
              Open project folder
            </button>
          )}
          <button className="btn ghost" onClick={() => api.openModsFolder()}>
            Open Mods folder
          </button>
          <button className="btn ghost" onClick={() => setShowSettings(true)}>
            Settings
          </button>
          <button className="btn ghost about-link" onClick={() => setShowAbout(true)}>
            About · by Kaiko <small className="muted">v{VERSION}</small>
          </button>
        </div>
      </aside>

      <main className="main">
        {fatal && (
          <div className="banner error">
            Cannot reach the mod maker service: {fatal}{' '}
            <button className="link" onClick={refreshStatus}>
              Retry
            </button>
          </div>
        )}
        {status && (
          <GameFolderLine
            status={status}
            onConnected={(st: Status) => {
              setStatus(st)
              refreshStatus()
            }}
          />
        )}
        {status && status.modelReader === false && <ModelReaderLine onDone={refreshStatus} />}
        <LiveLine live={live} />
        {status && !status.gameOk && (
          <GameSetup
            status={status}
            onSaved={(st) => {
              setStatus(st)
              refreshStatus()
            }}
          />
        )}

        <div className="workspace">
          <section className="panel step-panel">
            <header className="panel-head">
              <h1>
                {step + 1}. {STEPS[step]} {STEP_HELP[step]?.experimental && <Experimental />}
              </h1>
              {project && (
                <span className="crumb">
                  {project.name}
                </span>
              )}
            </header>
            <div className="panel-body">
              {STEP_HELP[step] && <p className="step-help">{STEP_HELP[step].text}</p>}
              {step === S.newMod && <GettingStarted />}
              {step === S.newMod && (
                <StepNewMod
                  projects={projects}
                  current={project}
                  onOpen={openProject}
                  onCreated={(p) => {
                    setProjects((list) => [p, ...list])
                    setProject(p)
                    setItemId(null)
                    setStep(S.content)
                  }}
                  onUpdated={(p) => {
                    setProject(p)
                    setProjects((list) => list.map((x) => (x.id === p.id ? p : x)))
                  }}
                  onAdopted={(p) => {
                    // an installed mod opens on what it holds, like a mod made here
                    setProjects((list) => [p, ...list.filter((x) => x.id !== p.id)])
                    setProject(p)
                    setItemId(ownItems(p)[0]?.id ?? p.races?.[0]?.id ?? null)
                    setStep(S.kind)
                  }}
                  onDeleted={(id) => {
                    setProjects((list) => list.filter((x) => x.id !== id))
                    if (project?.id === id) {
                      setProject(null)
                      setItemId(null)
                    }
                  }}
                />
              )}
              {step === S.content && <StepContent catalog={catalog} error={catalogError} gameOk={!!status?.gameOk} />}
              {step === S.kind && project && (
                <StepKind
                  catalog={catalog}
                  project={project}
                  itemId={itemId}
                  onSelect={(id) => setItemId(id)}
                  onProject={(p, newId) => {
                    setProject(p)
                    if (newId !== undefined) setItemId(newId)
                  }}
                  onNext={() => setStep(S.race)}
                  onGoto={setStep}
                />
              )}
              {step === S.race && item && project && (
                <StepRace project={project} item={item} catalog={catalog} error={catalogError} onChange={saveItem} />
              )}
              {step === S.race && race && <StepRaceBase race={race} catalog={catalog} error={catalogError} onChange={saveRace} />}
              {(step === S.details || step === S.raceTraits) && project && race && (
                <StepRaceDetails
                  key={race.id + (step === S.raceTraits ? ':traits' : '')}
                  part={step === S.raceTraits ? 'traits' : 'details'}
                  project={project}
                  race={race}
                  onChange={saveRace}
                  onSelect={setItemId}
                  onProject={setProject}
                  capturePortrait={() => previewRef.current?.capturePortrait() ?? null}
                />
              )}
              {step === S.modTraits && project && (
                <>
                  <p className="lead">
                    Traits and gods that belong to this mod as a whole. A trait made here can be given to a race, a class
                    level, a feat or an item.
                  </p>
                  <TraitsEditor project={project} onProject={setProject} />
                  <GodsEditor project={project} onProject={setProject} />
                </>
              )}
              {step === S.details && project && item && (
                <StepDetails
                  key={item.id}
                  catalog={catalog}
                  project={project}
                  item={item}
                  onChange={saveItem}
                  onProject={setProject}
                  onSelect={setItemId}
                  captureIcon={() => previewRef.current?.captureIcon() ?? null}
                />
              )}
              {(step === S.blender || step === S.physics || step === S.textures || step === S.materials || step === S.preview) && project && race && !bodyItem && (
                <StepRaceBody project={project} race={race} onProject={setProject} onMode={setBodyMode} />
              )}
              {step === S.blender && project && meshItem && meshItem.kind === 'prop' && (
                <StepPropBlender key={meshItem.id} project={project} item={meshItem} status={status} />
              )}
              {step === S.blender && project && meshItem && meshItem.kind !== 'prop' && (
                <StepBlender
                  key={meshItem.id}
                  project={project}
                  item={meshItem}
                  status={status}
                  catalog={catalog}
                  onChange={saveItem}
                  onRace={saveRace}
                  initialBodyMode={bodyMode}
                />
              )}
              {step === S.blender && project && meshItem && meshItem.kind !== 'prop' && meshItem.kind !== 'body' && meshItem.kind !== 'hair' && (
                <SetFitting key={'set' + meshItem.id} project={project} item={meshItem} blenderOk={!!status?.blenderOk} onProject={setProject} />
              )}
              {(step === S.textures || step === S.materials) && project && meshItem && (
                <StepSurfaces
                  item={meshItem}
                  preview={preview}
                  part={step === S.textures ? 'textures' : 'materials'}
                  onChange={saveItem}
                  onRefresh={refreshPreview}
                />
              )}
              {(step === S.preview || step === S.physics || step === S.face) && project && meshItem && (
                <StepPreview
                  part={step === S.physics ? 'physics' : step === S.face ? 'face' : 'preview'}
                  project={project}
                  item={meshItem}
                  preview={preview}
                  catalog={catalog}
                  onChange={saveItem}
                  onProject={setProject}
                  onRefresh={refreshPreview}
                />
              )}
              {step === S.spawn && item && <StepSpawn item={item} catalog={catalog} status={status} onChange={saveItem} />}
              {step === S.voices && project && <VoicesEditor project={project} onProject={setProject} />}
              {step === S.test && project && (
                <StepTest project={project} status={status} onProject={setProject} live={live} onLive={setLive} refreshLive={refreshLive} />
              )}
            </div>
            <footer className="panel-foot">
              <button className="btn" disabled={prevStep === undefined} onClick={() => prevStep !== undefined && setStep(prevStep)}>
                Back
              </button>
              <button className="btn primary" disabled={nextStep === undefined} onClick={() => nextStep !== undefined && setStep(nextStep)}>
                Next
              </button>
            </footer>
          </section>

          <section className="panel preview-panel">
            <Preview3D
              ref={previewRef}
              bodyUrl={shown?.bodyUrl}
              headUrl={shown?.headUrl}
              extraUrls={shown?.extraUrls}
              privateUrls={shown?.privateUrls}
              swing={shown?.swing}
              splatterUrl={shown?.splatterUrl}
              outfitUrl={shown?.outfitUrl}
              animationUrl={animUrl ?? shown?.animationUrl}
              onAnimationEnd={() => animEndRef.current?.()}
              partners={animUrl ? animPartners : undefined}
              held={animUrl ? animHeld : undefined}
              animationPanel={
                <AnimationPicker
                  body={shown?.animationBody}
                  race={(() => {
                    // the race this preview is of, when it has a body of its own (only then can its animations be corrected)
                    const r = race ?? project?.races?.find((x) => x.id === (item?.forRaceId ?? item?.raceId))
                    return r && r.bodyItemId && !r.importedId ? r : undefined
                  })()}
                  project={project}
                  onProject={setProject}
                  onUrl={setAnimUrl}
                  endRef={animEndRef}
                  onPartners={setAnimPartners}
                  onHeld={setAnimHeld}
                  raceRef={(() => {
                    const r = race ?? project?.races?.find((x) => x.id === (item?.forRaceId ?? item?.raceId))
                    return project && r ? project.id + ':' + r.id : undefined
                  })()}
                />
              }
              outfitTextures={shown?.outfitTextures}
              bodyTextures={shown?.bodyTextures}
              hiddenRegions={shown?.hiddenRegions}
              hiddenRegionNames={shown?.hiddenRegionNames}
              emptyMessage={
                shown?.message ??
                (item
                  ? 'Pick a race in step 4 to see the base body here.'
                  : race
                    ? bodyItem
                      ? 'Convert your avatar in Blender (step 8) to see the race body here.'
                      : 'This race uses the bodies of its base race. Give it its own body in step 8.'
                    : 'Create a mod and an item to see a preview.')
              }
            />
          </section>
        </div>

        <div className="progress">
          {progress.map((p, i) => (
            <div key={p.label} className={`progress-step${p.done ? ' done' : ''}`}>
              <span className="dot">{p.done ? '✓' : i + 1}</span>
              <span>{p.label}</span>
            </div>
          ))}
        </div>
      </main>

      {showAbout && <AboutDialog onClose={() => setShowAbout(false)} />}
      {showSettings && status && (
        <SettingsDialog
          status={status}
          onClose={() => setShowSettings(false)}
          onSaved={(s) => {
            setStatus(s)
            setShowSettings(false)
            refreshStatus()
          }}
        />
      )}
    </div>
  )
}

/* ---------- Step 1: New mod ---------- */

function StepNewMod(props: {
  projects: ModProject[]
  current: ModProject | null
  onOpen: (p: ModProject) => void
  onCreated: (p: ModProject) => void
  onUpdated: (p: ModProject) => void
  onDeleted: (id: string) => void
  onAdopted: (p: ModProject) => void
}) {
  const { projects, current } = props
  const installed = useInstalledMods(props.onAdopted)
  const [name, setName] = useState(current?.name ?? '')
  const [author, setAuthor] = useState(current?.author ?? '')
  const [description, setDescription] = useState(current?.description ?? '')
  const [mode, setMode] = useState<'edit' | 'new'>(current ? 'edit' : 'new')
  const { busy, error, run } = useAsync()

  useEffect(() => {
    if (mode === 'edit' && current) {
      setName(current.name)
      setAuthor(current.author)
      setDescription(current.description)
    }
  }, [current, mode])

  const startNew = () => {
    setMode('new')
    setName('')
    setDescription('')
  }

  const submit = async () => {
    if (mode === 'new') {
      const p = await run(() => api.createProject({ name, author, description }))
      if (p) {
        setMode('edit')
        props.onCreated(p)
      }
    } else if (current) {
      const p = await run(() => api.updateProject(current.id, { name, author, description }))
      if (p) props.onUpdated(p)
    }
  }

  const remove = async (p: ModProject) => {
    if (!window.confirm(`Delete the project “${p.name}” and all of its files? This cannot be undone.`)) return
    const ok = await run(async () => {
      await api.deleteProject(p.id)
      return true
    })
    if (ok) props.onDeleted(p.id)
  }

  return (
    <>
      <p className="lead">Create a new mod or open an existing one.</p>
      <div className="row">
        <button className="btn primary" onClick={startNew}>
          + New Mod
        </button>
      </div>

      <h2>{mode === 'new' ? 'New mod details' : 'Mod details'}</h2>
      <label className="field">
        <span>Name</span>
        <input value={name} onChange={(e) => setName(e.target.value)} placeholder="My Awesome Mod" maxLength={60} />
      </label>
      <label className="field">
        <span>Author</span>
        <input value={author} onChange={(e) => setAuthor(e.target.value)} placeholder="Your name" maxLength={60} />
      </label>
      <label className="field">
        <span>Description</span>
        <textarea
          value={description}
          onChange={(e) => setDescription(e.target.value)}
          placeholder="A collection of custom outfits for all races."
          maxLength={500}
          rows={3}
        />
        <small className="count">{description.length} / 500</small>
      </label>
      {mode === 'edit' && current && (
        <p className="muted">
          Mod folder: <code>{current.folder}</code> (fixed once created so saves keep working)
        </p>
      )}
      {error && <p className="err">{error}</p>}
      <div className="row">
        <button className="btn primary" disabled={busy || name.trim().length === 0} onClick={submit}>
          {mode === 'new' ? 'Create mod' : 'Save details'}
        </button>
      </div>

      <h2>Existing mods</h2>
      {projects.length === 0 && installed.count === 0 && <p className="muted">No mods yet.</p>}
      <ul className="list">
        {installed.rows}
        {projects.map((p) => (
          <li key={p.id} className={p.id === current?.id ? 'selected' : ''}>
            <button
              className="list-main"
              onClick={() => {
                setMode('edit')
                props.onOpen(p)
              }}
            >
              <strong>{p.name}</strong>
              <small>
                {p.adopted ? 'installed mod, opened as a project · ' + (p.races?.length ?? 0) + ' race' + ((p.races?.length ?? 0) === 1 ? '' : 's') + ' · ' : ''}
                {p.items.length} item{p.items.length === 1 ? '' : 's'} · updated {new Date(p.updatedAt).toLocaleDateString()}
              </small>
            </button>
            <button className="link danger" onClick={() => remove(p)}>
              Delete
            </button>
          </li>
        ))}
      </ul>
      {installed.section}
    </>
  )
}

/* ---------- Step 2: Game content ---------- */

function StepContent({ catalog, error, gameOk }: { catalog: Catalog | null; error: string | null; gameOk: boolean }) {
  const [kind, setKind] = useState<ItemKind>('outfit')
  const [q, setQ] = useState('')
  const [items, setItems] = useState<GameItem[] | null>(null)
  const [itemsError, setItemsError] = useState<string | null>(null)

  useEffect(() => {
    if (!gameOk) return
    let cancelled = false
    setItemsError(null)
    const t = setTimeout(() => {
      api
        .gameItems(kind, q)
        .then((r) => !cancelled && setItems(r))
        .catch((e) => !cancelled && setItemsError(e instanceof Error ? e.message : String(e)))
    }, 250)
    return () => {
      cancelled = true
      clearTimeout(t)
    }
  }, [kind, q, gameOk])

  if (!gameOk) return <p className="muted">Set the game location in Settings to read races and items.</p>

  return (
    <>
      <p className="lead">What the mod maker found in your game files, including races added by installed mods.</p>
      <h2>Races</h2>
      {error && <p className="err">{error}</p>}
      {!catalog && !error && <p className="muted">Reading game data… the first run indexes the game paks and can take a minute.</p>}
      {catalog && (
        <>
          {!catalog.playableRaces.some((r) => r.custom) && (
            <p className="muted">
              No race mods are installed. Races added by mods in the game's Mods folder show up here, marked “modded”.
            </p>
          )}
          <ul className="chips">
            {catalog.playableRaces.map((r) => (
              <li
                key={r.id}
                className={r.custom ? 'chip custom' : 'chip'}
                title={r.bodies.map((b) => b.bodyType + ' wears ' + (b.equipmentLabel ?? 'an unknown body')).join('\n') + '\nFrom: ' + r.source}
              >
                {r.name}
                <small>
                  {r.bodies.length} bod{r.bodies.length === 1 ? 'y' : 'ies'}
                  {r.custom ? ' · modded' : ''}
                </small>
              </li>
            ))}
          </ul>
        </>
      )}

      <h2>Existing items</h2>
      <div className="row">
        <select value={kind} onChange={(e) => setKind(e.target.value as ItemKind)}>
          {KINDS.map((k) => (
            <option key={k.kind} value={k.kind}>
              {k.label}
            </option>
          ))}
        </select>
        <input className="grow" value={q} onChange={(e) => setQ(e.target.value)} placeholder="Search by name…" />
      </div>
      {itemsError && <p className="err">{itemsError}</p>}
      {items && (
        <div className="table-wrap">
          <table>
            <thead>
              <tr>
                <th>Name</th>
                <th>Stat entry</th>
                <th>Rarity</th>
              </tr>
            </thead>
            <tbody>
              {items.map((i) => (
                <tr key={i.stat}>
                  <td>{i.name || <span className="muted">(unnamed)</span>}</td>
                  <td>
                    <code>{i.stat}</code>
                  </td>
                  <td>{i.rarity}</td>
                </tr>
              ))}
              {items.length === 0 && (
                <tr>
                  <td colSpan={3} className="muted">
                    No matches.
                  </td>
                </tr>
              )}
            </tbody>
          </table>
        </div>
      )}
    </>
  )
}

/* ---------- Step 3: Item type ---------- */

function StepKind(props: {
  catalog: Catalog | null
  project: ModProject
  itemId: string | null
  onSelect: (id: string) => void
  onProject: (p: ModProject, newItemId?: string | null) => void
  onNext: () => void
  onGoto: (step: number) => void
}) {
  const { project, itemId } = props
  const { busy, error, run } = useAsync()
  const races = project.races ?? []

  const add = async (kind: ItemKind) => {
    const p = await run(() => api.addItem(project.id, kind))
    if (p) {
      const added = p.items.find((i) => !project.items.some((o) => o.id === i.id))
      props.onProject(p, added?.id ?? null)
      props.onNext()
    }
  }

  const addRace = async () => {
    const p = await run(() => api.addRace(project.id))
    if (p) {
      const added = p.races.find((r) => !races.some((o) => o.id === r.id))
      props.onProject(p, added?.id ?? null)
      props.onNext()
    }
  }

  const fallback = (p: ModProject) => ownItems(p)[0]?.id ?? p.races?.[0]?.id ?? null

  const remove = async (item: ModItem) => {
    if (!window.confirm('Remove “' + item.displayName + '” from this mod?')) return
    const p = await run(() => api.deleteItem(project.id, item.id))
    if (p) props.onProject(p, itemId === item.id ? fallback(p) : undefined)
  }

  const removeRace = async (race: ModRace) => {
    if (!window.confirm('Remove the race “' + race.displayName + '” from this mod? Saves with a character of this race will no longer load it.')) return
    const p = await run(() => api.deleteRace(project.id, race.id))
    if (p) props.onProject(p, itemId === race.id ? fallback(p) : undefined)
  }

  return (
    <>
      {project.adopted && (
        <>
          <p className="lead">
            “{project.adopted.modName}” is an installed mod, opened like one you made. What it holds is listed under “In this
            mod”, “No model needed” and “Also in this mod” below; you can change those and add to them.
          </p>
          <AdoptedModFiles project={project} />
        </>
      )}
      <p className="lead">Select what you want to create.</p>
      <div className="kind-grid">
        {KINDS.map((k) => (
          <button key={k.kind} className="kind-card" disabled={busy} onClick={() => add(k.kind)}>
            <strong>{k.label}</strong>
            <small>{k.hint}</small>
          </button>
        ))}
        <button className="kind-card race" disabled={busy} onClick={addRace}>
          <strong>Custom race</strong>
          <small>A new playable race based on an existing one</small>
        </button>
      </div>
      {error && <p className="err">{error}</p>}

      <h2>In this mod</h2>
      {ownItems(project).length === 0 && races.length === 0 && (
        <p className="muted">Nothing with a model yet — pick something above to add it.</p>
      )}
      <ModContents project={project} selectedId={itemId ?? ''} onSelect={props.onSelect} showAll />
      {(() => {
        // the entry picked above can be taken out of the mod here
        const pickedRace = races.find((r) => r.id === itemId)
        const pickedItem = ownItems(project).find((i) => i.id === itemId)
        if (!pickedRace && !pickedItem) return null
        return (
          <div className="row">
            <button className="btn" onClick={props.onNext}>
              Open “{pickedRace?.displayName ?? pickedItem!.displayName}”
            </button>
            <button className="link danger" disabled={busy} onClick={() => (pickedRace ? removeRace(pickedRace) : remove(pickedItem!))}>
              Remove it from this mod
            </button>
          </div>
        )
      })()}
      <ModExtras
        project={project}
        catalog={props.catalog}
        onProject={(p) => props.onProject(p)}
        onOpenModel={(p, modelItemId) => {
          props.onProject(p, modelItemId)
          props.onGoto(S.blender)
        }}
      />
    </>
  )
}

/* ---------- Everything in the mod, for switching between entries ---------- */

// What the list was last set to; the details page is rebuilt for every entry picked, and should not forget it.
const contentsView = { open: null as boolean | null, query: '', category: 'all' }

const CATEGORY_LABELS: Record<string, string> = {
  race: 'Races',
  outfit: 'Outfits',
  armor: 'Armour',
  helmet: 'Helmets',
  gloves: 'Gloves',
  boots: 'Boots',
  cloak: 'Cloaks',
  underwear: 'Underwear',
  hair: 'Hair',
  stock: 'In-game items',
}

function ModContents(props: {
  project: ModProject
  selectedId: string
  selectedName?: string
  onSelect: (id: string) => void
  /** Keep the list on show whenever there is anything to list (the "In this mod" overview), also with one entry. */
  showAll?: boolean
}) {
  const { project, selectedId } = props
  type Entry = { id: string; name: string; category: string; detail: string; item?: ModItem }
  const entries: Entry[] = [
    ...(project.races ?? []).map((r) => ({ id: r.id, name: r.displayName, category: 'race', detail: 'race · based on ' + r.baseRaceName })),
    ...ownItems(project).map((i) => ({
      id: i.id,
      name: i.displayName,
      // an in-game item given a mesh for a race is its own group: it is not a new item
      category: i.stockItem ? 'stock' : i.kind,
      detail: (i.stockItem ? 'in-game ' : '') + i.kind + ' · ' + (hasFit(i) ? Object.keys(i.fits).length + ' fitted' : 'no mesh yet'),
      item: i,
    })),
  ]
  const many = entries.length > 4
  const [open, setOpenState] = useState(props.showAll ? true : (contentsView.open ?? !many))
  const [query, setQueryState] = useState(contentsView.query)
  const [category, setCategoryState] = useState(contentsView.category)
  const setOpen = (v: boolean) => {
    contentsView.open = v
    setOpenState(v)
  }
  const setQuery = (v: string) => {
    contentsView.query = v
    setQueryState(v)
  }
  const setCategory = (v: string) => {
    contentsView.category = v
    setCategoryState(v)
  }
  const counts = new Map<string, number>()
  for (const e of entries) counts.set(e.category, (counts.get(e.category) ?? 0) + 1)
  const categories = Object.keys(CATEGORY_LABELS).filter((c) => counts.has(c))
  const active = category !== 'all' && counts.has(category) ? category : 'all'
  const words = query.toLowerCase().split(' ').filter(Boolean)
  const shown = entries.filter(
    (e) => (active === 'all' || e.category === active) && words.every((w) => (e.name + ' ' + e.detail).toLowerCase().includes(w)),
  )
  const current = entries.find((e) => e.id === selectedId)
  const icon = (e: Entry) =>
    e.category === 'race' ? (
      <span className="race-badge">R</span>
    ) : e.item!.kind === 'hair' ? (
      <span className="race-badge">H</span>
    ) : (
      <img src={'/api/projects/' + project.id + '/items/' + e.id + '/icon?v=' + e.item!.iconVersion + e.item!.iconMode + (e.item!.stockIcon ?? '')} alt="" />
    )
  const label = (e: Entry) => (e.id === selectedId ? props.selectedName || e.name : e.name)
  return (
    <div className="contents">
      {current && (
        <div className="contents-current">
          <span className="item-tab selected" style={{ flex: 1, cursor: 'default' }}>
            {icon(current)}
            <span>
              <strong>{label(current)}</strong>
              <small>{current.detail}</small>
            </span>
          </span>
          {entries.length > 1 && !props.showAll && (
            <button className="btn" onClick={() => setOpen(!open)}>
              {open ? 'Hide list' : 'Switch… (' + entries.length + ')'}
            </button>
          )}
        </div>
      )}
      {((open && entries.length > 1) || (props.showAll && entries.length > 0)) && (
        <div className="contents-picker">
          {many && (
            <>
              <input value={query} onChange={(e) => setQuery(e.target.value)} placeholder="Search this mod by name…" />
              <div className="chips">
                <button className={active === 'all' ? 'chip selected' : 'chip'} onClick={() => setCategory('all')}>
                  All <small>{entries.length}</small>
                </button>
                {categories.map((c) => (
                  <button key={c} className={active === c ? 'chip selected' : 'chip'} onClick={() => setCategory(c)}>
                    {CATEGORY_LABELS[c]} <small>{counts.get(c)}</small>
                  </button>
                ))}
              </div>
            </>
          )}
          <ul className="item-tabs item-scroll">
            {shown.length === 0 && <li className="muted">Nothing matches.</li>}
            {shown.map((e) => (
              <li key={e.id}>
                <button
                  className={e.id === selectedId ? 'item-tab selected' : 'item-tab'}
                  onClick={() => {
                    // with a long list, picking closes it again
                    if (many && !props.showAll) setOpen(false)
                    props.onSelect(e.id)
                  }}
                >
                  {icon(e)}
                  <span>
                    <strong>{label(e)}</strong>
                    <small>{e.detail}</small>
                  </span>
                </button>
              </li>
            ))}
          </ul>
        </div>
      )}
    </div>
  )
}

/* ---------- Custom race: its own body (steps 6 and 7) ---------- */

function StepRaceBody(props: {
  project: ModProject
  race: ModRace
  onProject: (p: ModProject) => void
  onMode: (m: 'stock' | 'own') => void
}) {
  const { project, race } = props
  const { busy, error, run } = useAsync()
  const create = async (mode: 'stock' | 'own') => {
    const p = await run(() => api.createRaceBody(project.id, race.id))
    if (p) {
      props.onMode(mode)
      props.onProject(p)
    }
  }
  return (
    <>
      <p className="lead">
        {race.displayName} currently uses the bodies of {race.baseRaceName}, shown on the right. It can have a body of
        its own instead. Choose where that body starts from:
      </p>
      <div className="row">
        <button className="btn primary big" disabled={busy} onClick={() => create('stock')}>
          {busy ? 'Setting up…' : `Start from ${race.baseRaceName}'s body`}
        </button>
        <button className="btn big" disabled={busy} onClick={() => create('own')}>
          Use my own model
        </button>
      </div>
      <ul className="steps">
        <li>
          <strong>{race.baseRaceName}'s body:</strong> the game's model opens in Blender as editable meshes (body, head,
          hair) for you to reshape and repaint.
        </li>
        <li>
          <strong>My own model:</strong> a humanoid model you already have (a VRChat avatar, VRM, FBX…) is converted
          onto the game's skeleton.
        </li>
      </ul>
      {error && <p className="err">{error}</p>}
      <p className="muted">Skip this step to keep the base race's bodies as they are.</p>
    </>
  )
}

/* ---------- Custom race: base race (step 4) and details (step 5) ---------- */

function StepRaceBase(props: { race: ModRace; catalog: Catalog | null; error: string | null; onChange: (r: ModRace) => void }) {
  const { race, catalog } = props
  if (props.error) return <p className="err">{props.error}</p>
  if (!catalog) return <p className="muted">Reading races from the game files…</p>
  return (
    <>
      <p className="lead">Pick the race your new race is based on.</p>
      <p className="muted">
        The new race gets this race's bodies, faces, hair, colours and racial traits under its own name. Its characters
        wear the same outfits, and other characters in the game react to them as this race.
      </p>
      <ul className="race-picks">
        {catalog.playableRaces.map((r) => (
          <li key={r.id}>
            <label className={r.custom ? 'race-pick custom' : 'race-pick'}>
              <input
                type="radio"
                name="base-race"
                checked={r.id === race.baseRaceId}
                onChange={() => props.onChange({ ...race, baseRaceId: r.id, baseRaceName: r.name })}
              />
              {r.name}
              {r.custom && <span className="tag">modded</span>}
            </label>
          </li>
        ))}
      </ul>
      {!catalog.playableRaces.some((r) => r.id === race.baseRaceId) && (
        <p className="warn-text">
          The current base race ({race.baseRaceName}) is not in the game data any more. Pick another, or the race will be
          left out of the build.
        </p>
      )}
    </>
  )
}

function StepRaceDetails(props: {
  project: ModProject
  race: ModRace
  onChange: (r: ModRace) => void
  onSelect: (id: string) => void
  onProject: (p: ModProject) => void
  capturePortrait: () => string | null
  /** 'details' = how the race appears; 'traits' = what the race can do (its own step). */
  part?: 'details' | 'traits'
}) {
  const { project, race } = props
  const traitsOnly = props.part === 'traits'
  const [name, setName] = useState(race.displayName)
  const [description, setDescription] = useState(race.description)
  const [scale, setScale] = useState(race.scale ?? 1)
  const [allowPrivate, setAllowPrivate] = useState(!!race.allowPrivateParts)
  const [privateKind, setPrivateKind] = useState(race.privateKind ?? 'auto')
  const [customTraits, setCustomTraits] = useState(!!race.customTraits)
  const [traits, setTraits] = useState<RaceTraits | null>(race.traits ?? null)
  const [savedAt, setSavedAt] = useState<number | null>(null)
  const dirty =
    name !== race.displayName ||
    description !== race.description ||
    scale !== (race.scale ?? 1) ||
    allowPrivate !== !!race.allowPrivateParts ||
    privateKind !== (race.privateKind ?? 'auto') ||
    customTraits !== !!race.customTraits ||
    (customTraits && JSON.stringify(traits) !== JSON.stringify(race.traits ?? null))
  const save = () => {
    if (!dirty) return
    props.onChange({
      ...race,
      displayName: name.trim() || 'New Race',
      description,
      scale,
      allowPrivateParts: allowPrivate,
      privateKind,
      customTraits,
      traits: customTraits ? traits : null,
    })
    setSavedAt(Date.now())
  }
  // Unsaved edits are saved rather than lost when switching entry or leaving this step.
  const pending = useRef({ dirty, save })
  pending.current = { dirty, save }
  useEffect(
    () => () => {
      if (pending.current.dirty) pending.current.save()
    },
    [],
  )

  return (
    <>
      <p className="lead">
        {traitsOnly
          ? 'What characters of this race can do: its abilities, proficiencies, gods and traits.'
          : 'How the race appears in character creation. Pick an entry to edit it.'}
      </p>
      <ModContents project={project} selectedId={race.id} selectedName={name} onSelect={props.onSelect} />
      {!traitsOnly && (
        <>
      {race.importedId && (
        <p className="muted">
          This race came with “{project.adopted?.modName ?? 'the mod'}”. Its name, description, traits and gods are changed here and
          written into the mod's own files when you build. The preview shows it as the mod draws it; its bodies, heads
          and other looks stay as the mod has them, and are found under “Also in this mod” on Choose What to Make.
        </p>
      )}
      <label className="field">
        <span>Race name</span>
        <input value={name} onChange={(e) => setName(e.target.value)} maxLength={40} />
      </label>
      <label className="field">
        <span>Description</span>
        <textarea value={description} onChange={(e) => setDescription(e.target.value)} rows={4} maxLength={600} />
        <small className="count">{description.length} / 600</small>
      </label>
      {!race.importedId && (
        <>
      <label className="field">
        <span>Player size</span>
        <div className="row">
          <input
            type="range"
            min={50}
            max={150}
            step={1}
            value={Math.round(scale * 100)}
            onChange={(e) => setScale(Number(e.target.value) / 100)}
            style={{ flex: 1 }}
          />
          <input
            type="number"
            min={30}
            max={300}
            step={1}
            value={Math.round(scale * 100)}
            onChange={(e) => {
              const v = Number(e.target.value)
              if (Number.isFinite(v) && v > 0) setScale(Math.min(300, Math.max(30, v)) / 100)
            }}
            style={{ width: 80 }}
          />
          <span>%</span>
          <button className="btn" disabled={scale === 1} onClick={() => setScale(1)}>
            Reset
          </button>
        </div>
        <small className="muted">
          How big {name || 'the race'} is in game. The whole character is scaled together — body, skeleton,
          animations and everything worn — so nothing has to be refitted. 100% is the size it was modelled at.
        </small>
      </label>
      <div className="field">
        <span>Private parts</span>
        <label className="check">
          <input type="checkbox" checked={allowPrivate} onChange={(e) => setAllowPrivate(e.target.checked)} />
          Characters of this race have private parts
        </label>
        <small className="muted">
          On: a mesh named “privatepart” in the race's body becomes its entry in the game's private-parts slot — a
          piece of its own that clothing hides, like the game's. Off: such a mesh is left out and the race has none.
          It needs the race to have a body of its own.
        </small>
        {allowPrivate && (
          <label className="inline">
            <span>The game treats the character as having</span>
            <select value={privateKind} onChange={(e) => setPrivateKind(e.target.value as 'auto' | 'penis' | 'vulva')}>
              <option value="auto">what its body type usually has</option>
              <option value="penis">a penis</option>
              <option value="vulva">a vulva</option>
            </select>
          </label>
        )}
      </div>
      <RacePortraitEditor project={project} race={race} onProject={props.onProject} capture={props.capturePortrait} />
        </>
      )}
        </>
      )}
      {traitsOnly && (
        <RaceTraitsEditor
          race={race}
          modGods={project.gods ?? []}
          modTraits={project.traits ?? []}
          custom={customTraits}
          traits={traits}
          onChange={(c, t) => {
            setCustomTraits(c)
            setTraits(t)
          }}
        />
      )}
      <div className="row">
        <button className="btn primary" disabled={!dirty} onClick={save}>
          Save race
        </button>
        {dirty ? <span className="warn-text">Unsaved changes</span> : savedAt !== null && <span className="ok">Saved</span>}
      </div>
      <p className="muted">
        {race.importedId ? 'Its place among the races: ' + race.baseRaceName : 'Based on ' + race.baseRaceName + ' (change it in step 4)'} · internal name{' '}
        <code>{race.internalName}</code>
      </p>
      <p className="muted">
        To give this race its own hairstyle, add a Hair in step 3 and tick this race in its details.
      </p>
    </>
  )
}
/** The icon the game shows for characters of the race (turn order, party list, dialogue). */
function RacePortraitEditor(props: {
  project: ModProject
  race: ModRace
  onProject: (p: ModProject) => void
  capture: () => string | null
}) {
  const { project, race } = props
  const { busy, error, run } = useAsync()
  const [note, setNote] = useState<string | null>(null)
  const has = !!race.portraitVersion
  const send = async (dataUrl: string) => {
    const p = await run(() => api.setRacePortrait(project.id, race.id, dataUrl))
    if (p) props.onProject(p)
  }
  return (
    <div className="field">
      <span>Character icon</span>
      <div className="row">
        {has ? (
          <img
            src={`/api/projects/${project.id}/files/work/race_${race.id}/portrait.png?v=${race.portraitVersion}`}
            alt="Portrait"
            width={96}
            height={96}
            style={{ borderRadius: 8, border: '1px solid var(--line)' }}
          />
        ) : (
          <span className="muted">Using {race.baseRaceName}'s icon</span>
        )}
        <div>
          <div className="row">
            <button
              className="btn"
              disabled={busy || !race.bodyItemId}
              onClick={() => {
                const shot = props.capture()
                if (shot) {
                  setNote(null)
                  send(shot)
                } else setNote('Nothing is in the viewer to take a picture of.')
              }}
            >
              Take from the viewer
            </button>
            <label className="btn">
              Upload image
              <input
                type="file"
                accept="image/png,image/jpeg"
                hidden
                onChange={(e) => {
                  const file = e.target.files?.[0]
                  e.target.value = ''
                  if (!file) return
                  const reader = new FileReader()
                  reader.onload = () => typeof reader.result === 'string' && send(reader.result)
                  reader.readAsDataURL(file)
                }}
              />
            </label>
            {has && (
              <button
                className="btn"
                disabled={busy}
                onClick={async () => {
                  const p = await run(() => api.clearRacePortrait(project.id, race.id))
                  if (p) props.onProject(p)
                }}
              >
                Remove
              </button>
            )}
          </div>
          <small className="muted">
            The small picture the game shows for the character in the turn order and party list. It needs the race to
            have a body of its own. “Take from the viewer” frames the head of what is shown on the right.
          </small>
        </div>
      </div>
      {(note || error) && <small className="err">{note ?? error}</small>}
    </div>
  )
}

/** Gods the mod adds: a cleric can pick them as their deity in character creation. */
export function GodsEditor(props: { project: ModProject; onProject: (p: ModProject) => void }) {
  const { project } = props
  const saved = project.gods ?? []
  const [gods, setGods] = useState<ModGod[]>(saved)
  const { busy, error, run } = useAsync()
  const savedKey = JSON.stringify(saved)
  useEffect(() => {
    setGods(JSON.parse(savedKey))
  }, [savedKey])
  const dirty = JSON.stringify(gods) !== savedKey
  const save = async (list: ModGod[]) => {
    const p = await run(() => api.saveGods(project.id, list))
    if (p) props.onProject(p)
  }
  const change = (index: number, patch: Partial<ModGod>) => setGods(gods.map((g, i) => (i === index ? { ...g, ...patch } : g)))
  return (
    <div className="field">
      <span>Gods of this mod</span>
      <small className="muted">
        A god made here is added to the game's deities: a cleric picks it in character creation, and it shows as
        their deity. It is offered to every race (the game lists gods for all races); untick it under a race's own
        traits to keep that race from choosing it.
      </small>
      <ul className="plain-list">
        {gods.length === 0 && <li className="muted">None yet</li>}
        {gods.map((g, i) => (
          <li key={g.id || i}>
            <div className="row">
              <input
                value={g.displayName}
                onChange={(e) => change(i, { displayName: e.target.value })}
                maxLength={40}
                placeholder="Name of the god"
                style={{ flex: 1 }}
              />
              <button className="btn" disabled={busy} onClick={() => save(gods.filter((_, x) => x !== i))}>
                Remove
              </button>
            </div>
            <textarea
              value={g.description}
              onChange={(e) => change(i, { description: e.target.value })}
              rows={3}
              maxLength={600}
              placeholder="What character creation says about this god"
            />
          </li>
        ))}
      </ul>
      <div className="row">
        <button className="btn" disabled={busy} onClick={() => setGods([...gods, { id: '', displayName: 'New God', description: '' }])}>
          + Add a god
        </button>
        <button className="btn primary" disabled={busy || !dirty} onClick={() => save(gods)}>
          Save gods
        </button>
        {dirty && <span className="warn-text">Unsaved changes</span>}
      </div>
      {error && <small className="err">{error}</small>}
    </div>
  )
}

/* ---------- the mod's own racial traits ---------- */

const ABILITIES = ['Strength', 'Dexterity', 'Constitution', 'Intelligence', 'Wisdom', 'Charisma']
const SKILLS = [
  'Acrobatics', 'AnimalHandling', 'Arcana', 'Athletics', 'Deception', 'History', 'Insight', 'Intimidation',
  'Investigation', 'Medicine', 'Nature', 'Perception', 'Performance', 'Persuasion', 'Religion', 'SleightOfHand',
  'Stealth', 'Survival',
]
export const DAMAGE_TYPES = [
  'Acid', 'Bludgeoning', 'Cold', 'Fire', 'Force', 'Lightning', 'Necrotic', 'Piercing', 'Poison', 'Psychic',
  'Radiant', 'Slashing', 'Thunder',
]
const PROFICIENCIES = [
  'LightArmor', 'MediumArmor', 'HeavyArmor', 'Shields', 'SimpleWeapons', 'MartialWeapons', 'Daggers', 'Shortswords',
  'Longswords', 'Greatswords', 'Rapiers', 'Scimitars', 'Battleaxes', 'Greataxes', 'Warhammers', 'Spears', 'Pikes',
  'Halberds', 'Glaives', 'Quarterstaffs', 'Shortbows', 'Longbows', 'LightCrossbows', 'HeavyCrossbows', 'HandCrossbows',
]
const TRAIT_ICONS = [
  'Magical', 'Tactical', 'Nature', 'Darkness', 'Death', 'Threat', 'Explosion', 'Ethereal', 'WildAnimal', 'Blood',
  'Invisibility',
].map((n) => 'PassiveFeature_Generic_' + n)

/** Effects a trait can be given without writing the game's notation by hand. Every form is one the game's own passives use. */
const TRAIT_EFFECTS: {
  id: string
  label: string
  choices?: string[]
  number?: { label: string; min: number; max: number; step: number; start: number }
  build: (choice: string, n: number) => string
}[] = [
  { id: 'ability', label: 'Ability score bonus', choices: ABILITIES, number: { label: 'Bonus', min: -4, max: 4, step: 1, start: 1 }, build: (c, n) => `Ability(${c},${n})` },
  { id: 'move', label: 'Extra movement', number: { label: 'Metres', min: 0.5, max: 9, step: 0.5, start: 1.5 }, build: (_, n) => `ActionResource(Movement,${n},0)` },
  { id: 'dark', label: 'Darkvision', choices: ['12 m', '24 m (superior)'], build: (c) => `DarkvisionRangeMin(${c.startsWith('24') ? 24 : 12})` },
  { id: 'resist', label: 'Resistance to a damage type', choices: DAMAGE_TYPES, build: (c) => `Resistance(${c}, Resistant)` },
  { id: 'skill', label: 'Proficiency in a skill', choices: SKILLS, build: (c) => `ProficiencyBonus(Skill,${c})` },
  { id: 'save', label: 'Proficiency in a saving throw', choices: ABILITIES, build: (c) => `ProficiencyBonus(SavingThrow,${c})` },
  { id: 'advskill', label: 'Advantage on a skill', choices: SKILLS, build: (c) => `Advantage(Skill,${c})` },
  { id: 'advsave', label: 'Advantage on a saving throw', choices: ABILITIES, build: (c) => `Advantage(SavingThrow, ${c})` },
  { id: 'prof', label: 'Weapon or armour proficiency', choices: PROFICIENCIES, build: (c) => `Proficiency(${c})` },
  { id: 'hp', label: 'Extra hit points per level', number: { label: 'Per level', min: 1, max: 5, step: 1, start: 1 }, build: (_, n) => `IncreaseMaxHP(Level*${n})` },
  { id: 'ac', label: 'Armour class bonus', number: { label: 'Bonus', min: 1, max: 5, step: 1, start: 1 }, build: (_, n) => `AC(${n})` },
  { id: 'init', label: 'Initiative bonus', number: { label: 'Bonus', min: 1, max: 10, step: 1, start: 2 }, build: (_, n) => `Initiative(${n})` },
  { id: 'carry', label: 'Carrying capacity', number: { label: 'Times normal', min: 1.25, max: 4, step: 0.25, start: 1.5 }, build: (_, n) => `CarryCapacityMultiplier(${n})` },
  { id: 'jump', label: 'Jump distance', number: { label: 'Times normal', min: 1.25, max: 3, step: 0.25, start: 1.5 }, build: (_, n) => `JumpMaxDistanceMultiplier(${n})` },
]

export const splitBoosts = (s: string) => s.split(';').map((x) => x.trim()).filter((x) => x.length > 0)

/** Picks one effect and adds it to a trait. */
export function TraitEffectAdder(props: { onAdd: (boost: string) => void; spells?: ModSpell[] }) {
  const [kind, setKind] = useState(TRAIT_EFFECTS[0].id)
  // The mod's own spells can be handed out by anything that has effects.
  const ownSpells = (props.spells ?? []).filter((s) => s.statName)
  const EFFECTS =
    ownSpells.length > 0
      ? [
          ...TRAIT_EFFECTS,
          {
            id: 'spell',
            label: 'Grants a spell of this mod',
            choices: ownSpells.map((s) => s.displayName),
            build: (c: string) => 'UnlockSpell(' + (ownSpells.find((s) => s.displayName === c)?.statName ?? '') + ')',
          },
        ]
      : TRAIT_EFFECTS
  const effect = EFFECTS.find((e) => e.id === kind) ?? EFFECTS[0]
  const [choice, setChoice] = useState('')
  const [amount, setAmount] = useState<number | null>(null)
  const c = effect.choices?.includes(choice) ? choice : (effect.choices?.[0] ?? '')
  const n = amount ?? effect.number?.start ?? 0
  return (
    <div className="row" style={{ flexWrap: 'wrap' }}>
      <select
        value={effect.id}
        onChange={(e) => {
          setKind(e.target.value)
          setChoice('')
          setAmount(null)
        }}
      >
        {EFFECTS.map((e) => (
          <option key={e.id} value={e.id}>
            {e.label}
          </option>
        ))}
      </select>
      {effect.choices && (
        <select value={c} onChange={(e) => setChoice(e.target.value)}>
          {effect.choices.map((x) => (
            <option key={x} value={x}>
              {x}
            </option>
          ))}
        </select>
      )}
      {effect.number && (
        <label className="inline">
          {effect.number.label}
          <input
            type="number"
            value={n}
            min={effect.number.min}
            max={effect.number.max}
            step={effect.number.step}
            style={{ width: 80 }}
            onChange={(e) => setAmount(Number(e.target.value))}
          />
        </label>
      )}
      <button className="btn" onClick={() => props.onAdd(effect.build(c, n))}>
        + Add effect
      </button>
    </div>
  )
}

/** The traits this mod adds: a name, what the game says about it, an icon and its effects. */
export function TraitsEditor(props: { project: ModProject; onProject: (p: ModProject) => void }) {
  const { project } = props
  const saved = project.traits ?? []
  const [traits, setTraits] = useState<ModTrait[]>(saved)
  const { busy, error, run } = useAsync()
  const savedKey = JSON.stringify(saved)
  useEffect(() => {
    setTraits(JSON.parse(savedKey))
  }, [savedKey])
  const dirty = JSON.stringify(traits) !== savedKey
  const save = async (list: ModTrait[]) => {
    const p = await run(() => api.saveTraits(project.id, list))
    if (p) props.onProject(p)
  }
  const change = (index: number, patch: Partial<ModTrait>) =>
    setTraits(traits.map((t, i) => (i === index ? { ...t, ...patch } : t)))
  return (
    <div className="field">
      <span>Traits of this mod</span>
      <small className="muted">
        A trait made here is a new passive: it shows on the character sheet with the name and description you give
        it, and does what its effects say. Save it here, then give it to a race (under that race's own traits), a
        feat or an item.
      </small>
      <ul className="plain-list">
        {traits.length === 0 && <li className="muted">None yet</li>}
        {traits.map((t, i) => (
          <li key={t.id || i}>
            <div className="row">
              <input
                value={t.displayName}
                onChange={(e) => change(i, { displayName: e.target.value })}
                maxLength={40}
                placeholder="Name of the trait"
                style={{ flex: 1 }}
              />
              <select value={t.icon} onChange={(e) => change(i, { icon: e.target.value })} title="Icon">
                {!TRAIT_ICONS.includes(t.icon) && <option value={t.icon}>{t.icon ? 'Icon: ' + t.icon : 'No icon'}</option>}
                {TRAIT_ICONS.map((x) => (
                  <option key={x} value={x}>
                    {x.replace('PassiveFeature_Generic_', 'Icon: ')}
                  </option>
                ))}
              </select>
              <button className="btn" disabled={busy} onClick={() => save(traits.filter((_, x) => x !== i))}>
                Remove
              </button>
            </div>
            <textarea
              value={t.description}
              onChange={(e) => change(i, { description: e.target.value })}
              rows={2}
              maxLength={600}
              placeholder="What the game says this trait does"
            />
            <small className="muted">Effects</small>
            <ul className="plain-list">
              {splitBoosts(t.boosts).length === 0 && <li className="muted">None yet: the trait would show but do nothing</li>}
              {splitBoosts(t.boosts).map((b, x) => (
                <li key={x} className="row">
                  <code style={{ flex: 1 }}>{b}</code>
                  <button
                    className="btn"
                    onClick={() => change(i, { boosts: splitBoosts(t.boosts).filter((_, y) => y !== x).join(';') })}
                  >
                    Remove
                  </button>
                </li>
              ))}
            </ul>
            <TraitEffectAdder spells={project.spells ?? []} onAdd={(b) => change(i, { boosts: [...splitBoosts(t.boosts), b].join(';') })} />
            <small className="muted">
              Or type effects in the game's own notation, separated by “;” (anything the game's passives use as a boost).
            </small>
            <input value={t.boosts} onChange={(e) => change(i, { boosts: e.target.value })} spellCheck={false} />
            {t.statName && (
              <small className="muted">
                In the game's files: <code>{t.statName}</code>
              </small>
            )}
          </li>
        ))}
      </ul>
      <div className="row">
        <button
          className="btn"
          disabled={busy}
          onClick={() =>
            setTraits([...traits, { id: '', displayName: 'New Trait', description: '', icon: TRAIT_ICONS[0], boosts: '' }])
          }
        >
          + Add a trait
        </button>
        <button className="btn primary" disabled={busy || !dirty} onClick={() => save(traits)}>
          Save traits
        </button>
        {dirty && <span className="warn-text">Unsaved changes</span>}
      </div>
      {error && <small className="err">{error}</small>}
    </div>
  )
}

/** What the race gets at level 1 (passives, boosts, choices) and which gods its clerics cannot pick. */
function RaceTraitsEditor(props: {
  race: ModRace
  modGods: ModGod[]
  modTraits: ModTrait[]
  custom: boolean
  traits: RaceTraits | null
  onChange: (custom: boolean, traits: RaceTraits | null) => void
}) {
  const { race, custom, traits } = props
  const [base, setBase] = useState<BaseRaceTraits | null>(null)
  const [info, setInfo] = useState<Record<string, PassiveInfo>>({})
  const [query, setQuery] = useState('')
  const [found, setFound] = useState<PassiveInfo[]>([])
  const [error, setError] = useState<string | null>(null)

  useEffect(() => {
    let cancelled = false
    api
      .raceTraits(race.baseRaceId)
      .then((b) => {
        if (cancelled) return
        setBase(b)
        setInfo((old) => ({ ...old, ...Object.fromEntries(b.passives.map((p) => [p.name, p])) }))
      })
      .catch((e) => !cancelled && setError(e instanceof Error ? e.message : String(e)))
    return () => {
      cancelled = true
    }
  }, [race.baseRaceId])

  // Names and descriptions for passives chosen earlier.
  const missing = (traits?.passives ?? []).filter((n) => !info[n]).join(',')
  useEffect(() => {
    if (!missing) return
    let cancelled = false
    api
      .describePassives(missing.split(','))
      .then((list) => !cancelled && setInfo((old) => ({ ...old, ...Object.fromEntries(list.map((p) => [p.name, p])) })))
      .catch(() => undefined)
    return () => {
      cancelled = true
    }
  }, [missing])

  useEffect(() => {
    if (!custom || query.trim().length < 2) {
      setFound([])
      return
    }
    let cancelled = false
    const timer = setTimeout(() => {
      api
        .findPassives(query.trim())
        .then((list) => !cancelled && setFound(list))
        .catch(() => !cancelled && setFound([]))
    }, 250)
    return () => {
      cancelled = true
      clearTimeout(timer)
    }
  }, [query, custom])

  const current = traits ?? base?.traits ?? null
  const change = (patch: Partial<RaceTraits>) => current && props.onChange(true, { ...current, ...patch })
  // The mod's own traits are known here, not to the game data the passive search reads.
  const own = Object.fromEntries(
    props.modTraits
      .filter((t) => !!t.statName)
      .map((t) => [t.statName as string, { name: t.statName as string, displayName: t.displayName + ' (this mod)', description: t.description }]),
  ) as Record<string, PassiveInfo>
  const describe = (n: string): PassiveInfo | undefined => own[n] ?? info[n]

  return (
    <div className="field">
      <span>Racial traits</span>
      <label className="check">
        <input
          type="checkbox"
          checked={custom}
          disabled={!base}
          onChange={(e) => props.onChange(e.target.checked, e.target.checked ? (traits ?? base?.traits ?? null) : traits)}
        />
        Give {race.displayName} its own traits (otherwise it has {race.baseRaceName}'s)
      </label>
      {error && <small className="err">{error}</small>}
      {current && (
        <>
          <small className="muted">Passives at level 1</small>
          <ul className="plain-list">
            {current.passives.length === 0 && <li className="muted">None</li>}
            {current.passives.map((n) => (
              <li key={n} className="row">
                <span style={{ flex: 1 }}>
                  <strong>{describe(n)?.displayName ?? n}</strong> <code>{n}</code>
                  {describe(n)?.description && (
                    <>
                      <br />
                      <small className="muted">{describe(n)?.description}</small>
                    </>
                  )}
                </span>
                {custom && (
                  <button className="btn" onClick={() => change({ passives: current.passives.filter((x) => x !== n) })}>
                    Remove
                  </button>
                )}
              </li>
            ))}
          </ul>
          {custom && (
            <>
              {Object.values(own).filter((p) => !current.passives.includes(p.name)).length > 0 && (
                <ul className="plain-list">
                  {Object.values(own)
                    .filter((p) => !current.passives.includes(p.name))
                    .map((p) => (
                      <li key={p.name} className="row">
                        <span style={{ flex: 1 }}>
                          <strong>{p.displayName}</strong>
                          {p.description && (
                            <>
                              <br />
                              <small className="muted">{p.description}</small>
                            </>
                          )}
                        </span>
                        <button className="btn" onClick={() => change({ passives: [...current.passives, p.name] })}>
                          Add
                        </button>
                      </li>
                    ))}
                </ul>
              )}
              <input
                value={query}
                onChange={(e) => setQuery(e.target.value)}
                placeholder="Add a passive: search the game's passives (e.g. darkvision, lucky, fey ancestry)"
              />
              {found.length > 0 && (
                <ul className="plain-list" style={{ maxHeight: 220, overflowY: 'auto' }}>
                  {found
                    .filter((p) => !current.passives.includes(p.name))
                    .map((p) => (
                      <li key={p.name} className="row">
                        <span style={{ flex: 1 }}>
                          <strong>{p.displayName}</strong> <code>{p.name}</code>
                          {p.description && (
                            <>
                              <br />
                              <small className="muted">{p.description}</small>
                            </>
                          )}
                        </span>
                        <button
                          className="btn"
                          onClick={() => {
                            setInfo((old) => ({ ...old, [p.name]: p }))
                            change({ passives: [...current.passives, p.name] })
                          }}
                        >
                          Add
                        </button>
                      </li>
                    ))}
                </ul>
              )}
              <small className="muted">
                Boosts at level 1, in the game's own notation, separated by “;”. Movement speed is
                ActionResource(Movement,9,0) — 9 metres; ability bonuses are Ability(Strength,1).
              </small>
              <input value={current.boosts} onChange={(e) => change({ boosts: e.target.value })} spellCheck={false} />
              <small className="muted">
                Choices offered in character creation (advanced; leave as is unless you remove the passive it names).
              </small>
              <input value={current.selectors} onChange={(e) => change({ selectors: e.target.value })} spellCheck={false} />
              <small className="muted">Gods a cleric of this race can choose</small>
              <div className="check-grid">
                {[...props.modGods.map((g) => ({ id: g.id, name: g.displayName + ' (this mod)' })), ...(base?.gods ?? [])].map((g) => (
                  <label key={g.id} className="check">
                    <input
                      type="checkbox"
                      checked={!current.excludedGods.includes(g.id)}
                      onChange={(e) =>
                        change({
                          excludedGods: e.target.checked
                            ? current.excludedGods.filter((x) => x !== g.id)
                            : [...current.excludedGods, g.id],
                        })
                      }
                    />
                    {g.name}
                  </label>
                ))}
              </div>
            </>
          )}
        </>
      )}
    </div>
  )
}

/* ---------- Step 4: Race ---------- */

function StepRace(props: {
  project: ModProject
  item: ModItem
  catalog: Catalog | null
  error: string | null
  onChange: (i: ModItem) => void
}) {
  const { project, item, catalog, error, onChange } = props
  // Races made in this mod that have a body of their own can be fitted directly.
  const ownRaces = (project.races ?? []).filter((r) => r.bodyItemId && hasFit(project.items.find((i) => i.id === r.bodyItemId) ?? null))
  const ownRacePicker = ownRaces.length > 0 && item.kind !== 'hair' && (
    <>
      <h2>Races in this mod</h2>
      <p className="muted">
        Fit the item on the race's own body and skeleton. Only that race wears this mesh; pick an in-game item in the
        next step to give an existing outfit a version for it.
      </p>
      <ul className="list">
        {ownRaces.map((r) => (
          <li key={r.id} className={item.forRaceId === r.id ? 'selected' : ''}>
            <button className="list-main" onClick={() => onChange({ ...item, forRaceId: r.id })}>
              <strong>{r.displayName}</strong>
              <small>its own body · moves like {r.baseRaceName}</small>
            </button>
            {item.forRaceId === r.id && (
              <button className="link" onClick={() => onChange({ ...item, forRaceId: undefined, stockItem: undefined })}>
                Use stock bodies instead
              </button>
            )}
          </li>
        ))}
      </ul>
    </>
  )
  if (item.forRaceId) {
    return (
      <>
        <p className="lead">This item is fitted for one of this mod's races.</p>
        {ownRacePicker}
      </>
    )
  }
  if (error) return <p className="err">{error}</p>
  if (!catalog) return <p className="muted">Reading races from the game files…</p>

  const all = catalog.races.flatMap((r) => r.bodies)
  const usable = all.filter((b) => b.available)

  const setFit = (key: string) => {
    const bodies = item.bodies.includes(key) ? item.bodies : [...item.bodies, key]
    onChange({ ...item, fitBody: key, bodies })
  }
  const toggle = (key: string) => {
    if (key === item.fitBody) return
    const bodies = item.bodies.includes(key) ? item.bodies.filter((b) => b !== key) : [...item.bodies, key]
    onChange({ ...item, bodies })
  }

  return (
    <>
      {ownRacePicker}
      {ownRacePicker && <h2>Stock bodies</h2>}
      <p className="lead">
        Pick the body you will fit the mesh to in Blender, then tick every other body that should be able to wear it.
      </p>
      <p className="muted">
        Bodies that share a skeleton shape (for example elves and humans) usually wear each other's meshes well. Very
        different bodies (dwarves, halflings, dragonborn) show clipping unless you fit a separate mesh.
      </p>
      <div className="row">
        <button className="btn" onClick={() => onChange({ ...item, bodies: usable.map((b) => b.key) })}>
          Select all
        </button>
        <button className="btn" onClick={() => onChange({ ...item, bodies: item.fitBody ? [item.fitBody] : [] })}>
          Only the fit body
        </button>
      </div>
      <h2>By race</h2>
      <p className="muted">
        Tick a race to tick every body its characters can have. Several races share bodies (elves and half-elves wear
        the human ones), so one fitted mesh often covers more than one race.
      </p>
      <ul className="race-picks">
        {catalog.playableRaces.map((r) => {
          const keys = [...new Set(r.bodies.filter((b) => b.available && b.equipmentRace).map((b) => b.equipmentRace as string))]
          const on = keys.length > 0 && keys.every((k) => item.bodies.includes(k))
          const some = keys.some((k) => item.bodies.includes(k))
          return (
            <li key={r.id}>
              <label className={r.custom ? 'race-pick custom' : 'race-pick'} title={r.bodies.map((b) => b.bodyType + ' wears ' + (b.equipmentLabel ?? 'an unknown body')).join('\n')}>
                <input
                  type="checkbox"
                  checked={on}
                  disabled={keys.length === 0}
                  ref={(el) => {
                    if (el) el.indeterminate = some && !on
                  }}
                  onChange={() =>
                    onChange({
                      ...item,
                      bodies: on
                        ? item.bodies.filter((b) => !keys.includes(b) || b === item.fitBody)
                        : [...new Set([...item.bodies, ...keys])],
                    })
                  }
                />
                {r.name}
                {r.custom && <span className="tag">modded</span>}
              </label>
            </li>
          )
        })}
      </ul>

      <h2>By body</h2>
      {catalog.races.map((r) => (
        <div key={r.id} className="race-block">
          <h3>
            {r.name}
            {r.custom && <span className="tag">modded</span>}
          </h3>
          <div className="body-grid">
            {r.bodies.map((b) => (
              <div key={b.key} className={`body-row${b.key === item.fitBody ? ' fit' : ''}${b.available ? '' : ' off'}`}>
                <label>
                  <input
                    type="checkbox"
                    checked={item.bodies.includes(b.key)}
                    disabled={!b.available || b.key === item.fitBody}
                    onChange={() => toggle(b.key)}
                  />
                  {b.bodyType}
                </label>
                <button className="link" disabled={!b.available} onClick={() => setFit(b.key)}>
                  {b.key === item.fitBody ? 'Fit body' : b.available ? 'Fit to this' : 'mesh not found'}
                </button>
              </div>
            ))}
          </div>
        </div>
      ))}
    </>
  )
}

/* ---------- Step 5: Details ---------- */

function StepDetails(props: {
  catalog: Catalog | null
  project: ModProject
  item: ModItem
  onChange: (i: ModItem) => void
  onProject: (p: ModProject) => void
  onSelect: (itemId: string) => void
  captureIcon: () => string | null
}) {
  const { project, item, onChange } = props
  // Edits stay local until saved, so typing does not round-trip the server on every key.
  const [name, setName] = useState(item.displayName)
  const [description, setDescription] = useState(item.description)
  const [rarity, setRarity] = useState(item.rarity)
  const [price, setPrice] = useState(item.price ? String(item.price) : '')
  const [savedAt, setSavedAt] = useState<number | null>(null)

  const priceValue = Math.max(0, Math.floor(Number(price) || 0))
  const dirty =
    name !== item.displayName || description !== item.description || rarity !== item.rarity || priceValue !== (item.price ?? 0)
  const save = () => {
    if (!dirty) return
    onChange({ ...item, displayName: name.trim() || 'New Item', description, rarity, price: priceValue > 0 ? priceValue : null })
    setSavedAt(Date.now())
  }

  // Unsaved edits are saved rather than lost when switching item or leaving this step.
  const pending = useRef({ dirty, save })
  pending.current = { dirty, save }
  // The panel is remounted per item (keyed by id), so this runs when switching item or leaving the step.
  useEffect(
    () => () => {
      if (pending.current.dirty) pending.current.save()
    },
    [],
  )

  return (
    <>
      <p className="lead">How this item appears in game.</p>
      <ModContents project={project} selectedId={item.id} selectedName={name} onSelect={props.onSelect} />
      {item.kind !== 'hair' && <InGameItemSection project={project} item={item} onChange={onChange} />}
      {item.kind !== 'hair' && item.kind !== 'body' && <HiddenAreasEditor project={project} item={item} onChange={onChange} />}
      {item.stockItem ? null : (
        <>
      <label className="field">
        <span>Item name</span>
        <input value={name} onChange={(e) => setName(e.target.value)} maxLength={60} />
      </label>
      <label className="field">
        <span>Description</span>
        <textarea value={description} onChange={(e) => setDescription(e.target.value)} rows={4} maxLength={500} />
        <small className="count">{description.length} / 500</small>
      </label>
      {item.kind !== 'hair' && (
        <label className="field">
          <span>Rarity</span>
          <select value={rarity} onChange={(e) => setRarity(e.target.value)}>
            {RARITIES.map((r) => (
              <option key={r} value={r}>
                {r === 'VeryRare' ? 'Very Rare' : r}
              </option>
            ))}
          </select>
        </label>
      )}
      {item.kind !== 'hair' && (
        <label className="field">
          <span>Price (gold)</span>
          <input
            type="number"
            min={0}
            max={1000000}
            step={1}
            value={price}
            placeholder="As its rarity gives it"
            onChange={(e) => setPrice(e.target.value)}
          />
          <small className="muted">What the item is worth. Traders ask more and pay less than this, as with every item. Empty = the game's usual price for its rarity.</small>
        </label>
      )}
      <div className="row">
        <button className="btn primary" disabled={!dirty} onClick={save}>
          Save item
        </button>
        {dirty ? (
          <span className="warn-text">Unsaved changes</span>
        ) : (
          savedAt !== null && <span className="ok">Saved</span>
        )}
      </div>
      {item.kind !== 'hair' && item.kind !== 'body' && (
        <>
          {item.kind === 'armor' && (
            <label className="field">
              <span>Armour class</span>
              <input
                type="number"
                min={1}
                max={30}
                value={item.armorClass ?? ''}
                placeholder="As plain armour of this kind"
                onChange={(e) => onChange({ ...item, armorClass: Number(e.target.value) > 0 ? Math.floor(Number(e.target.value)) : null })}
              />
            </label>
          )}
          <PowersEditor
            project={project}
            boosts={item.boosts ?? ''}
            passives={item.passives ?? []}
            what="the item, while worn,"
            onChange={(patch) => onChange({ ...item, ...patch })}
          />
        </>
      )}
      {item.kind === 'hair' ? <HairRaces {...props} /> : <IconSection {...props} />}
      <p className="muted">
        Internal name: <code>{item.statName}</code>
      </p>
        </>
      )}
    </>
  )
}

/* ---------- Which parts of the body an item hides when worn ---------- */

const AREA_ORDER = [
  'Torso', 'decolletage_01', 'decolletage_02', 'Shoulders', 'upperarm', 'lowerarm', 'wrists', 'hands',
  'Thighs', 'knees', 'shins', 'feet',
]
const AREA_LABELS: Record<string, string> = {
  Torso: 'Torso', decolletage_01: 'Upper chest', decolletage_02: 'Collar / neckline', Shoulders: 'Shoulders',
  upperarm: 'Upper arms', lowerarm: 'Lower arms', wrists: 'Wrists', hands: 'Hands',
  Thighs: 'Thighs', knees: 'Knees', shins: 'Shins', feet: 'Feet',
}

function HiddenAreasEditor(props: { project: ModProject; item: ModItem; onChange: (i: ModItem) => void }) {
  const { project, item } = props
  const [info, setInfo] = useState<{ all: string[]; defaults: string[]; keepHairDefault: boolean } | null>(null)
  const stock = item.stockItem?.templateId
  useEffect(() => {
    let cancelled = false
    api
      .hiddenAreas(project.id, item.id)
      .then((r) => !cancelled && setInfo({ all: r.all, defaults: r.defaults, keepHairDefault: r.keepHairDefault }))
      .catch(() => !cancelled && setInfo(null))
    return () => {
      cancelled = true
    }
  }, [project.id, item.id, stock, item.seedBody, item.forRaceId])
  if (!info) return null
  const current = item.hiddenAreas ?? info.defaults
  const custom = item.hiddenAreas != null
  const main = AREA_ORDER.filter((a) => info.all.includes(a))
  const other = info.all.filter((a) => !AREA_ORDER.includes(a))
  const toggle = (area: string, on: boolean) =>
    props.onChange({ ...item, hiddenAreas: on ? [...current.filter((a) => a !== area), area] : current.filter((a) => a !== area) })
  const box = (area: string) => (
    <label key={area} className="check">
      <input type="checkbox" checked={current.includes(area)} onChange={(e) => toggle(area, e.target.checked)} />
      {AREA_LABELS[area] ?? area.replace(/_/g, ' ')}
      {item.stockItem && info.defaults.includes(area) !== current.includes(area) && <small className="warn-text"> changed</small>}
    </label>
  )
  const keepHair = item.keepHair ?? info.keepHairDefault
  return (
    <div className="field">
      {item.kind === 'helmet' && (
        <>
          <span>Hair</span>
          <label className="check">
            <input
              type="checkbox"
              checked={keepHair}
              onChange={(e) => props.onChange({ ...item, keepHair: e.target.checked === info.keepHairDefault ? null : e.target.checked })}
            />
            Keep the wearer's hair visible under it (like a circlet)
            {item.keepHair != null && <small className="warn-text"> changed</small>}
          </label>
          <small className="muted">Off, the game hides the hair while this is worn, as it does for helmets and hats.</small>
        </>
      )}
      <span>Hides these body parts</span>
      <small className="muted">
        The game cuts the ticked areas out of the body while this item is worn, so skin cannot poke through.
        {item.stockItem
          ? ' The ticks start as the game has them for this item; change them where it shows on your race.'
          : item.kind === 'underwear'
            ? " Underwear starts with the private parts ticked, as the game's own underwear has it; tick whatever else it fully covers."
            : ' Tick what the item fully covers.'}
      </small>
      <div className="check-grid">{main.map(box)}</div>
      {other.length > 0 && (
        <details>
          <summary className="muted">More (underwear, private parts, attachments)</summary>
          <div className="check-grid">{other.map(box)}</div>
        </details>
      )}
      {custom && (
        <div className="row">
          <button className="btn" onClick={() => props.onChange({ ...item, hiddenAreas: null })}>
            {item.stockItem ? "Back to the game's own" : 'Clear'}
          </button>
        </div>
      )}
    </div>
  )
}

/* ---------- In-game item: give an existing item a mesh for one of the mod's races ---------- */

function InGameItemSection(props: { project: ModProject; item: ModItem; onChange: (i: ModItem) => void }) {
  const { project, item, onChange } = props
  const [picking, setPicking] = useState(false)
  const race = (project.races ?? []).find((r) => r.id === item.forRaceId)
  if (item.stockItem) {
    return (
      <div className="stock-item">
        <h2>In-game item</h2>
        <dl className="facts">
          <dt>Name</dt>
          <dd>{item.stockItem.name || item.stockItem.stat}</dd>
          <dt>Game id</dt>
          <dd>
            <code>{item.stockItem.stat}</code>
          </dd>
          <dt>Fitted for</dt>
          <dd>{race ? race.displayName : <span className="err">No race chosen — pick one in Select Race</span>}</dd>
        </dl>
        <p className="muted">
          Name, description, stats, icon and materials stay the game's own. The mod only adds a mesh of it for{' '}
          {race ? race.displayName : 'the race'}; every other race keeps wearing the original.
        </p>
        <div className="row">
          <button className="btn" onClick={() => setPicking(true)}>
            Choose another in-game item
          </button>
          <button className="btn" onClick={() => onChange({ ...item, stockItem: undefined })}>
            Make it a new item instead
          </button>
        </div>
        {picking && (
          <GameItemPicker
            kind={item.kind}
            onClose={() => setPicking(false)}
            onPick={(g, k) => {
              setPicking(false)
              onChange({ ...item, kind: k, stockItem: { stat: g.stat, templateId: g.templateId, name: g.name }, displayName: g.name || g.stat })
            }}
          />
        )}
      </div>
    )
  }
  // An in-game item is fitted for one of this mod's races that has a body of its own.
  const ownRaces = (project.races ?? []).filter((r) => r.bodyItemId && hasFit(project.items.find((i) => i.id === r.bodyItemId) ?? null))
  if (ownRaces.length === 0) {
    return (
      <p className="muted">
        To fit an item that is already in the game, the mod first needs a race with a body of its own (Custom race →
        Blender Integration).
      </p>
    )
  }
  const target = race && ownRaces.some((r) => r.id === race.id) ? race : ownRaces[0]
  return (
    <div className="stock-item">
      <div className="row">
        <button className="btn primary" onClick={() => setPicking(true)}>
          Use in-game item
        </button>
        <span className="muted">Give an outfit that already exists in the game a version for</span>
        {ownRaces.length === 1 ? (
          <strong>{target.displayName}</strong>
        ) : (
          <select value={target.id} onChange={(e) => onChange({ ...item, forRaceId: e.target.value })}>
            {ownRaces.map((r) => (
              <option key={r.id} value={r.id}>
                {r.displayName}
              </option>
            ))}
          </select>
        )}
      </div>
      {picking && (
        <GameItemPicker
          kind={item.kind}
          raceName={target.displayName}
          done={Object.fromEntries(
            project.items
              .filter((i) => i.stockItem && i.forRaceId === target.id)
              .map((i) => [i.stockItem!.stat, i.fits?.['RACE_' + target.internalName] ? 'fitted' : 'added'] as [string, 'fitted' | 'added']),
          )}
          onClose={() => setPicking(false)}
          onPick={(g, k) => {
            setPicking(false)
            onChange({
              ...item,
              kind: k,
              forRaceId: target.id,
              stockItem: { stat: g.stat, templateId: g.templateId, name: g.name },
              displayName: g.name || g.stat,
            })
          }}
        />
      )}
    </div>
  )
}

function GameItemPicker(props: { kind: ItemKind; done?: Record<string, 'fitted' | 'added'>; raceName?: string; onClose: () => void; onPick: (g: GameItem, kind: ItemKind) => void }) {
  const [kind, setKind] = useState<ItemKind>(props.kind)
  const [q, setQ] = useState('')
  const [items, setItems] = useState<GameItem[] | null>(null)
  const [error, setError] = useState<string | null>(null)
  // "From a save": what a character of a saved game carries, instead of every item of one type
  const [fromSave, setFromSave] = useState(false)
  const [saves, setSaves] = useState<SaveInfo[] | null>(null)
  const [saveId, setSaveId] = useState('')
  const [party, setParty] = useState<SaveCharacter[] | null>(null)
  const [who, setWho] = useState(0)

  useEffect(() => {
    if (!fromSave || saves) return
    api
      .saves()
      .then((r) => {
        setSaves(r)
        if (r.length > 0) setSaveId(r[0].id)
      })
      .catch((e) => setError(e instanceof Error ? e.message : String(e)))
  }, [fromSave, saves])
  useEffect(() => {
    if (!fromSave || !saveId) return
    let cancelled = false
    setParty(null)
    setError(null)
    api
      .saveParty(saveId)
      .then((r) => {
        if (cancelled) return
        setParty(r)
        setWho(0)
      })
      .catch((e) => !cancelled && setError(e instanceof Error ? e.message : String(e)))
    return () => {
      cancelled = true
    }
  }, [fromSave, saveId])

  useEffect(() => {
    let cancelled = false
    setError(null)
    const t = setTimeout(() => {
      api
        .gameItems(kind, q)
        .then((r) => !cancelled && setItems(r))
        .catch((e) => !cancelled && setError(e instanceof Error ? e.message : String(e)))
    }, 250)
    return () => {
      cancelled = true
      clearTimeout(t)
    }
  }, [kind, q])

  // Items without a name or a template cannot be told apart or fitted.
  const carried = party?.[who]?.items ?? []
  const usable: (GameItem & { kind?: ItemKind; worn?: boolean })[] = fromSave
    ? carried.filter((g) => !q.trim() || g.name.toLowerCase().includes(q.trim().toLowerCase()) || g.stat.toLowerCase().includes(q.trim().toLowerCase()))
    : (items ?? []).filter((g) => g.templateId && g.name)
  const kindLabel = (k?: ItemKind) => KINDS.find((x) => x.kind === k)?.label.replace(/s$/, '') ?? ''
  return (
    <div className="modal-back" onClick={props.onClose}>
      <div className="modal wide" onClick={(e) => e.stopPropagation()}>
        <h1>Choose an in-game item</h1>
        <div className="row">
          <div className="seg">
            <button className={fromSave ? 'btn' : 'btn primary'} onClick={() => setFromSave(false)}>
              All items
            </button>
            <button className={fromSave ? 'btn primary' : 'btn'} onClick={() => setFromSave(true)} title="What a character of one of your saved games is carrying">
              From a save <Experimental note="Reads who carries and wears what from a saved game. It works on the saves it was tried on; a save from another game version may not be read." />
            </button>
          </div>
          {fromSave && saves && saves.length > 0 && (
            <>
              <select value={saveId} onChange={(e) => setSaveId(e.target.value)} title="Saved game, newest first">
                {saves.map((s) => (
                  <option key={s.id} value={s.id}>
                    {(s.leader ? s.leader + ' · ' : '') + s.name + ' · ' + new Date(s.saved).toLocaleString([], { dateStyle: 'medium', timeStyle: 'short' })}
                  </option>
                ))}
              </select>
              {party && party.length > 0 && (
                <select value={who} onChange={(e) => setWho(Number(e.target.value))} title="Whose things">
                  {party.map((c, i) => (
                    <option key={i} value={i}>
                      {c.name} ({c.items.length})
                    </option>
                  ))}
                </select>
              )}
            </>
          )}
        </div>
        <div className="row">
          {!fromSave && (
            <select value={kind} onChange={(e) => setKind(e.target.value as ItemKind)}>
              {KINDS.filter((k) => k.kind !== 'hair').map((k) => (
                <option key={k.kind} value={k.kind}>
                  {k.label}
                </option>
              ))}
            </select>
          )}
          <input className="grow" value={q} onChange={(e) => setQ(e.target.value)} placeholder="Search by name…" autoFocus />
        </div>
        {error && <p className="err">{error}</p>}
        {!fromSave && !items && !error && <p className="muted">Reading items from the game files…</p>}
        {!fromSave && items && usable.length === 0 && <p className="muted">No items match.</p>}
        {fromSave && !error && (!saves || (saveId && !party)) && <p className="muted">Reading the save…</p>}
        {fromSave && saves && saves.length === 0 && <p className="muted">No saved games were found.</p>}
        {fromSave && party && party.length === 0 && <p className="muted">Nobody in this save carries clothing or armour that could be read.</p>}
        {fromSave && party && party.length > 0 && (
          <p className="muted">
            Clothing and armour {party[who]?.name ?? 'this character'} has in that save.{' '}
            {party[who]?.wornKnown
              ? 'What is worn comes first; the rest is in the pack.'
              : 'Which of it is worn could not be read from this save.'}
          </p>
        )}
        <ul className="list picker-list">
          {usable.map((g) => (
            <li key={g.stat}>
              <button className="list-main with-icon" onClick={() => props.onPick(g, g.kind ?? kind)}>
                {g.icon ? <img loading="lazy" src={'/api/game/icon/' + g.icon} alt="" /> : <span className="race-badge">?</span>}
                <span>
                  <strong>
                    {props.done?.[g.stat] === 'fitted' && <span className="ok" title="Already fitted for this race">✓ </span>}
                    {g.name}
                  </strong>
                  <small>
                    {g.worn && <span className="ok">worn now · </span>}
                    {fromSave && kindLabel(g.kind) && kindLabel(g.kind) + ' · '}
                    {g.rarity === 'VeryRare' ? 'Very Rare' : g.rarity} · <code>{g.stat}</code>
                    {props.done?.[g.stat] === 'fitted' && <span className="ok"> · fitted for {props.raceName ?? 'this race'}</span>}
                    {props.done?.[g.stat] === 'added' && <span className="warn-text"> · in the mod, not fitted yet</span>}
                  </small>
                </span>
              </button>
            </li>
          ))}
        </ul>
        <div className="row end">
          <button className="btn" onClick={props.onClose}>
            Cancel
          </button>
        </div>
      </div>
    </div>
  )
}
/* ---------- Hair: who can pick it ---------- */

function HairRaces(props: { catalog: Catalog | null; project: ModProject; item: ModItem; onChange: (i: ModItem) => void }) {
  const { catalog, project, item } = props
  const chosen = item.hairRaces ?? []
  const toggle = (id: string) =>
    props.onChange({ ...item, hairRaces: chosen.includes(id) ? chosen.filter((r) => r !== id) : [...chosen, id] })
  // Races made in this mod are offered even before the mod is installed.
  const own = (project.races ?? []).map((r) => ({ id: r.id, name: r.displayName, note: 'this mod' }))
  const installed = (catalog?.playableRaces ?? [])
    .filter((r) => !own.some((o) => o.id === r.id))
    .map((r) => ({ id: r.id, name: r.name, note: r.custom ? 'modded' : '' }))

  return (
    <>
      <h2>Races that can pick this hair</h2>
      <p className="muted">
        The hairstyle is added to character creation for each race ticked here. It is listed under the item name above.
        Its colour comes from your textures; the character's hair colour setting does not change it.
      </p>
      {!catalog && <p className="muted">Reading races from the game files…</p>}
      <ul className="race-picks">
        {[...own, ...installed].map((r) => (
          <li key={r.id}>
            <label className={r.note ? 'race-pick custom' : 'race-pick'}>
              <input type="checkbox" checked={chosen.includes(r.id)} onChange={() => toggle(r.id)} />
              {r.name}
              {r.note && <span className="tag">{r.note}</span>}
            </label>
          </li>
        ))}
      </ul>
      {chosen.length === 0 && <p className="warn-text">No race is ticked, so nobody can pick this hair yet.</p>}
      <HairTemplatePicker {...props} />
    </>
  )
}

/** Choose a stock hairstyle of the ticked races to start from in Blender. */
function HairTemplatePicker(props: { project: ModProject; item: ModItem; onChange: (i: ModItem) => void }) {
  const { project, item } = props
  const [hairs, setHairs] = useState<StockHair[] | null>(null)
  const [error, setError] = useState<string | null>(null)
  const [q, setQ] = useState('')
  // A race made in this mod offers its base race's hairstyles.
  const raceIds = [...new Set((item.hairRaces ?? []).map((id) => (project.races ?? []).find((r) => r.id === id)?.baseRaceId ?? id))]
  const key = raceIds.join(',')

  useEffect(() => {
    if (raceIds.length === 0) {
      setHairs([])
      return
    }
    let cancelled = false
    setError(null)
    setHairs(null)
    api
      .stockHairs(raceIds)
      .then((r) => !cancelled && setHairs(r))
      .catch((e) => !cancelled && setError(e instanceof Error ? e.message : String(e)))
    return () => {
      cancelled = true
    }
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [key])

  const current = item.hairTemplate
  const shown = (hairs ?? []).filter(
    (h) => q.trim() === '' || (h.name + ' ' + h.usedBy.join(' ')).toLowerCase().includes(q.trim().toLowerCase()),
  )

  return (
    <>
      <h2>Template</h2>
      <p className="muted">
        Start from one of the game's hairstyles for the ticked races instead of an empty scene. Its mesh is loaded into
        Blender the first time you launch on a body that has nothing fitted yet, already attached to the head bone. The
        game's hair textures do not come with it.
      </p>
      <p>
        {current ? (
          <>
            Starting from <strong>{current.name}</strong>{' '}
            <button className="link" onClick={() => props.onChange({ ...item, hairTemplate: undefined })}>
              clear
            </button>
          </>
        ) : (
          <span className="muted">No template: Blender opens with just the body and head.</span>
        )}
      </p>
      {raceIds.length === 0 && <p className="muted">Tick a race above to see its hairstyles.</p>}
      {error && <p className="err">{error}</p>}
      {raceIds.length > 0 && !hairs && !error && <p className="muted">Reading hairstyles from the game files…</p>}
      {hairs && hairs.length > 0 && (
        <>
          <input value={q} onChange={(e) => setQ(e.target.value)} placeholder="Search hairstyles…" />
          <div className="table-wrap template-list">
            <table>
              <tbody>
                {shown.map((h) => (
                  <tr key={h.visualId} className={current?.visualId === h.visualId ? 'picked' : ''}>
                    <td>
                      <strong>{h.name}</strong>
                      <small>{h.usedBy.join(', ')}</small>
                    </td>
                    <td className="narrow">
                      <button
                        className="link"
                        disabled={current?.visualId === h.visualId}
                        onClick={() => props.onChange({ ...item, hairTemplate: { visualId: h.visualId, name: h.name } })}
                      >
                        {current?.visualId === h.visualId ? 'Selected' : 'Use'}
                      </button>
                    </td>
                  </tr>
                ))}
                {shown.length === 0 && (
                  <tr>
                    <td className="muted">No hairstyles match.</td>
                  </tr>
                )}
              </tbody>
            </table>
          </div>
        </>
      )}
      {hairs && hairs.length === 0 && raceIds.length > 0 && <p className="muted">These races have no stock hairstyles to start from.</p>}
    </>
  )
}

/* ---------- Item icon ---------- */

function IconSection(props: {
  project: ModProject
  item: ModItem
  onChange: (i: ModItem) => void
  onProject: (p: ModProject) => void
  captureIcon: () => string | null
}) {
  const { project, item } = props
  const [picking, setPicking] = useState(false)
  const { busy, error, run, setError } = useAsync()
  const fileRef = useRef<HTMLInputElement>(null)
  const src = "/api/projects/" + project.id + "/items/" + item.id + "/icon?v=" + item.iconVersion + item.iconMode + (item.stockIcon ?? "")

  const upload = async (dataUrl: string) => {
    const p = await run(() => api.uploadIcon(project.id, item.id, dataUrl))
    if (p) props.onProject(p)
  }

  const onFile = (file: File | undefined) => {
    if (!file) return
    const reader = new FileReader()
    reader.onload = () => upload(String(reader.result))
    reader.onerror = () => setError("That file could not be read.")
    reader.readAsDataURL(file)
  }

  const snapshot = () => {
    const dataUrl = props.captureIcon()
    if (!dataUrl) setError("There is no mesh in the preview to take a picture of yet. Send one back from Blender first.")
    else upload(dataUrl)
  }

  const label =
    item.iconMode === "custom"
      ? "Custom image"
      : item.iconMode === "stock"
        ? "Stock icon: " + item.stockIcon
        : "Default (the icon of the stock item this one is based on)"

  return (
    <>
      <h2>Icon</h2>
      <div className="icon-row">
        <img className="icon-current" src={src} alt="Current item icon" />
        <div>
          <p className="muted">{label}</p>
          <div className="row">
            <button className="btn" disabled={busy} onClick={() => setPicking(true)}>
              Choose stock icon…
            </button>
            <button className="btn" disabled={busy} onClick={() => fileRef.current?.click()}>
              Upload image…
            </button>
            <button className="btn" disabled={busy} onClick={snapshot} title="Renders the mesh shown in the preview on a transparent background">
              Use preview snapshot
            </button>
            {item.iconMode !== "default" && (
              <button className="link" disabled={busy} onClick={() => props.onChange({ ...item, iconMode: "default" })}>
                Reset to default
              </button>
            )}
          </div>
          <input
            ref={fileRef}
            type="file"
            accept="image/png,image/jpeg"
            hidden
            onChange={(e) => {
              onFile(e.target.files?.[0])
              e.target.value = ""
            }}
          />
        </div>
      </div>
      {error && <p className="err">{error}</p>}
      <p className="muted">
        A custom image works best square with a transparent background. It is used for the inventory, the tooltip and the
        controller UI.
      </p>
      {picking && (
        <StockIconPicker
          kind={item.kind}
          current={item.iconMode === "stock" ? item.stockIcon : undefined}
          onClose={() => setPicking(false)}
          onPick={(icon) => {
            setPicking(false)
            props.onChange({ ...item, iconMode: "stock", stockIcon: icon })
          }}
        />
      )}
    </>
  )
}

function StockIconPicker(props: { kind: ItemKind; current?: string; onClose: () => void; onPick: (icon: string) => void }) {
  const [kind, setKind] = useState<ItemKind>(props.kind)
  const [q, setQ] = useState("")
  const [icons, setIcons] = useState<StockIcon[] | null>(null)
  const [error, setError] = useState<string | null>(null)

  useEffect(() => {
    let cancelled = false
    setError(null)
    const t = setTimeout(() => {
      api
        .stockIcons(kind, q)
        .then((r) => !cancelled && setIcons(r))
        .catch((e) => !cancelled && setError(e instanceof Error ? e.message : String(e)))
    }, 250)
    return () => {
      cancelled = true
      clearTimeout(t)
    }
  }, [kind, q])

  return (
    <div className="modal-back" onClick={props.onClose}>
      <div className="modal wide" onClick={(e) => e.stopPropagation()}>
        <h1>Choose a stock icon</h1>
        <div className="row">
          <select value={kind} onChange={(e) => setKind(e.target.value as ItemKind)}>
            {KINDS.map((k) => (
              <option key={k.kind} value={k.kind}>
                {k.label}
              </option>
            ))}
          </select>
          <input className="grow" value={q} onChange={(e) => setQ(e.target.value)} placeholder="Search by item name…" autoFocus />
        </div>
        {error && <p className="err">{error}</p>}
        {!icons && !error && <p className="muted">Reading icons from the game files…</p>}
        {icons && icons.length === 0 && <p className="muted">No icons match.</p>}
        <div className="icon-grid">
          {icons?.map((i) => (
            <button
              key={i.icon}
              className={i.icon === props.current ? "icon-cell selected" : "icon-cell"}
              title={(i.name || i.icon) + " (" + i.icon + ")"}
              onClick={() => props.onPick(i.icon)}
            >
              <img loading="lazy" src={"/api/game/icon/" + i.icon} alt={i.name || i.icon} />
              <small>{i.name || i.icon}</small>
            </button>
          ))}
        </div>
        <div className="row end">
          <button className="btn" onClick={props.onClose}>
            Cancel
          </button>
        </div>
      </div>
    </div>
  )
}

/* ---------- Step 6: Blender ---------- */

/** Choose which body to work on. Bodies of the same shape (e.g. human and elf women) share one fitted mesh. */
function BodyPicker({
  item,
  catalog,
  project,
  onChange,
}: {
  item: ModItem
  catalog: Catalog | null
  project?: ModProject
  onChange: (i: ModItem) => void
}) {
  if (!catalog) return <p className="muted">Reading races from the game files…</p>
  const fitted = new Set(Object.keys(item.fits ?? {}))
  // Races made in this mod that have a body of their own can be fitted like any other body.
  const ownRaces = (project?.races ?? []).filter((r) => r.bodyItemId && hasFit(project?.items.find((i) => i.id === r.bodyItemId) ?? null))
  return (
    <label className="field">
      <span>Body</span>
      <select
        value={item.forRaceId ? 'race:' + item.forRaceId : (item.fitBody ?? '')}
        onChange={(e) => {
          const key = e.target.value
          if (key.startsWith('race:')) onChange({ ...item, forRaceId: key.slice(5) })
          else onChange({ ...item, forRaceId: undefined, fitBody: key, bodies: item.bodies.includes(key) ? item.bodies : [...item.bodies, key] })
        }}
      >
        <option value="" disabled>
          Choose a body…
        </option>
        {ownRaces.length > 0 && (
          <optgroup label="Races in this mod">
            {ownRaces.map((r) => (
              <option key={r.id} value={'race:' + r.id}>
                {r.displayName} – own body
                {fitted.has('RACE_' + r.internalName) ? ' ✓ fitted' : ''}
              </option>
            ))}
          </optgroup>
        )}
        {catalog.races.map((r) => (
          <optgroup key={r.id} label={r.name}>
            {r.bodies
              .filter((b) => b.available)
              .map((b) => (
                <option key={b.key} value={b.key}>
                  {r.name} – {b.bodyType}
                  {b.assetPrefix && fitted.has(b.assetPrefix) ? ' ✓ fitted' : ''}
                </option>
              ))}
          </optgroup>
        ))}
      </select>
    </label>
  )
}

function StepBlender(props: {
  project: ModProject
  item: ModItem
  status: Status | null
  catalog: Catalog | null
  onChange: (i: ModItem) => void
  onRace?: (r: ModRace) => void
  initialBodyMode?: 'stock' | 'own'
}) {
  const { project, item, status, catalog } = props
  const { busy, error, run } = useAsync()
  const [launched, setLaunched] = useState(false)
  // A race's body: start from its base race's own body, or from a model of the user's.
  const bodyRace = item.kind === 'body' ? (project.races ?? []).find((r) => r.id === item.raceId) : undefined
  const baseBodies = ((catalog?.playableRaces ?? []).find((r) => r.id === bodyRace?.baseRaceId)?.bodies ?? [])
    .filter((b) => b.available && !!b.equipmentRace)
    .map((b) => ({ key: b.equipmentRace as string, bodyType: b.bodyType }))
    .filter((b, i, all) => all.findIndex((x) => x.key === b.key) === i)
  const [bodyMode, setBodyMode] = useState<'stock' | 'own'>(props.initialBodyMode ?? (hasFit(item) ? 'own' : 'stock'))
  const stockBody = baseBodies.find((b) => b.key === bodyRace?.startBody)?.key ?? baseBodies[0]?.key ?? ''
  const fit = catalog?.races.flatMap((r) => r.bodies).find((b) => b.key === item.fitBody)
  const isFitted = !!fit?.assetPrefix && !!item.fits?.[fit.assetPrefix]
  // Most recently fitted first: that is the one Blender starts from.
  const fittedLabels = Object.values(item.fits ?? {})
    .sort((a, b) => (b.receivedAt ?? '').localeCompare(a.receivedAt ?? ''))
    .map((f) => f.bodyLabel ?? 'another body')

  const [useReference, setUseReference] = useState(false)
  const [referenceBody, setReferenceBody] = useState('')
  // Outfits already fitted to this race: one of them can come into Blender with the body, to look at.
  const fittedOutfits = bodyRace
    ? project.items.filter((i) => i.kind !== 'body' && !!i.fits?.['RACE_' + bodyRace.internalName])
    : []
  const [bringOutfit, setBringOutfit] = useState(false)
  const [outfitId, setOutfitId] = useState('')
  const wornOutfit = bringOutfit ? (fittedOutfits.find((i) => i.id === outfitId) ?? fittedOutfits[0]) : undefined
  const launch = async (restart?: boolean) => {
    const stock = item.kind === 'body' && bodyMode === 'stock' && !!stockBody
    const reference = stock ? stockBody : item.kind === 'body' && useReference && referenceBody ? referenceBody : undefined
    const r = await run(() =>
      api.launchBlender(project.id, item.id, reference, restart === true, stock, item.kind === 'body' ? wornOutfit?.id : undefined),
    )
    if (r) setLaunched(true)
  }

  if (item.kind === 'body') {
    return (
      <>
        <p className="lead">
          Give {bodyRace?.displayName ?? 'this race'} its body. Start from {bodyRace?.baseRaceName ?? 'the base race'}'s
          own body, or bring a model of your own.
        </p>
        {hasFit(item) && (
          <p className="muted">
            A body on the {item.mesh.bodyLabel ?? 'chosen'} skeleton is already here. With “my own model”, Blender
            reopens that work.
          </p>
        )}
        <label className="check">
          <input type="radio" name="body-start" checked={bodyMode === 'stock'} onChange={() => setBodyMode('stock')} />
          <span>
            <strong>Import {bodyRace?.baseRaceName ?? 'the base race'}'s body into Blender</strong> — the game's model
            (body, head, its default hair{bodyRace?.allowPrivateParts ? ', private part' : ''}) as editable meshes to
            reshape and repaint
          </span>
        </label>
        <label className="check">
          <input type="radio" name="body-start" checked={bodyMode === 'own'} onChange={() => setBodyMode('own')} />
          <span>
            <strong>Use my own body</strong> — a humanoid model I already have (VRChat / Unity avatar, VRM, FBX…),
            converted onto the game's skeleton
          </span>
        </label>
        {bodyMode === 'stock' && (
          <>
            <label className="field">
              <span>Which body</span>
              <select
                value={stockBody}
                onChange={(e) => bodyRace && props.onRace?.({ ...bodyRace, startBody: e.target.value })}
              >
                {baseBodies.map((b) => (
                  <option key={b.key} value={b.key}>
                    {bodyRace?.baseRaceName} – {b.bodyType}
                  </option>
                ))}
              </select>
            </label>
            <p className="muted">
              The body picked here is the one shown on the right. It opens already on the game's skeleton, so there is
              nothing to convert: reshape it and press “Send back to Mod Maker”.
              {hasFit(item) ? ' Work done on this body before is set aside and a fresh copy of the game\'s body opens.' : ''}
            </p>
          </>
        )}
        {bodyMode === 'own' && (
          <label className="check">
            <input type="checkbox" checked={useReference} onChange={(e) => setUseReference(e.target.checked)} />
            <span>Load one of the game's bodies to shape and pose my model against</span>
          </label>
        )}
        {bodyMode === 'own' && useReference && (
          <>
            <label className="field">
              <span>Base body</span>
              <select value={referenceBody} onChange={(e) => setReferenceBody(e.target.value)}>
                <option value="" disabled>
                  Choose a body…
                </option>
                {(catalog?.races ?? []).map((r) => (
                  <optgroup key={r.id} label={r.name}>
                    {r.bodies
                      .filter((b) => b.available)
                      .map((b) => (
                        <option key={b.key} value={b.key}>
                          {r.name} – {b.bodyType}
                        </option>
                      ))}
                  </optgroup>
                ))}
              </select>
            </label>
            <p className="muted">
              Blender opens with that body, its head and skeleton. Your imported model is placed over it at the same
              height, so you can match the pose and proportions by hand before converting. It is also used as the base
              for the conversion. Only applies to a new Blender file.
            </p>
          </>
        )}
        {fittedOutfits.length > 0 && (
          <>
            <label className="check">
              <input type="checkbox" checked={bringOutfit} onChange={(e) => setBringOutfit(e.target.checked)} />
              <span>
                <strong>Bring an outfit along</strong> — one already fitted to {bodyRace?.displayName ?? 'this race'},
                worn on the body in Blender so weapons can be placed clear of it
              </span>
            </label>
            {bringOutfit && (
              <>
                <label className="field">
                  <span>Outfit</span>
                  <select value={wornOutfit?.id ?? ''} onChange={(e) => setOutfitId(e.target.value)}>
                    {fittedOutfits.map((i) => (
                      <option key={i.id} value={i.id}>
                        {i.displayName}
                      </option>
                    ))}
                  </select>
                </label>
                <p className="muted">
                  It is only there to look at: it cannot be picked in Blender and is not sent back with the body.
                  Launch again with another outfit (or with this unticked) to change or remove it.
                </p>
              </>
            )}
          </>
        )}
        <dl className="facts">
          <dt>Blender</dt>
          <dd>{status?.blenderOk ? <code>{status.blenderPath}</code> : <span className="err">Not found — set it in Settings</span>}</dd>
        </dl>
        <div className="row">
          <button
            className="btn primary big"
            disabled={
              busy || !status?.blenderOk || (bodyMode === 'stock' ? !stockBody : useReference && !referenceBody)
            }
            onClick={() => launch()}
          >
            {busy ? 'Starting…' : 'Launch Blender'}
          </button>
        </div>
        {error && <p className="err">{error}</p>}
        {launched && <p className="ok">Blender is starting. This page moves to the preview as soon as the body comes back.</p>}
        <h2>In Blender</h2>
        <ol className="steps">
          <li>
            Open the sidebar (<kbd>N</kbd>) → <strong>BG3 Mod Maker</strong> tab → <strong>Import Avatar</strong>. Pick the
            model's FBX (in a Unity project it is under Assets), an OBJ, a VRM or a glTF file.
          </li>
          <li>
            Press <strong>Convert to BG3 Body</strong>. The bones are matched to the BG3 skeleton by name, a stock body
            is chosen as the base (or pick one under “Base”), and the limbs are turned into its rest pose. With “Keep my
            proportions” on, your model keeps its own limb lengths and the race gets a skeleton of its own that the
            stock animations drive; off, the model is stretched onto the stock skeleton. Bones BG3 has no match for —
            hair, ears, tails, skirts — are merged into their parent.
          </li>
          <li>
            An OBJ file has no skeleton: Convert sizes it to the closest base body and copies that body's weights onto
            it. This only works well if the model stands in the same A-pose, so compare with “Show Base Body”, reshape
            if needed and press “Transfer Weights From Body” again. A rigged FBX gives a much better result.
          </li>
          <li>Connect any textures that did not come with the file, then run the checks and use the offered fixes.</li>
          <li>Press “Send back to Mod Maker”.</li>
        </ol>
        <p className="muted">
          The chosen base decides the animations: in the preview and in game the race moves like that body, and wears
          armour made for it.
        </p>
      </>
    )
  }

  if (item.forRaceId) {
    const race = (project.races ?? []).find((r) => r.id === item.forRaceId)
    return (
      <>
        <p className="lead">
          Fit {item.stockItem ? `the in-game item “${item.stockItem.name}”` : 'the item'} on {race?.displayName ?? 'the race'}'s
          own body in Blender, then press “Send back to Mod Maker” in the add-on panel.
        </p>
        {!item.stockItem && <BodyPicker item={item} catalog={catalog} project={project} onChange={props.onChange} />}
        {item.stockItem && race && <SeedBodyPicker item={item} race={race} onChange={props.onChange} />}
        <p className="muted">
          {race && item.fits?.['RACE_' + race.internalName]
            ? item.stockItem
              ? 'A mesh is already fitted. “Launch Blender” reopens that work; “Start again from this version” loads the version chosen above instead (your fitted mesh stays until you send a new one).'
              : 'A mesh is already fitted. Blender reopens that work.'
            : item.stockItem
              ? `Blender opens with ${race?.displayName ?? 'the race'}'s body and the game's own mesh of the item, already moved onto its skeleton as a starting point.`
              : `Blender opens with ${race?.displayName ?? 'the race'}'s body, ready for your clothing.`}
        </p>
        <dl className="facts">
          <dt>Blender</dt>
          <dd>{status?.blenderOk ? <code>{status.blenderPath}</code> : <span className="err">Not found — set it in Settings</span>}</dd>
        </dl>
        <div className="row">
          <button className="btn primary big" disabled={busy || !status?.blenderOk || !race} onClick={() => launch()}>
            {busy ? 'Preparing…' : 'Launch Blender'}
          </button>
          {item.stockItem && race && item.fits?.['RACE_' + race.internalName] && (
            <button className="btn" disabled={busy || !status?.blenderOk} onClick={() => launch(true)}>
              Start again from this version
            </button>
          )}
        </div>
        {error && <p className="err">{error}</p>}
        {launched && <p className="ok">Blender is starting. This page moves to the preview as soon as the mesh comes back.</p>}
        <h2>In Blender</h2>
        <ol className="steps">
          <li>The race's body and skeleton are loaded as the reference{item.stockItem ? ', with the in-game mesh on top' : ''}.</li>
          <li>
            Reshape the mesh to the body (sculpt, proportional editing). Keep its mesh names so the game's own
            materials stay on it.
          </li>
          <li>
            Open the sidebar (<kbd>N</kbd>) → <strong>BG3 Mod Maker</strong> tab, run the checks and use the offered
            fixes.
          </li>
          <li>Press “Send back to Mod Maker”.</li>
        </ol>
      </>
    )
  }

  return (
    <>
      <p className="lead">
        Send the base body to Blender with the mod maker add-on loaded, fit your mesh to it, then press “Send back to
        Mod Maker” in the add-on panel.
      </p>
      <BodyPicker item={item} catalog={catalog} project={project} onChange={props.onChange} />
      {fit && (
        <p className="muted">
          {isFitted
            ? `A mesh is already fitted to this body shape. Blender reopens that work.`
            : fittedLabels.length > 0
              ? `Nothing is fitted to this body shape yet. Blender opens with this body and the clothing you fitted to ${fittedLabels[0]}, ready to reshape.`
              : `Nothing is fitted yet. Blender opens with this body, ready for your clothing.`}
        </p>
      )}
      <dl className="facts">
        <dt>Blender</dt>
        <dd>{status?.blenderOk ? <code>{status.blenderPath}</code> : <span className="err">Not found — set it in Settings</span>}</dd>
      </dl>
      <div className="row">
        <button className="btn primary big" disabled={busy || !fit || !status?.blenderOk} onClick={() => launch()}>
          {busy ? 'Preparing body…' : 'Launch Blender'}
        </button>
      </div>
      {error && <p className="err">{error}</p>}
      {launched && (
        <p className="ok">Blender is starting. This page moves to the preview as soon as the mesh comes back.</p>
      )}
      <h2>In Blender</h2>
      <ol className="steps">
        <li>The base body, a stock head and the skeleton are already loaded. Import or model your clothing around them.</li>
        <li>
          Open the sidebar (<kbd>N</kbd>) → <strong>BG3 Mod Maker</strong> tab.
        </li>
        <li>
          Use “Bind to body skeleton” to parent your mesh to the armature, and “Transfer weights” for a first pass. For
          helmets and hats use “Weight everything to head” instead.
        </li>
        <li>Run the checks. Each failed check explains what to fix and offers a one-click fix where possible.</li>
        <li>Press “Send back to Mod Maker”.</li>
      </ol>
    </>
  )
}

/** Which race's version of an in-game item to start the fit from. */
function SeedBodyPicker(props: { item: ModItem; race: ModRace; onChange: (i: ModItem) => void }) {
  const { item, race } = props
  const [bodies, setBodies] = useState<{ key: string; label: string }[] | null>(null)
  const template = item.stockItem?.templateId
  useEffect(() => {
    if (!template) return
    let cancelled = false
    api
      .itemBodies(template)
      .then((b) => !cancelled && setBodies(b))
      .catch(() => !cancelled && setBodies([]))
    return () => {
      cancelled = true
    }
  }, [template])
  return (
    <label className="field">
      <span>Start from the version made for</span>
      <select value={item.seedBody ?? ''} onChange={(e) => props.onChange({ ...item, seedBody: e.target.value || undefined })}>
        <option value="">{race.displayName}'s base body (default)</option>
        {(bodies ?? []).map((b) => (
          <option key={b.key} value={b.key}>
            {b.label}
          </option>
        ))}
      </select>
      <small className="muted">
        The game has a separate mesh of this item for each body. The default is moved onto {race.displayName}'s
        skeleton for you. Another version (a human's, say) opens at its own size on a copy of that body's armature
        — scale and pose that “Fitting armature” onto {race.displayName} by hand; sending it back puts it on{' '}
        {race.displayName}'s armature.
      </small>
    </label>
  )
}

/* ---------- Step 7: Preview ---------- */

function StepPreview(props: {
  project: ModProject
  onProject: (p: ModProject) => void
  item: ModItem
  preview: PreviewInfo | null
  catalog: Catalog | null
  onChange: (i: ModItem) => void
  onRefresh: () => void
  /** The same item, three pages: what it looks like, how its swaying parts move, and its face settings. */
  part?: 'preview' | 'face' | 'physics'
}) {
  const { item, preview, onRefresh } = props
  const part = props.part ?? 'preview'
  const has = !!item.mesh.glbPath
  const { busy, error, run } = useAsync()
  const reconvert = async () => {
    const p = await run(() => api.reconvert(props.project.id, item.id))
    if (p) props.onProject(p)
  }
  return (
    <>
      {part === 'preview' && (
        <>
      {item.kind === 'prop' ? (
        <p className="lead">
          Your model for “{item.displayName}”, as sent from Blender. It is held and carried the way{' '}
          {item.mesh.bodyLabel ?? 'the game item it copies'} is.
        </p>
      ) : item.kind === 'body' ? (
        <p className="lead">
          The race's own body on the {item.mesh.bodyLabel ?? 'chosen'} skeleton, playing that body's idle animation.
        </p>
      ) : item.forRaceId ? (
        <>
          <p className="lead">The item on the race it is fitted for, playing that race's idle animation.</p>
          {!item.stockItem && <BodyPicker item={item} catalog={props.catalog} project={props.project} onChange={props.onChange} />}
        </>
      ) : (
        <>
          <p className="lead">What each body wears, playing an idle animation. Pick a body to check it.</p>
          <BodyPicker item={item} catalog={props.catalog} project={props.project} onChange={props.onChange} />
        </>
      )}
      {!has && !hasFit(item) && <p className="muted">No mesh has come back from Blender yet.</p>}
      {has && (
        <>
          <p className="muted">
            Received {item.mesh.receivedAt ? new Date(item.mesh.receivedAt).toLocaleString() : ''} ·{' '}
            {item.mesh.meshNames.length} mesh{item.mesh.meshNames.length === 1 ? '' : 'es'}
          </p>
          <ul className="checks">
            {item.mesh.validation.map((v) => (
              <li key={v.check} className={v.status}>
                <span className="check-icon">{v.status === 'ok' ? '✓' : v.status === 'warning' ? '!' : '✕'}</span>
                <span>
                  {v.label}
                  {v.message && <small>{v.message}</small>}
                </span>
              </li>
            ))}
          </ul>
        </>
      )}
      {preview?.message && <p className="muted">{preview.message}</p>}
        </>
      )}
      {part === 'face' && item.kind === 'body' && (
        <>
          <p className="lead">
            How the face behaves in game. With the head on the game's face rig, the game's expressions and eye
            movement reach the face; everything below takes effect as soon as it is changed, without Blender.
          </p>
          <label className="check">
            <input
              type="checkbox"
              checked={!!item.faceRigHead}
              onChange={(e) => props.onChange({ ...item, faceRigHead: e.target.checked })}
            />
            <span>Head on the game's face rig (expressions, eye movement)</span>
          </label>
          {item.faceRigHead && (
            <label className="field">
              <span>Eye movement</span>
              <select
                value={String(item.eyeMovement ?? 100)}
                onChange={(e) => props.onChange({ ...item, eyeMovement: Number(e.target.value) })}
              >
                {[100, 75, 50, 35, 25, 15, 0].map((v) => (
                  <option key={v} value={v}>
                    {v === 100 ? 'Full (as the game moves them)' : v === 0 ? 'None (eyes stay still)' : `${v}%`}
                  </option>
                ))}
              </select>
              <span className="muted">
                How far the eyes follow the game's eye bones. Lower it when the eyes turn into the head.
              </span>
            </label>
          )}
          {item.faceRigHead && (
            <>
              <label className="check">
                <input
                  type="checkbox"
                  checked={!!item.eyelidBones}
                  onChange={(e) => props.onChange({ ...item, eyelidBones: e.target.checked })}
                />
                <span>Close the eyes when the game closes them (asleep)</span>
              </label>
              <label className="check">
                <input
                  type="checkbox"
                  checked={!!item.evenExpressions}
                  onChange={(e) => props.onChange({ ...item, evenExpressions: e.target.checked })}
                />
                <span>Even out left and right in expressions</span>
              </label>
              <p className="muted">
                The game's face poses are lopsided on purpose (its resting faces squint one eye). Evened out, each
                side shows half of what the game asks of either.
              </p>
              {(
                [
                  ['eyeExpression', 'Eye expressions (squint)'],
                  ['browExpression', 'Brow expressions'],
                  ['mouthExpression', 'Mouth expressions'],
                ] as const
              ).map(([key, label]) => (
                <label className="field" key={key}>
                  <span>{label}</span>
                  <select
                    value={String(item[key] ?? 100)}
                    onChange={(e) => props.onChange({ ...item, [key]: Number(e.target.value) })}
                  >
                    {[150, 125, 100, 75, 50, 35, 25, 0].map((v) => (
                      <option key={v} value={v}>
                        {v === 100 ? '100% (as converted)' : v === 0 ? 'Off' : `${v}%`}
                      </option>
                    ))}
                  </select>
                </label>
              ))}
            </>
          )}
        </>
      )}
      {part === 'face' && item.kind !== 'body' && <p className="muted">Only a race's own body has face settings.</p>}
      {part === 'physics' && (
        <>
          <p className="lead">
            Parts that move on their own in game. They are made in Blender (Physics tab: Add Swaying Part, or a
            physics mesh by hand) and arrive here with Send.
          </p>
        </>
      )}
      {part === 'physics' && (() => {
        // Parts that move on their own: one block of settings per physics mesh the model was sent with.
        const names = Array.from(
          new Set(Object.values(item.fits ?? {}).flatMap((f) => f.meshNames ?? [])),
        ).filter((n) => n.replace(/^[_ ]+/, '').toLowerCase().startsWith('physics'))
        if (names.length === 0) return <p className="muted">This item has no swaying parts yet.</p>
        const set = (name: string, change: Partial<PhysicsSetting>) =>
          props.onChange({ ...item, physics: { ...(item.physics ?? {}), [name]: { ...(item.physics?.[name] ?? {}), ...change } } })
        const choice = (
          name: string,
          key: 'pullBack' | 'settle' | 'stiffness' | 'bend',
          label: string,
          standard: number,
          options: [number, string][],
        ) => (
          <label className="field" key={key}>
            <span>{label}</span>
            <select
              value={String(item.physics?.[name]?.[key] ?? standard)}
              onChange={(e) => set(name, { [key]: Number(e.target.value) })}
            >
              {options.map(([v, text]) => (
                <option key={v} value={v}>
                  {text}
                </option>
              ))}
            </select>
          </label>
        )
        return (
          <>
            <h2>Physics</h2>
            <p className="muted">
              Parts that sway in game. Each physics mesh moves the part it was made from; these settings say how.
            </p>
            {names.map((name) => (
              <div className="card" key={name}>
                <strong>{name.replace(/^[_ ]*physics[_ ]*/i, '') || name}</strong>
                {choice(name, 'pullBack', 'Sway', 250, [
                  [600, 'Barely moves'],
                  [400, 'A little'],
                  [250, 'Normal (as the game’s clothes)'],
                  [120, 'Loose'],
                  [50, 'Very loose'],
                  [10, 'Hangs free'],
                ])}
                {choice(name, 'settle', 'Settles', 50, [
                  [150, 'Quickly'],
                  [50, 'Normal'],
                  [20, 'Slowly'],
                  [5, 'Keeps swinging'],
                ])}
                {choice(name, 'stiffness', 'Stiffness', 100, [
                  [150, 'Stiff'],
                  [100, 'Normal'],
                  [60, 'Soft'],
                  [30, 'Very soft'],
                ])}
                {choice(name, 'bend', 'Keeps its shape', 100, [
                  [100, 'Fully (as the game’s clothes)'],
                  [60, 'Mostly'],
                  [30, 'Bends easily'],
                  [5, 'Floppy'],
                ])}
                <label className="check">
                  <input
                    type="checkbox"
                    checked={item.physics?.[name]?.wind ?? true}
                    onChange={(e) => set(name, { wind: e.target.checked })}
                  />
                  <span>Moved by the wind</span>
                </label>
              </div>
            ))}
          </>
        )
      })()}
      {part === 'physics' && item.kind === 'body' && preview?.swing && (() => {
        // The private part on the game's spring bones: how it swings, in percent of the game's own.
        const swing = item.privateSwing ?? {}
        const setSwing = (change: Partial<SwingSetting>) => {
          props.onChange({ ...item, privateSwing: { ...swing, ...change } })
          // the viewer takes the settings from the preview: fetch it again once the change is saved
          window.setTimeout(onRefresh, 600)
        }
        const pick = (key: keyof SwingSetting, label: string, options: [number, string][]) => (
          <label className="field" key={key}>
            <span>{label}</span>
            <select value={String(swing[key] ?? 100)} onChange={(e) => setSwing({ [key]: Number(e.target.value) })}>
              {options.map(([v, text]) => (
                <option key={v} value={v}>
                  {text}
                </option>
              ))}
            </select>
          </label>
        )
        return (
          <>
            <h2>
              Private part swing <Experimental />
            </h2>
            <p className="muted">
              The game swings this piece on spring bones. This sets how much of the piece follows them; the rest
              follows the hips. It takes effect at the next build, without Blender. Turn on “Private parts” above the
              preview and press “Shake” to see it; the game's own physics decides the real movement. (Range, stiffness
              and settling are switched off for now: the game crashed with a changed spring file.)
            </p>
            <div className="card">
              {pick('amount', 'How much of it swings', [
                [100, 'All of it (as weighted in Blender)'],
                [75, 'Three quarters'],
                [50, 'Half'],
                [35, 'A third'],
                [20, 'A fifth'],
                [10, 'A tenth'],
              ])}
              {((swing.range ?? 100) !== 100 || (swing.stiffness ?? 100) !== 100 || (swing.damping ?? 100) !== 100) && (
                <>
                  <p className="err">
                    This body still has a range, stiffness or settling setting from before. Those made the mod ship a
                    changed copy of the game's spring file, and the game crashed with it (19 November). Switch them
                    off, then build again.
                  </p>
                  <button className="btn" onClick={() => setSwing({ range: 100, stiffness: 100, damping: 100 })}>
                    Switch them off
                  </button>
                </>
              )}
            </div>
          </>
        )
      })()}
      {part === 'physics' && item.kind === 'body' && (
        <>
          <h2>Older experiment</h2>
          <p className="muted">
            Hanging the hair on a stock hairstyle's physics rig was tried in game and pulled the hair out of shape.
            After changing it, press “Re-convert meshes”.
          </p>
          <label className="check">
            <input
              type="checkbox"
              checked={!!item.hairPhysics}
              onChange={(e) => props.onChange({ ...item, hairPhysics: e.target.checked })}
            />
            <span>Hair on a stock physics rig</span>
          </label>
        </>
      )}
      <div className="row">
        <button className="btn" onClick={onRefresh}>
          Refresh preview
        </button>
        {hasFit(item) && item.kind !== 'prop' && (
          <button
            className="btn"
            disabled={busy}
            onClick={reconvert}
            title="Converts the files Blender last sent again, without reopening Blender"
          >
            {busy ? "Converting…" : "Re-convert meshes"}
          </button>
        )}
      </div>
      {error && <p className="err">{error}</p>}
      <div>
      </div>
    </>
  )
}

/* ---------- A weapon, shield or instrument model: step 6 ---------- */

function StepPropBlender(props: { project: ModProject; item: ModItem; status: Status | null }) {
  const { project, item } = props
  const { busy, error, run } = useAsync()
  const [opened, setOpened] = useState(false)
  const gear = (project.gear ?? []).find((g) => g.modelItemId === item.id)
  const open = async () => {
    const r = await run(() => api.launchBlender(project.id, item.id))
    if (r) setOpened(true)
  }
  return (
    <>
      <p className="lead">
        A model of your own for “{gear?.displayName ?? item.displayName}”. Blender opens with{' '}
        {gear?.baseName ? '“' + gear.baseName + '”' : 'the game item it copies'} shown as a wireframe guide.
      </p>
      <ol className="muted">
        <li>In Blender's side panel (press N, tab “BG3 Mod Maker”), press Import a Model, or model it there.</li>
        <li>Move, turn and scale your model until it lies over the wireframe: where the guide's grip is, the hand holds yours.</li>
        <li>Press Send Back to Mod Maker. The preview here updates by itself.</li>
      </ol>
      <div className="row">
        <button className="btn primary" disabled={busy || !props.status?.blenderOk} onClick={open}>
          {busy ? 'Opening…' : hasFit(item) ? 'Open in Blender again' : 'Open in Blender'}
        </button>
        {opened && <span className="ok">Blender is starting</span>}
      </div>
      {!props.status?.blenderOk && <p className="warn-text">Blender was not found. Set its location in Settings.</p>}
      {error && <p className="err">{error}</p>}
      <p className="muted">
        {hasFit(item)
          ? 'A model has been received (' + (item.mesh.receivedAt ? new Date(item.mesh.receivedAt).toLocaleString() : '') + '). Steps 11 and 12 set its textures and materials, and step 15 shows it.'
          : 'No model has come back yet. Until one does, the item looks like the game item.'}
      </p>
      <p className="muted">
        The model is one rigid piece: a bow made this way does not bend when drawn. Name, powers, damage and where to
        find the item are set under “Choose What to Make” → Items.
      </p>
    </>
  )
}

/* ---------- Materials ---------- */

const hex = (c: number[]) =>
  '#' + c.map((v) => Math.round(Math.min(1, Math.max(0, Math.pow(v, 1 / 2.2))) * 255).toString(16).padStart(2, '0')).join('')
const fromHex = (h: string) => [1, 3, 5].map((i) => Math.pow(parseInt(h.slice(i, i + 2), 16) / 255, 2.2))

/** Steps 9 and 10: what each Blender material's textures become, and how the material is drawn. */
function StepSurfaces(props: {
  item: ModItem
  preview: PreviewInfo | null
  part: 'textures' | 'materials'
  onChange: (i: ModItem) => void
  onRefresh: () => void
}) {
  const textures = props.preview?.outfitTextures ?? []
  return (
    <>
      <p className="lead">
        {props.part === 'textures'
          ? 'Which of each material\u2019s textures are used, and how they are written for the game.'
          : 'How each material is drawn in game: shading, transparency, glow and the flat anime look.'}
      </p>
      {textures.length === 0 && (
        <p className="muted">
          Nothing to set yet: send the model from Blender first (step 8).{' '}
          <button className="link" onClick={props.onRefresh}>
            Look again
          </button>
        </p>
      )}
      <MaterialsSection item={props.item} textures={textures} part={props.part} onChange={props.onChange} />
    </>
  )
}

function MaterialsSection(props: {
  item: ModItem
  textures: PreviewTexture[]
  part: 'textures' | 'materials'
  onChange: (i: ModItem) => void
}) {
  const { item, textures } = props
  const tex = props.part === 'textures'
  const mat = props.part === 'materials'
  // One card per Blender material, even when several meshes share it.
  const materials = textures.filter((t, i) => textures.findIndex((x) => x.name === t.name) === i)
  if (materials.length === 0) return null

  const set = (name: string, base: MaterialOptions, patch: Partial<MaterialOptions>) =>
    props.onChange({ ...item, materialOptions: { ...item.materialOptions, [name]: { ...base, ...patch } } })
  const reset = (name: string) => {
    const rest = { ...item.materialOptions }
    delete rest[name]
    props.onChange({ ...item, materialOptions: rest })
  }

  return (
    <>
      <p className="muted">
        One card per Blender material. Changes show in the preview straight away (use the Daylight view) and apply to
        every body the item is fitted to.
      </p>
      {materials.map((m) => {
        // The item's own copy is updated the moment a control changes; the preview's copy only after
        // the server round trip. Editing from the former keeps quick successive changes from clobbering
        // each other.
        const o = item.materialOptions[m.name] ?? m.options
        const up = (patch: Partial<MaterialOptions>) => set(m.name, o, patch)
        const custom = !!item.materialOptions[m.name]
        const has = (url?: string) => !!url
        return (
          <details key={m.name} className="material" open={materials.length === 1}>
            <summary>
              <strong>{m.name}</strong>
              <small>
                {[has(m.baseColorUrl) && 'colour', has(m.normalUrl) && 'normal', has(m.metalRoughUrl) && 'rough/metal', has(m.occlusionUrl) && 'AO', has(m.emissiveUrl) && 'glow']
                  .filter(Boolean)
                  .join(' · ') || 'no textures'}
                {custom ? ' · customised' : ''}
              </small>
            </summary>

            {tex && (
              <>
            <h3>Base colour</h3>
            <label className="check">
              <input type="checkbox" checked={o.useBaseColorTexture} disabled={!has(m.baseColorUrl)} onChange={(e) => up({ useBaseColorTexture: e.target.checked })} />
              Use the colour texture{!has(m.baseColorUrl) && ' (none in Blender)'}
            </label>
            <label className="inline">
              Tint
              <input type="color" value={hex(o.tint)} onChange={(e) => up({ tint: fromHex(e.target.value) })} />
              <button className="link" onClick={() => up({ tint: [1, 1, 1] })}>
                none
              </button>
            </label>
              </>
            )}

            {mat && (
              <>
            <h3>Shading</h3>
            <Slider label="Soft shading" value={o.softShading ?? 0} min={0} max={1} onChange={(v) => up({ softShading: v })} />
            <p className="muted">
              Evens out how the light falls across the part, so a low-polygon face or body shows no facets or creases.
              Applied when the mod is built; the preview here does not show it.
            </p>
              </>
            )}
            {tex && (
              <>
            <h3>Surface maps</h3>
            <label className="check">
              <input type="checkbox" checked={o.useNormalMap} disabled={!has(m.normalUrl)} onChange={(e) => up({ useNormalMap: e.target.checked })} />
              Use the normal map{!has(m.normalUrl) && ' (none in Blender)'}
            </label>
            <Slider label="Normal strength" value={o.normalStrength} min={0} max={2} disabled={!has(m.normalUrl) || !o.useNormalMap} onChange={(v) => up({ normalStrength: v })} />
            <label className="check">
              <input type="checkbox" checked={o.invertNormalGreen} disabled={!has(m.normalUrl) || !o.useNormalMap} onChange={(e) => up({ invertNormalGreen: e.target.checked })} />
              Normal map is DirectX style (flip green)
            </label>
            <label className="check">
              <input
                type="checkbox"
                checked={!!o.autoNormal}
                disabled={!has(m.baseColorUrl) || (has(m.normalUrl) && o.useNormalMap)}
                onChange={(e) => up({ autoNormal: e.target.checked })}
              />
              Make a normal map from the colour texture
              {has(m.normalUrl) && o.useNormalMap ? ' (its own normal map is in use)' : !has(m.baseColorUrl) ? ' (no colour texture)' : ''}
            </label>
            <Slider
              label="Relief depth"
              value={o.autoNormalStrength ?? 1}
              min={0}
              max={3}
              disabled={!o.autoNormal || !has(m.baseColorUrl) || (has(m.normalUrl) && o.useNormalMap)}
              onChange={(v) => up({ autoNormalStrength: v })}
            />
            <label className="check">
              <input type="checkbox" checked={o.useRoughnessTexture} disabled={!has(m.metalRoughUrl)} onChange={(e) => up({ useRoughnessTexture: e.target.checked })} />
              Use the roughness texture{!has(m.metalRoughUrl) && ' (none in Blender)'}
            </label>
            <Slider label="Roughness (0 = wet shine, 1 = matt)" value={o.roughness ?? m.roughness} min={0} max={1} onChange={(v) => up({ roughness: v })} />
            <label className="check">
              <input type="checkbox" checked={o.useMetallicTexture} disabled={!has(m.metalRoughUrl)} onChange={(e) => up({ useMetallicTexture: e.target.checked })} />
              Use the metallic texture{!has(m.metalRoughUrl) && ' (none in Blender)'}
            </label>
            <Slider label="Metallic" value={o.metallic ?? m.metallic} min={0} max={1} onChange={(v) => up({ metallic: v })} />
            <label className="check">
              <input type="checkbox" checked={o.useOcclusion} disabled={!has(m.occlusionUrl)} onChange={(e) => up({ useOcclusion: e.target.checked })} />
              Use ambient occlusion{!has(m.occlusionUrl) && ' (none in Blender)'}
            </label>
              </>
            )}

            {mat && (
              <>
            <h3>Rendering</h3>
            <label className="inline">
              Transparency
              <select value={o.transparency} disabled={o.glow} onChange={(e) => up({ transparency: e.target.value as MaterialOptions['transparency'] })}>
                <option value="opaque">Opaque</option>
                <option value="cutout">Cutout (holes from the texture's alpha)</option>
              </select>
            </label>
            <label className="check">
              <input type="checkbox" checked={o.doubleSided} disabled={o.glow} onChange={(e) => up({ doubleSided: e.target.checked })} />
              Two-sided (show back faces)
            </label>
            {props.item.kind !== 'body' && props.item.kind !== 'hair' && props.item.kind !== 'prop' && (
              <>
                <label className="field">
                  <span>Dyes</span>
                  <select value={o.dye ?? ''} disabled={(o.flat ?? 0) > 0.001 && !o.glow} onChange={(e) => up({ dye: e.target.value })}>
                    <option value="">Not dyeable: keeps its own colours</option>
                    {['Cloth', 'Leather', 'Metal'].map((material) => (
                      <optgroup key={material} label={material}>
                        {[['Primary', 'main'], ['Secondary', 'second'], ['Tertiary', 'third']].map(([slot, word]) => (
                          <option key={slot} value={material + '_' + slot}>
                            Takes a dye's {word} {material.toLowerCase()} colour
                          </option>
                        ))}
                      </optgroup>
                    ))}
                  </select>
                </label>
                {o.dye ? (
                  <small className="muted">
                    A dye recolours this whole material. Its texture keeps its shading and detail but becomes one colour: its
                    own average colour until a dye is used, the dye's after. Split parts that should stay as they are (skin,
                    gems, patterns) into a material of their own in Blender. The preview here shows the original texture.
                  </small>
                ) : null}
              </>
            )}
            <label className="check">
              <input type="checkbox" checked={o.glow} onChange={(e) => up({ glow: e.target.checked })} />
              Glow (uses Blender's emission; cannot be combined with two-sided or cutout)
            </label>
            <Slider label="Glow strength" value={o.glowStrength} min={0} max={5} disabled={!o.glow} onChange={(v) => up({ glowStrength: v })} />

            <h3>Flat look (anime)</h3>
            <Slider label="Flat" value={o.flat ?? 0} min={0} max={1} disabled={o.glow} onChange={(v) => up({ flat: v })} />
            <Slider
              label="Flat brightness"
              value={o.flatBrightness ?? 1}
              min={0}
              max={3}
              disabled={o.glow || !(o.flat ?? 0)}
              onChange={(v) => up({ flatBrightness: v })}
            />
            <label className="check">
              <input
                type="checkbox"
                checked={!!o.flatFullColour}
                disabled={o.glow || !(o.flat ?? 0)}
                onChange={(e) => up({ flatFullColour: e.target.checked })}
              />
              <span>Flat in full colour (experimental)</span>
            </label>
            <p className="muted">
              Off, the self-lit part is one colour per material. On, the mesh is drawn three times, glowing the red,
              green and blue of the texture, which should add up to its real colours. Not yet seen in game: if the
              mesh comes out in a single red, green or blue, the game does not add the three and this has to stay off.
            </p>
            {item.kind === 'body' && !o.glow && (o.flat ?? 0) > 0 && o.doubleSided && (
              <p className="err">
                Flat and two-sided together cannot hide under clothing: if this is the body's skin, it stays drawn
                underneath and can poke through.
              </p>
            )}
            <p className="muted">
              At 1 the colour is shown as it is, unshaded, whatever the light (the game's glow shader); in between,
              part of it is still lit. It cannot be combined with glow, two-sided or cutout. The self-lit part is one
              colour per material (its average), brighter and darker as the texture is: a skin works well, a
              many-coloured texture loses its other colours in that part. A race's body skin keeps hiding under
              clothes; it is then drawn with the game's skin shader, takes no dirt or blood, and the race gets a
              single skin colour, “As modelled”. Brightness is a guess until seen in game: lower it if the
              character looks washed out or blooms.
            </p>
              </>
            )}

            {tex && (
              <>
            <h3>Texture files</h3>
            <label className="inline">
              Colour quality
              <select value={o.quality} onChange={(e) => up({ quality: e.target.value as MaterialOptions['quality'] })}>
                <option value="auto">Auto (best up to 1024px)</option>
                <option value="high">Best (BC7, larger files)</option>
                <option value="standard">Standard (BC1, smallest files)</option>
              </select>
            </label>
            <label className="inline">
              Largest size
              <select value={o.maxSize} onChange={(e) => up({ maxSize: Number(e.target.value) })}>
                {[512, 1024, 2048, 4096].map((s) => (
                  <option key={s} value={s}>
                    {s} px
                  </option>
                ))}
              </select>
            </label>
              </>
            )}
            {custom && (
              <div className="row">
                <button className="link" onClick={() => reset(m.name)}>
                  Reset this material to defaults
                </button>
              </div>
            )}
          </details>
        )
      })}
    </>
  )
}

function Slider(props: { label: string; value: number; min: number; max: number; disabled?: boolean; onChange: (v: number) => void }) {
  // Dragging updates locally; the value is saved when the drag ends, not on every step.
  const [local, setLocal] = useState(props.value)
  useEffect(() => setLocal(props.value), [props.value])
  const commit = () => {
    if (local !== props.value) props.onChange(local)
  }
  // Clicking the number turns it into a box to type an exact value in.
  const [typing, setTyping] = useState<string | null>(null)
  const enter = (keep: boolean) => {
    const v = Number((typing ?? '').replace(',', '.'))
    setTyping(null)
    if (!keep || typing === null || typing.trim() === '' || !Number.isFinite(v)) return
    const clamped = Math.round(Math.min(props.max, Math.max(props.min, v)) * 100) / 100
    setLocal(clamped)
    if (clamped !== props.value) props.onChange(clamped)
  }
  return (
    <label className={props.disabled ? 'slider off' : 'slider'}>
      <span>{props.label}</span>
      <input
        type="range"
        min={props.min}
        max={props.max}
        step={0.01}
        value={local}
        disabled={props.disabled}
        onChange={(e) => setLocal(Number(e.target.value))}
        onMouseUp={commit}
        onTouchEnd={commit}
        onKeyUp={commit}
      />
      {typing !== null ? (
        <input
          className="slider-number"
          autoFocus
          inputMode="decimal"
          value={typing}
          onFocus={(e) => e.currentTarget.select()}
          onChange={(e) => setTyping(e.target.value)}
          onBlur={() => enter(true)}
          onKeyDown={(e) => {
            if (e.key === 'Enter') enter(true)
            else if (e.key === 'Escape') enter(false)
          }}
        />
      ) : (
        <output
          title={props.disabled ? undefined : `Click to type a number (${props.min} to ${props.max})`}
          onClick={(e) => {
            // inside a label: without this the click lands on the slider instead
            e.preventDefault()
            if (!props.disabled) setTyping(local.toFixed(2))
          }}
        >
          {local.toFixed(2)}
        </output>
      )}
    </label>
  )
}

/* ---------- Step 8: Spawn ---------- */

function StepSpawn(props: { item: ModItem; catalog: Catalog | null; status: Status | null; onChange: (i: ModItem) => void }) {
  const { item, catalog, onChange } = props
  if (item.kind === 'hair') {
    return (
      <p className="lead">
        Hair is not an inventory item, so there is nothing to spawn. It appears in character creation (and the Magic
        Mirror at camp) for the races ticked in Item Details.
      </p>
    )
  }
  const spawn = item.spawn
  const set = (patch: Partial<typeof spawn>) => onChange({ ...item, spawn: { ...spawn, ...patch } })
  const toggleVendor = (table: string) =>
    set({ vendors: spawn.vendors.includes(table) ? spawn.vendors.filter((v) => v !== table) : [...spawn.vendors, table] })

  return (
    <>
      <p className="lead">Choose where the item can be found.</p>
      <label className="option">
        <input type="checkbox" checked={spawn.debugSpell} onChange={(e) => set({ debugSpell: e.target.checked })} />
        <span>
          <strong>Debug spawn</strong>
          <small>
            Every character gets a “Mod Maker: Spawn Test Items” action (look in the spellbook) that drops the item into
            their inventory. Meant for existing saves. Turn this off before publishing.
          </small>
        </span>
      </label>
      <label className="option">
        <input type="checkbox" checked={spawn.tutorialChest} onChange={(e) => set({ tutorialChest: e.target.checked })} />
        <span>
          <strong>Tutorial chest</strong>
          <small>Adds the item to the chest on the Nautiloid. Needs a new game (the chest is filled when first opened).</small>
        </span>
      </label>
      <h2>Vendor stock</h2>
      {!catalog && <p className="muted">Reading traders…</p>}
      {catalog?.vendors.map((v) => (
        <label key={v.table} className="option compact">
          <input type="checkbox" checked={spawn.vendors.includes(v.table)} onChange={() => toggleVendor(v.table)} />
          <span>
            <strong>{v.label}</strong>
            <small>{v.act}</small>
          </span>
        </label>
      ))}
      <p className="muted">Traders restock after a long rest, so the item appears in existing saves too.</p>
    </>
  )
}

/* ---------- Step 9: Test ---------- */

function StepTest(props: {
  project: ModProject
  status: Status | null
  onProject: (p: ModProject) => void
  live: LiveStatus | null
  onLive: (l: LiveStatus) => void
  refreshLive: () => void
}) {
  const { project, status } = props
  const { busy, error, run } = useAsync()
  const [build, setBuild] = useState<BuildResult | null>(null)
  const [install, setInstall] = useState<InstallResult | null>(null)
  const [started, setStarted] = useState(false)

  const missing = project.items.filter((i) => !hasFit(i))

  const doBuild = async () => {
    const r = await run(() => api.build(project.id))
    if (r) {
      setBuild(r)
      props.onProject(await api.project(project.id))
    }
    return r
  }

  const doTest = async () => {
    setStarted(false)
    const b = await doBuild()
    if (!b) return
    const i = await run(() => api.install(project.id))
    if (!i) return
    setInstall(i)
    props.refreshLive()
    const l = await run(() => api.launchGame(project.id))
    if (l?.started) setStarted(true)
  }

  return (
    <>
      <p className="lead">Build the mod, install it, and launch the game to try it.</p>
      {project.items.some((i) => i.stockItem) && (
        <div className="stock-item">
          <h2>In-game items fitted in this mod</h2>
          <p className="muted">
            They are already in the game. Tick the ones the debug spell (“Mod Maker: Spawn Test Items”, in your
            spellbook) should put in your inventory so you can try them on.
          </p>
          {project.items
            .filter((i) => i.stockItem)
            .map((i) => (
              <label className="check" key={i.id}>
                <input
                  type="checkbox"
                  checked={i.spawn.debugSpell}
                  onChange={async (e) => {
                    const p = await run(() => api.updateItem(project.id, { ...i, spawn: { ...i.spawn, debugSpell: e.target.checked } }))
                    if (p) props.onProject(p)
                  }}
                />
                <span>
                  Give me {i.stockItem?.name || i.displayName}
                  {hasFit(i) ? '' : ' (not fitted yet)'}
                </span>
              </label>
            ))}
        </div>
      )}
      {project.items.length === 0 && (project.races ?? []).length === 0 && <p className="err">This mod has no items or races yet.</p>}
      {missing.length > 0 && (
        <p className="warn-text">
          {missing.map((m) => m.displayName).join(', ')} {missing.length === 1 ? 'has' : 'have'} no mesh yet and will be
          left out of the build.
        </p>
      )}
      <div className="row">
        <button className="btn" disabled={busy || (project.items.length === 0 && (project.races ?? []).length === 0)} onClick={doBuild}>
          Build .pak only
        </button>
        <button
          className="btn primary big"
          disabled={busy || (project.items.length === 0 && (project.races ?? []).length === 0) || !status?.gameOk}
          onClick={doTest}
        >
          {busy ? 'Working…' : 'Launch Test Game'}
        </button>
      </div>
      {error && <p className="err">{error}</p>}
      {status?.gameOk && <LivePanel projectId={project.id} live={props.live} onLive={props.onLive} />}
      {build && (
        <>
          <h2>Build</h2>
          <p className="ok">
            Built <code>{build.pakPath}</code> ({build.files.length} files)
          </p>
          {build.warnings.map((w) => (
            <p key={w} className="warn-text">
              {w}
            </p>
          ))}
          <details>
            <summary>Files in the pak</summary>
            <ul className="files">
              {build.files.map((f) => (
                <li key={f}>
                  <code>{f}</code>
                </li>
              ))}
            </ul>
          </details>
        </>
      )}
      {install && (
        <>
          <h2>Install</h2>
          <p className="ok">
            Installed to <code>{install.installedPak}</code>
          </p>
          {install.notes.map((n) => (
            <p key={n} className="muted">
              {n}
            </p>
          ))}
        </>
      )}
      {started && <p className="ok">Ready to test! The game is starting.</p>}
    </>
  )
}

/* ---------- Settings ---------- */

/** Shown when the library that opens the game's model files is missing: fetches it on a click. */
function ModelReaderLine(props: { onDone: () => void }) {
  const { busy, error, run } = useAsync()
  const [done, setDone] = useState(false)
  return (
    <div className="banner">
      {done ? (
        <>The model reader is in place. Close BG3 Mod Maker and open it again to start using it.</>
      ) : (
        <>
          One more piece is needed before models can be opened: the model reader that comes with LSLib (a 6 MB download from
          LSLib’s official release page on GitHub).{' '}
          <button
            className="btn primary"
            disabled={busy}
            onClick={() =>
              run(async () => {
                await api.getModelReader()
                setDone(true)
                props.onDone()
              })
            }
          >
            {busy ? 'Getting it…' : 'Get it'}
          </button>
          {error && <span className="err"> {error}</span>}
        </>
      )}
    </div>
  )
}

function SettingsDialog({ status, onClose, onSaved }: { status: Status; onClose: () => void; onSaved: (s: Status) => void }) {
  const [gamePath, setGamePath] = useState(status.gamePath)
  const [blenderPath, setBlenderPath] = useState(status.blenderPath)
  const [projectsDir, setProjectsDir] = useState(status.projectsDir)
  const [gameSource, setGameSource] = useState(status.gameSourceSetting || 'auto')
  const [found, setFound] = useState<Detected | null>(null)
  const [pick, setPick] = useState<'game' | 'blender' | 'projects' | null>(null)
  const { busy, error, run } = useAsync()

  useEffect(() => {
    api.detect().then(setFound, () => {})
  }, [])

  const save = async () => {
    const s = await run(() => api.saveSettings({ gamePath, blenderPath, projectsDir, gameSource }))
    if (s) onSaved(s)
  }
  const browse = async (what: 'game' | 'blender' | 'projects') => {
    if (!inApp()) return setPick(what)
    const path =
      what === 'game'
        ? await pickNative('folder', "Pick the Baldur's Gate 3 folder", gamePath)
        : what === 'blender'
          ? await pickNative('file', 'Pick blender.exe', blenderPath, 'exe')
          : await pickNative('folder', 'Pick the folder for your mod projects', projectsDir)
    if (!path) return
    if (what === 'game') setGamePath(path)
    else if (what === 'blender') setBlenderPath(path)
    else setProjectsDir(path)
  }
  const otherGames = (found?.games ?? []).filter((g) => g.path.toLowerCase() !== gamePath.toLowerCase())
  const otherBlenders = (found?.blenders ?? []).filter((b) => b.path.toLowerCase() !== blenderPath.toLowerCase())

  return (
    <div className="modal-back" onClick={onClose}>
      <div className="modal" onClick={(e) => e.stopPropagation()}>
        <h1>Settings</h1>
        <p className="muted">
          These are folders of the computer the mod maker runs on{status.machine ? <> (<b>{status.machine}</b>)</> : null}.
        </p>
        <label className="field">
          <span>Read the game from</span>
          <select value={gameSource} onChange={(e) => setGameSource(e.target.value)}>
            <option value="auto">Automatic: this computer if the game is on it, otherwise my browser</option>
            <option value="local">The computer the mod maker runs on{status.machine ? ` (${status.machine})` : ''}</option>
            <option value="browser">The computer I am using, through this page</option>
          </select>
        </label>
        {status.gameSource === 'browser' && (
          <p className="muted">
            Right now the game is read through the browser{status.gameConnected ? ' (a page is connected)' : ' (no page is connected)'}.
          </p>
        )}
        <label className="field">
          <span>Baldur's Gate 3 folder on that computer {status.gameOk && status.gameSource !== 'browser' && gamePath === status.gamePath ? <em className="ok">found</em> : null}</span>
          <div className="row">
            <input value={gamePath} onChange={(e) => setGamePath(e.target.value)} />
            <button className="btn" onClick={() => browse('game')}>
              Browse…
            </button>
          </div>
        </label>
        {otherGames.map((g) => (
          <p className="muted" key={g.path}>
            Also on this computer ({g.source}): <code>{g.path}</code>{' '}
            <button className="link" onClick={() => setGamePath(g.path)}>
              Use this one
            </button>
          </p>
        ))}
        <label className="field">
          <span>Blender {status.blenderOk && blenderPath === status.blenderPath ? <em className="ok">found</em> : null}</span>
          <div className="row">
            <input value={blenderPath} onChange={(e) => setBlenderPath(e.target.value)} />
            <button className="btn" onClick={() => browse('blender')}>
              Browse…
            </button>
          </div>
        </label>
        {otherBlenders.map((b) => (
          <p className="muted" key={b.path}>
            Also on this computer: {b.name}{' '}
            <button className="link" onClick={() => setBlenderPath(b.path)}>
              Use this one
            </button>
          </p>
        ))}
        {found && found.blenders.length === 0 && <p className="muted">No Blender was found on this computer.</p>}
        <label className="field">
          <span>Projects folder</span>
          <div className="row">
            <input value={projectsDir} onChange={(e) => setProjectsDir(e.target.value)} />
            <button className="btn" onClick={() => browse('projects')}>
              Browse…
            </button>
          </div>
        </label>
        <p className="muted">
          Script Extender: {status.scriptExtender ? 'installed' : 'not installed (not required)'} · Game mods folder:{' '}
          <code>{status.modsDir}</code>
          {found ? (found.modsDirExists ? ` (${found.installedMods} mod files)` : ' (not made yet; it is made on the first install)') : ''}
        </p>
        {error && <p className="err">{error}</p>}
        <div className="row end">
          <button className="btn" onClick={onClose}>
            Cancel
          </button>
          <button className="btn primary" disabled={busy} onClick={save}>
            Save
          </button>
        </div>
      </div>
      {pick && (
        <FolderPicker
          want={pick === 'game' ? 'game' : pick === 'blender' ? 'exe' : 'folder'}
          start={pick === 'game' ? gamePath : pick === 'blender' ? blenderPath : projectsDir}
          machine={status.machine}
          onClose={() => setPick(null)}
          onPick={(p) => {
            if (pick === 'game') setGamePath(p)
            else if (pick === 'blender') setBlenderPath(p)
            else setProjectsDir(p)
            setPick(null)
          }}
        />
      )}
    </div>
  )
}

/** Shown in place of the work area's banner while the game is not found: asks where the game is. */
function GameSetup({ status, onSaved }: { status: Status; onSaved: (s: Status) => void }) {
  const [found, setFound] = useState<Detected | null>(null)
  const [looking, setLooking] = useState(false)
  const [typed, setTyped] = useState(status.gamePath)
  const [picking, setPicking] = useState(false)
  const { busy, error, run } = useAsync()

  const look = useCallback(async () => {
    setLooking(true)
    try {
      setFound(await api.detect())
    } catch {
      setFound(null)
    }
    setLooking(false)
  }, [])
  useEffect(() => {
    look()
  }, [look])

  const apply = async (gamePath: string) => {
    const s = await run(() => api.saveSettings({ gamePath, blenderPath: status.blenderPath, projectsDir: status.projectsDir }))
    if (!s) return
    if (s.gameOk) onSaved(s)
    else throw new Error('no game')
  }
  const [notGame, setNotGame] = useState<string | null>(null)
  const tryUse = (p: string) => (setNotGame(null), apply(p).catch(() => setNotGame(p)))

  const [onServer, setOnServer] = useState(false)
  if (status.gameSource === 'browser' && !onServer) {
    return (
      <div className="banner warn setup">
        <h2>Where is your Baldur's Gate 3 install?</h2>
        <p>
          The mod maker reads the game's own files (races, bodies, items) from <b>your</b> computer, through this page.
          The game does not have to be on the computer the mod maker runs on
          {status.machine ? <> (<b>{status.machine}</b>)</> : null}.
        </p>
        <p>
          <ConnectGameButton primary label="Pick my Baldur's Gate 3 folder" onConnected={onSaved} />
        </p>
        <GameFolderHelp />
        <p className="muted">
          Is the game on {status.machine ?? 'the computer the mod maker runs on'} instead?{' '}
          <button className="link" onClick={() => setOnServer(true)}>
            Look for it there
          </button>
        </p>
      </div>
    )
  }

  return (
    <div className="banner warn setup">
      <h2>Where is your Baldur's Gate 3 install?</h2>
      <p>
        The mod maker reads the game's own files (races, bodies, items) from the computer it runs on
        {status.machine ? <> , <b>{status.machine}</b></> : null}. It asked Steam and GOG and looked in the usual folders of every drive
        {looking ? '…' : found && found.games.length === 0 ? ' and did not find the game.' : '.'}
      </p>
      {(found?.games ?? []).map((g) => (
        <p key={g.path}>
          <button className="btn primary" disabled={busy} onClick={() => tryUse(g.path)}>
            Use this one
          </button>{' '}
          <code>{g.path}</code> <span className="muted">({g.source}{g.scriptExtender ? ', Script Extender installed' : ''})</span>
        </p>
      ))}
      <div className="row">
        <input
          placeholder="Paste the game's folder here, e.g. D:\SteamLibrary\steamapps\common\Baldurs Gate 3"
          value={typed}
          onChange={(e) => setTyped(e.target.value)}
        />
        <button className="btn primary" disabled={busy || !typed.trim()} onClick={() => tryUse(typed)}>
          Use this folder
        </button>
        <button
          className="btn"
          onClick={async () => {
            if (!inApp()) return setPicking(true)
            const path = await pickNative('folder', "Pick the Baldur's Gate 3 folder", typed)
            if (path) {
              setTyped(path)
              tryUse(path)
            }
          }}
        >
          Browse…
        </button>
        <button className="btn" disabled={looking} onClick={look}>
          Look again
        </button>
      </div>
      {notGame && (
        <p className="err">
          “{notGame}” is not a Baldur's Gate 3 folder on this computer: it has no Data\Gustav.pak in it.
        </p>
      )}
      {error && <p className="err">{error}</p>}
      {found && (
        <p className="muted">
          Mods folder of this computer: <code>{found.modsDir}</code>{' '}
          {found.modsDirExists ? `(${found.installedMods} mod files)` : '(not made yet; the game or the first install makes it)'}
          {' · '}Blender: {found.blenders.length ? found.blenders[0].name : 'not found'}
        </p>
      )}
      {picking && (
        <FolderPicker
          want="game"
          start={typed}
          machine={status.machine}
          onClose={() => setPicking(false)}
          onPick={(p) => {
            setPicking(false)
            setTyped(p)
            tryUse(p)
          }}
        />
      )}
    </div>
  )
}

/**
 * A folder picker for the computer the mod maker runs on. The page can be open on another computer (through
 * the portal), so the browser's own picker would show the wrong machine's folders.
 */
function FolderPicker(props: {
  want: 'game' | 'folder' | 'exe'
  start?: string
  machine?: string
  onPick: (path: string) => void
  onClose: () => void
}) {
  const [at, setAt] = useState<BrowseResult | null>(null)
  const [typed, setTyped] = useState('')
  const [failed, setFailed] = useState<string | null>(null)

  const go = useCallback(
    async (path: string) => {
      try {
        const r = await api.browse(path, props.want === 'exe' ? 'exe' : undefined)
        setAt(r)
        setTyped(r.path)
        setFailed(null)
      } catch (e) {
        setFailed(e instanceof Error ? e.message : String(e))
      }
    },
    [props.want],
  )
  useEffect(() => {
    // start where the current value points, if that is somewhere on this computer
    const start = (props.start ?? '').trim()
    if (!start) {
      go('')
      return
    }
    api.browse(start, props.want === 'exe' ? 'exe' : undefined).then(
      (r) => {
        if (r.error) go('')
        else {
          setAt(r)
          setTyped(r.path)
        }
      },
      () => go(''),
    )
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [])

  const canUse = !!at && !!at.path && !at.error && (props.want === 'folder' || (props.want === 'game' && at.isGame))
  return (
    <div className="modal-back" style={{ zIndex: 20 }} onClick={(e) => (e.stopPropagation(), props.onClose())}>
      <div className="modal" onClick={(e) => e.stopPropagation()}>
        <h1>
          {props.want === 'game' ? "Pick the Baldur's Gate 3 folder" : props.want === 'exe' ? 'Pick blender.exe' : 'Pick a folder'}
          {props.machine ? <span className="muted"> on {props.machine}</span> : null}
        </h1>
        <div className="row">
          <button className="btn" disabled={!at || !at.path} onClick={() => go(at?.parent ?? '')}>
            ↑ Up
          </button>
          <input
            value={typed}
            placeholder="This computer"
            onChange={(e) => setTyped(e.target.value)}
            onKeyDown={(e) => e.key === 'Enter' && go(typed)}
          />
          <button className="btn" onClick={() => go(typed)}>
            Go
          </button>
        </div>
        <div className="folder-list">
          {(at?.entries ?? []).map((e) => (
            <button
              key={e.path}
              className={'folder-row' + (e.isGame ? ' game' : '')}
              onClick={() => (e.kind === 'file' ? props.onPick(e.path) : go(e.path))}
            >
              <span className="folder-kind">{e.kind === 'drive' ? '🖴' : e.kind === 'file' ? '▶' : '📁'}</span>
              <span>{e.name}</span>
              {e.isGame && <em className="ok">Baldur's Gate 3 is here</em>}
            </button>
          ))}
          {at && !at.error && at.entries.length === 0 && <p className="muted">Nothing to open in here.</p>}
        </div>
        {at?.error && <p className="err">{at.error}</p>}
        {failed && <p className="err">{failed}</p>}
        {props.want === 'game' && at && at.path && !at.error && (
          <p className={at.isGame ? 'ok' : 'muted'}>
            {at.isGame ? "This is a Baldur's Gate 3 folder." : "Not the game's folder yet: open the one that holds bin and Data."}
          </p>
        )}
        {props.want === 'exe' && <p className="muted">Open Blender's folder and click blender.exe.</p>}
        <div className="row end">
          <button className="btn" onClick={props.onClose}>
            Cancel
          </button>
          {props.want !== 'exe' && (
            <button className="btn primary" disabled={!canUse} onClick={() => at && props.onPick(at.path)}>
              Use this folder
            </button>
          )}
        </div>
      </div>
    </div>
  )
}
