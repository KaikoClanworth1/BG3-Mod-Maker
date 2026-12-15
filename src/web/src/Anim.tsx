import { Experimental } from './About'
import { useEffect, useRef, useState } from 'react'
import { api } from './api'
import type { AnimationFix, GameAnimation, GameLogEntry, HeldThing, ModProject, ModRace, SceneProp, ScenePartner } from './api'

// What the viewer's Animations panel holds: the game's animations for the body shown (idle by default), and,
// for a race with a body of its own, the correction of the one that is playing: groups of bones go only part of
// the way (or a little further). The build turns a saved correction into a copy of that one animation, used by
// that race alone.

const SHOWN = 200
const KINDS: [string, string][] = [
  ['', 'All'],
  ['talk', 'Conversations'],
  ['idle', 'Idle'],
  ['move', 'Movement'],
  ['combat', 'Combat'],
  ['spells', 'Spells'],
  ['scenes', 'Cutscenes'],
  ['other', 'Other'],
  ['log', 'Seen in game'],
]
const BODIES: Record<string, string> = { HUM: 'human', GNO: 'gnome', DWR: 'dwarf', HFL: 'halfling', ELF: 'elf', GTY: 'githyanki', TIF: 'tiefling', DGB: 'dragonborn', HRC: 'half-orc' }
/** Whose animation it is, when the body borrows it: "gnome's". */
const lender = (rig?: string) => {
  if (!rig) return ''
  const [race, sex] = rig.toUpperCase().split('_')
  const build = sex === 'F' ? ' woman' : sex === 'M' ? ' man' : sex === 'FS' ? ' strong woman' : sex === 'MS' ? ' strong man' : ''
  return (BODIES[race] ? BODIES[race] + build : rig) + '’s'
}
const pretty = (label: string) => label.replace(/_/g, ' ')
const fixText = (amounts: Record<string, number>) =>
  Object.entries(amounts)
    .filter(([, v]) => v !== 100)
    .map(([k, v]) => k + ':' + v)
    .join(',')

export function AnimationPicker(props: {
  body?: string
  /** A race whose body has its own proportions: its animations can be corrected. */
  race?: ModRace
  project?: ModProject | null
  onProject?: (p: ModProject) => void
  onUrl: (url: string | null) => void
  /** Set to what should happen when the playing animation ends. */
  endRef?: { current: (() => void) | null }
  /** The other characters of the cutscene clip that is playing (none for anything else). */
  onPartners?: (partners: ScenePartner[]) => void
  /** What the character holds in the clip that is playing: the bone, and a model when one is picked. */
  onHeld?: (held: HeldThing[]) => void
  /** "<project id>:<race id>" of the race being previewed, whichever kind of body it has. */
  raceRef?: string
}) {
  const { body, race, project } = props
  const [list, setList] = useState<GameAnimation[] | null>(null)
  const [groups, setGroups] = useState<{ key: string; label: string }[]>([])
  const [q, setQ] = useState('')
  const [kind, setKind] = useState('')
  // whose animations: '' = all, 'own' = made for this very body, else the body they are borrowed from
  const [whose, setWhose] = useState('')
  // cutscenes: the one scene shown, and whether its clips are being played one after the other
  const [scene, setScene] = useState('')
  const [chain, setChain] = useState(false)
  const [withOthers, setWithOthers] = useState(true)
  // what the game logged, and the clips of the one entry picked from it
  const [log, setLog] = useState<GameLogEntry[] | null>(null)
  const [logError, setLogError] = useState<string | null>(null)
  const [only, setOnly] = useState<{ title: string; ids: string[] } | null>(null)
  const readLog = () => {
    if (!body) return
    setLogError(null)
    api
      .debugLog(body, props.raceRef)
      .then(setLog)
      .catch((e) => setLogError(e instanceof Error ? e.message : String(e)))
  }
  const [others, setOthers] = useState<ScenePartner[]>([])
  const [id, setId] = useState('')
  // an item in the hand: where the scene pins one, or a hand picked by hand; and the model shown there
  const [sceneBones, setSceneBones] = useState<string[]>([])
  const [sceneProps, setSceneProps] = useState<SceneProp[]>([])
  const [hand, setHand] = useState('')
  const [itemQuery, setItemQuery] = useState('')
  const [itemChoices, setItemChoices] = useState<{ id: string; name: string; label: string }[]>([])
  const [itemUrl, setItemUrl] = useState<string | null>(null)
  const [itemName, setItemName] = useState('')
  const heldBones = hand === 'none' ? [] : hand ? [hand] : sceneBones
  // the scene's own things (those the player holds and those standing near), unless a hand or a model was picked by hand
  const own = hand === '' && !itemUrl ? sceneProps.filter((p) => !p.holder && (p.url || p.bone)) : []
  const heldKey = heldBones.join('|') + '|' + (itemUrl ?? '') + '|' + JSON.stringify(own)
  useEffect(() => {
    props.onHeld?.(!id ? [] : own.length > 0 ? own : heldBones.map((bone) => ({ bone, url: itemUrl })))
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [heldKey, id])
  useEffect(() => {
    if (itemQuery.trim().length < 2) return setItemChoices([])
    let gone = false
    const t = setTimeout(() => {
      api
        .gameModels(itemQuery)
        .then((m) => !gone && setItemChoices(m))
        .catch(() => undefined)
    }, 300)
    return () => {
      gone = true
      clearTimeout(t)
    }
  }, [itemQuery])
  const [amounts, setAmounts] = useState<Record<string, number>>({})
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const [saved, setSaved] = useState(false)
  const fixes: AnimationFix[] = race?.animationFixes ?? []
  const mine = fixes.find((f) => f.animation === id)
  const request = useRef(0)

  useEffect(() => {
    setList(null)
    setId('')
    setAmounts({})
    setError(null)
    props.onUrl(null)
    if (!body) return
    let gone = false
    api
      .gameAnimations(body, props.raceRef)
      .then((l) => !gone && setList(l))
      .catch(() => !gone && setList([]))
    api
      .animationGroups()
      .then((g) => !gone && setGroups(g))
      .catch(() => undefined)
    return () => {
      gone = true
    }
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [body, props.raceRef])

  // The game's cutscenes are read once (a minute or two, in the background) the first time Cutscenes is opened;
  // until then the other characters are plain stand-ins found by name.
  const [reading, setReading] = useState<{ ready: boolean; running: boolean; done: number; total: number } | null>(null)
  useEffect(() => {
    if (kind !== 'scenes' || reading?.ready) return
    let gone = false
    const look = (start: boolean) =>
      api
        .cutsceneIndex(start)
        .then((s) => !gone && setReading(s))
        .catch(() => undefined)
    look(true)
    const timer = setInterval(() => look(false), 2500)
    return () => {
      gone = true
      clearInterval(timer)
    }
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [kind, reading?.ready])

  // a cutscene clip: who else is in the shot
  const isScene = !!id && (list ?? []).find((a) => a.id === id)?.kind === 'scenes'
  useEffect(() => {
    let gone = false
    const tell = (p: ScenePartner[], bones: string[], things: SceneProp[] = []) => {
      if (gone) return
      // what another character of the shot holds goes with that character
      const cast = p.map((x) => ({ ...x, held: things.filter((t) => t.holder === x.role && t.url) }))
      setOthers(cast)
      props.onPartners?.(cast)
      setSceneBones(bones)
      setSceneProps(things)
    }
    if (!body || !id || !isScene || !withOthers) tell([], [])
    else
      api
        .scenePartners(body, id, props.raceRef)
        .then((r) => tell(r.partners, r.heldAt, r.props ?? []))
        .catch(() => tell([], []))
    return () => {
      gone = true
    }
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [body, id, isScene, withOthers, reading?.ready])

  // the animation as chosen and corrected, a moment after the last change
  const wanted = id ? id + '|' + fixText(amounts) : ''
  useEffect(() => {
    if (!body || !id) return
    const mineNow = ++request.current
    const t = setTimeout(async () => {
      setBusy(true)
      setError(null)
      try {
        const r = await api.gameAnimation(body, id, fixText(amounts), props.raceRef)
        if (request.current === mineNow) props.onUrl(r.url)
      } catch (e) {
        if (request.current === mineNow) {
          setError(e instanceof Error ? e.message : String(e))
          props.onUrl(null)
        }
      } finally {
        if (request.current === mineNow) setBusy(false)
      }
    }, 300)
    return () => clearTimeout(t)
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [wanted, body])

  if (!body) return <p className="muted">Nothing is shown yet.</p>
  if (!list) return <p className="muted">Reading the game's animations…</p>
  if (list.length === 0) return <p className="muted">The game has no animations for this body.</p>

  const words = q.toLowerCase().split(' ').filter(Boolean)
  const match = (a: GameAnimation) => words.every((w) => a.label.toLowerCase().replace(/_/g, ' ').includes(w))
  const isFixed = (a: GameAnimation) => fixes.some((f) => f.animation === a.id)
  // corrected ones first, then the common ones, then the rest; a search looks through all of them
  const ofBody = whose === '' ? list : list.filter((a) => (whose === 'own' ? !a.rig : a.rig === whose))
  const scenes: Record<string, number> = {}
  for (const a of ofBody) if (a.kind === 'scenes') scenes[a.scene || 'Other scenes'] = (scenes[a.scene || 'Other scenes'] ?? 0) + 1
  const inScene = kind === 'scenes' && scene !== ''
  const ofKind =
    kind === 'log'
      ? ofBody.filter((a) => only?.ids.includes(a.id))
      : (kind ? ofBody.filter((a) => a.kind === kind) : ofBody).filter((a) => !inScene || (a.scene || 'Other scenes') === scene)
  const lenders: Record<string, number> = {}
  for (const a of list) lenders[a.rig || 'own'] = (lenders[a.rig || 'own'] ?? 0) + 1
  const ordered = inScene
    ? // a scene's clips in the order of their names, which is the order the game numbers them in
      ofKind.filter(match).sort((a, b) => a.label.localeCompare(b.label, undefined, { numeric: true }))
    : words.length > 0
      ? ofKind.filter(match)
      : [...ofKind.filter(isFixed), ...ofKind.filter((a) => a.featured && !isFixed(a)), ...ofKind.filter((a) => !a.featured && !isFixed(a))]
  const counts: Record<string, number> = {}
  for (const a of ofBody) counts[a.kind ?? 'other'] = (counts[a.kind ?? 'other'] ?? 0) + 1
  const shown = ordered.slice(0, SHOWN)

  const pick = (next: string) => {
    setId(next)
    setSaved(false)
    setAmounts({ ...(fixes.find((f) => f.animation === next)?.amounts ?? {}) })
    if (!next) {
      request.current++
      props.onUrl(null)
    }
  }
  const save = async (next: AnimationFix[]) => {
    if (!project || !race || !props.onProject) return
    setError(null)
    try {
      props.onProject(await api.saveAnimationFixes(project.id, race.id, next))
      setSaved(true)
    } catch (e) {
      setError(e instanceof Error ? e.message : String(e))
    }
  }
  // playing a whole scene: when a clip ends, the next one of the scene goes on; after the last it stops
  if (props.endRef)
    props.endRef.current = chain
      ? () => {
          const at = ordered.findIndex((a) => a.id === id)
          const next = ordered[at + 1]
          if (next) pick(next.id)
          else setChain(false)
        }
      : null
  const place = ordered.findIndex((a) => a.id === id)
  const changed = fixText(amounts) !== fixText(mine?.amounts ?? {})
  const label = list.find((a) => a.id === id)?.label ?? ''

  return (
    <div className="anim-picker">
      {Object.keys(lenders).length > 1 && (
        <select value={whose} onChange={(e) => setWhose(e.target.value)} title="A body plays its own animations first and borrows the rest from other bodies">
          <option value="">Made for any body ({list.length})</option>
          <option value="own">Only this body’s own ({lenders.own ?? 0})</option>
          {Object.entries(lenders)
            .filter(([rig]) => rig !== 'own')
            .sort((a, b) => b[1] - a[1])
            .map(([rig, n]) => (
              <option key={rig} value={rig}>
                Borrowed: the {lender(rig).replace('’s', '')}’s ({n})
              </option>
            ))}
        </select>
      )}
      <div className="anim-kinds">
        {KINDS.filter(([k]) => k === '' || k === 'log' || counts[k]).map(([k, name]) => (
          <button
            key={k}
            className={'chip' + (kind === k ? ' selected' : '')}
            onClick={() => {
              setKind(k)
              setChain(false)
              if (k === 'log') readLog()
            }}
          >
            {name}
            {k !== 'log' && <small>{k === '' ? ofBody.length : counts[k]}</small>}
          </button>
        ))}
      </div>
      {kind === 'scenes' && (
        <>
          <select
            value={scene}
            onChange={(e) => {
              setScene(e.target.value)
              setChain(false)
            }}
          >
            <option value="">Every scene ({Object.keys(scenes).length} scenes)</option>
            {Object.entries(scenes)
              .sort((a, b) => a[0].localeCompare(b[0], undefined, { numeric: true }))
              .map(([name, n]) => (
                <option key={name} value={name}>
                  {name} ({n})
                </option>
              ))}
          </select>
          {inScene && (
            <div className="row">
              {chain ? (
                <button className="btn" onClick={() => setChain(false)}>
                  ■ Stop after this clip
                </button>
              ) : (
                <button
                  className="btn primary"
                  disabled={ordered.length === 0}
                  onClick={() => {
                    setChain(true)
                    pick(ordered[0].id)
                  }}
                >
                  ▶ Play the whole scene
                </button>
              )}
              <small className="muted">{chain && place >= 0 ? `clip ${place + 1} of ${ordered.length}` : `${ordered.length} clips, played in the order of their names`}</small>
            </div>
          )}
        </>
      )}
      {kind === 'scenes' && (
        <label className="inline">
          <input type="checkbox" checked={withOthers} onChange={(e) => setWithOthers(e.target.checked)} /> Show the other characters <Experimental />{' '}
          <small className="muted">
            {!id || !isScene ? '(the scene’s own characters, where the game’s data names them)' : others.length > 0 ? `· with ${others.map((o) => o.role + (o.real ? '' : ' (grey stand-in)')).join(', ')}` : '· none shown for this clip'}
          </small>
        </label>
      )}
      {id && (
        <details className="anim-held" open={sceneBones.length > 0 || sceneProps.length > 0}>
          <summary>
            Item in the hand
            {sceneBones.length > 0 && hand === '' ? ` · this scene puts one in ${sceneBones.map((b) => (b.includes('_L_') ? 'the left hand' : b.includes('_R_') ? 'the right hand' : b)).join(' and ')}` : ''}
          </summary>
          <div className="row" style={{ flexWrap: 'wrap' }}>
            <select value={hand} onChange={(e) => setHand(e.target.value)}>
              <option value="">Where the scene puts it{sceneBones.length === 0 ? ' (nowhere here)' : ''}</option>
              <option value="Dummy_R_Hand">Right hand</option>
              <option value="Dummy_L_Hand">Left hand</option>
              <option value="none">Nothing held</option>
            </select>
            <input value={itemQuery} placeholder="Search a game model to hold…" style={{ flex: 1, minWidth: 120 }} onChange={(e) => setItemQuery(e.target.value)} />
          </div>
          {itemChoices.length > 0 && (
            <ul className="anim-list log">
              {itemChoices.map((m) => (
                <li key={m.id}>
                  <button
                    onClick={async () => {
                      try {
                        const r = await api.gameModel(m.id)
                        setItemUrl(r.url)
                        setItemName(m.label || m.name)
                        setItemChoices([])
                        setItemQuery('')
                      } catch (e) {
                        setError(e instanceof Error ? e.message : String(e))
                      }
                    }}
                  >
                    {m.label || m.name}
                  </button>
                </li>
              ))}
            </ul>
          )}
          {sceneProps.length > 0 && (
            <small className="muted">
              This scene brings:{' '}
              {sceneProps
                .map((p) => p.name + (p.bone ? ` (${p.holder ?? 'you'}, ${p.bone.includes('_L_') ? 'left hand' : p.bone.includes('_R_') ? 'right hand' : p.bone})` : ' (near you)') + (p.url ? '' : ', no model'))
                .join(' · ')}
              .{' '}
            </small>
          )}
          <small className="muted">
            {own.length > 0
              ? 'Shown as the game places them. Pick a hand or search a model to show something else. '
              : heldBones.length === 0
              ? 'Nothing is shown in the hand.'
              : itemUrl
                ? `Showing “${itemName}”. `
                : 'Showing a plain marker about the size of a jar. Search to show a game model instead. '}
            {itemUrl && (
              <button className="chip" onClick={() => setItemUrl(null)}>
                Back to the marker
              </button>
            )}
          </small>
        </details>
      )}
      {kind === 'log' && (
        <div className="anim-log">
          <div className="row">
            <button className="btn" onClick={readLog}>
              Read the game’s log again
            </button>
            <small className="muted">The last five minutes in game, newest first.</small>
          </div>
          {logError && <small className="err">{logError}</small>}
          {log && log.length === 0 && (
            <small className="muted">
              Nothing logged yet. The log comes with a mod built while Debug spawn is on (and needs the Script Extender): build and
              install, play, and cast “Mod Maker: Mark the Log” when something looks wrong.
            </small>
          )}
          {log && log.length > 0 && (
            <ul className="anim-list log">
              {log.map((e, i) => {
                const when = e.secondsAgo < 60 ? `${Math.round(e.secondsAgo)} s` : `${Math.floor(e.secondsAgo / 60)} min ${Math.round(e.secondsAgo % 60)} s`
                const what =
                  e.kind === 'dialog' ? 'Conversation' : e.kind === 'step' ? 'Animation' : e.kind === 'spell' ? 'Spell' : e.kind === 'level' ? 'Place' : e.kind === 'mark' ? '★' : 'Note'
                const can = e.clips.length > 0
                return (
                  <li key={i}>
                    <button
                      className={e.mark ? 'mark' : ''}
                      disabled={!can}
                      title={can ? 'Show the animations of this entry' : undefined}
                      onClick={() => {
                        setOnly({ title: e.text, ids: e.clips.map((c) => c.id) })
                        if (e.kind === 'step') pick(e.clips[0].id)
                      }}
                    >
                      <small className="muted">{when} ago · </small>
                      {what}: {e.kind === 'step' ? pretty(e.text) : e.text}
                      {e.kind === 'dialog' && <small className="muted"> · {can ? `${e.clips.length} of your clips` : 'no clips of yours found'}</small>}
                    </button>
                    {(e.items ?? []).length > 0 && (
                      <div className="log-items">
                        <small className="muted">In the hands: </small>
                        {(e.items ?? []).map((it, n) => (
                          <button
                            key={n}
                            className="chip"
                            disabled={!it.url}
                            title={it.url ? 'Put it in the hand of the character shown' : 'No model was found for it'}
                            onClick={() => {
                              setItemUrl(it.url ?? null)
                              setItemName(it.name)
                              setHand(it.slot.includes('Offhand') ? 'Dummy_L_Hand' : 'Dummy_R_Hand')
                            }}
                          >
                            {it.name}
                            <small className="muted">
                              {' '}
                              · {it.who === 'player' ? 'yours' : it.whose || 'other'}, {it.slot.includes('Ranged') ? 'ranged' : it.slot.includes('Offhand') ? 'off hand' : 'main hand'}
                            </small>
                          </button>
                        ))}
                      </div>
                    )}
                  </li>
                )
              })}
            </ul>
          )}
          {only && <small className="muted">Animations of “{only.title}”:</small>}
        </div>
      )}
      {kind === 'scenes' && reading && !reading.ready && (
        <small className="muted">
          Reading the game’s cutscenes to learn who is in each scene{reading.total > 0 ? ` (${Math.round((100 * reading.done) / reading.total)}%)` : ''}… This
          happens once.
        </small>
      )}
      <input
        value={q}
        placeholder={`Search ${kind ? ofKind.length + ' ' + (KINDS.find(([k]) => k === kind)?.[1] ?? '').toLowerCase() : list.length + ' animations'}: arms, think, sit…`}
        onChange={(e) => setQ(e.target.value)}
      />
      <ul className="anim-list">
        {words.length === 0 && (kind === '' || kind === 'idle') && (
          <li>
            <button className={id === '' ? 'on' : ''} onClick={() => pick('')}>
              Idle (standing)
            </button>
          </li>
        )}
        {shown.map((a) => (
          <li key={a.id}>
            <button className={id === a.id ? 'on' : ''} onClick={() => pick(a.id)} title={a.label}>
              {isFixed(a) && <span className="ok">✎ </span>}
              {pretty(a.label)}
              {a.rig && <small className="muted"> · {lender(a.rig)}</small>}
            </button>
          </li>
        ))}
        {ordered.length === 0 && <li className="muted">No animation matches.</li>}
        {ordered.length > SHOWN && <li className="muted">{ordered.length - SHOWN} more: search to narrow it down.</li>}
      </ul>
      <div className="anim-now">
        <strong>{id ? pretty(label) : 'Idle (standing)'}</strong>
        {busy && <span className="muted"> · loading…</span>}
      </div>
      {error && <small className="err">{error}</small>}

      {race && project && (
        <div className="anim-fix">
          <h3>
            Correct it for {race.displayName} <Experimental />
          </h3>
          {!id ? (
            <small className="muted">Pick an animation above to correct it. The idle stance is not changed here.</small>
          ) : (
            <>
              <small className="muted">
                How far each part goes: 0% is its rest position, 100% is where the animation puts it. Only this animation
                changes, and only for {race.displayName}.
              </small>
              <div className="anim-sliders">
                {groups.map((g) => {
                  const v = amounts[g.key] ?? 100
                  return (
                    <label key={g.key}>
                      <span>{g.label}</span>
                      <input
                        type="range"
                        min={0}
                        max={150}
                        step={5}
                        value={v}
                        onDoubleClick={() => setAmounts({ ...amounts, [g.key]: 100 })}
                        onChange={(e) => {
                          setSaved(false)
                          setAmounts({ ...amounts, [g.key]: Number(e.target.value) })
                        }}
                      />
                      <span className={v === 100 ? 'muted' : 'changed'}>{v}%</span>
                    </label>
                  )
                })}
              </div>
              <div className="row">
                <button
                  className="btn primary"
                  disabled={!changed || fixText(amounts) === ''}
                  onClick={() =>
                    void save([...fixes.filter((f) => f.animation !== id), { id: mine?.id ?? '', animation: id, label: pretty(label), amounts }])
                  }
                >
                  Save for {race.displayName}
                </button>
                <button
                  className="btn"
                  disabled={fixText(amounts) === '' && !mine}
                  onClick={() => {
                    setAmounts({})
                    if (mine) void save(fixes.filter((f) => f.animation !== id))
                  }}
                >
                  Back to the game's
                </button>
              </div>
              {saved && !changed && <small className="ok">Saved. It goes into the mod with the next build.</small>}
              {mine && !saved && !changed && <small className="muted">This animation is corrected for {race.displayName}.</small>}
            </>
          )}
        </div>
      )}
    </div>
  )
}
