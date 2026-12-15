import { useEffect, useState } from 'react'
import { api } from './api'
import type { Catalog, ClassLevel, GameClass, GameDye, GearBase, ModClass, ModDye, ModFeat, ModGear, ModProject, ModSpell, ModTrait, PassiveInfo, SpawnOptions, SpellBase } from './api'
import { DAMAGE_TYPES, GodsEditor, RARITIES, TraitEffectAdder, TraitsEditor, splitBoosts, useAsync } from './App'
import { ModKindSections } from './Installed'

/* Everything a mod can add that needs no model: gear with a game item's look, spells, feats, traits, gods. */

const GEAR_KINDS: { kind: string; label: string; hint: string }[] = [
  { kind: 'ring', label: 'Ring', hint: 'Finger slot' },
  { kind: 'amulet', label: 'Amulet', hint: 'Neck slot' },
  { kind: 'weapon', label: 'Weapon', hint: 'Swords, bows, staves…' },
  { kind: 'shield', label: 'Shield', hint: 'Off hand' },
  { kind: 'armor', label: 'Armour', hint: 'Body armour' },
  { kind: 'helmet', label: 'Helmet', hint: 'Head slot' },
  { kind: 'gloves', label: 'Gloves', hint: 'Hand slot' },
  { kind: 'boots', label: 'Boots', hint: 'Foot slot' },
  { kind: 'cloak', label: 'Cloak', hint: 'Back slot' },
  { kind: 'clothes', label: 'Camp clothes', hint: 'Worn at camp' },
  { kind: 'shoes', label: 'Camp shoes', hint: 'Worn at camp' },
  { kind: 'instrument', label: 'Instrument', hint: 'Lutes, flutes…' },
]

const gearLabel = (kind: string) => GEAR_KINDS.find((k) => k.kind === kind)?.label ?? kind

function GameIcon(props: { icon?: string | null }) {
  const [broken, setBroken] = useState(false)
  if (!props.icon || broken) return <span className="race-badge">·</span>
  return <img src={'/api/game/icon/' + encodeURIComponent(props.icon)} alt="" width={32} height={32} onError={() => setBroken(true)} />
}

/** Search box over a list fetched from the game data; a click picks an entry. */
function GamePicker<T>(props: {
  placeholder: string
  search: (q: string) => Promise<T[]>
  render: (entry: T) => { key: string; icon?: string | null; title: string; detail: string }
  onPick: (entry: T) => void
  onClose: () => void
}) {
  const [q, setQ] = useState('')
  const [found, setFound] = useState<T[] | null>(null)
  const [error, setError] = useState<string | null>(null)
  useEffect(() => {
    let cancelled = false
    const timer = window.setTimeout(() => {
      props
        .search(q)
        .then((list) => !cancelled && setFound(list))
        .catch((e) => !cancelled && setError(e instanceof Error ? e.message : String(e)))
    }, 250)
    return () => {
      cancelled = true
      window.clearTimeout(timer)
    }
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [q])
  return (
    <div className="modal-back" onClick={props.onClose}>
      <div className="modal wide" onClick={(e) => e.stopPropagation()}>
        <div className="row">
          <input autoFocus value={q} onChange={(e) => setQ(e.target.value)} placeholder={props.placeholder} style={{ flex: 1 }} />
          <button className="btn" onClick={props.onClose}>
            Close
          </button>
        </div>
        {error && <p className="err">{error}</p>}
        {!found && !error && <p className="muted">Reading the game data…</p>}
        {found && found.length === 0 && <p className="muted">Nothing found.</p>}
        <ul className="plain-list" style={{ maxHeight: '60vh', overflowY: 'auto' }}>
          {(found ?? []).map((entry) => {
            const r = props.render(entry)
            return (
              <li key={r.key}>
                <button className="item-tab" style={{ width: '100%' }} onClick={() => props.onPick(entry)}>
                  <GameIcon icon={r.icon} />
                  <span>
                    <strong>{r.title}</strong>
                    <small>{r.detail}</small>
                  </span>
                </button>
              </li>
            )
          })}
        </ul>
      </div>
    </div>
  )
}

/** Effects and passives of an item, a feat…: the same building blocks a trait has. */
export function PowersEditor(props: {
  project: ModProject
  boosts: string
  passives: string[]
  what: string
  onChange: (patch: { boosts?: string; passives?: string[] }) => void
}) {
  const { project, boosts, passives } = props
  const traits = project.traits ?? []
  const [picking, setPicking] = useState(false)
  const [known, setKnown] = useState<Record<string, PassiveInfo>>({})
  const foreign = passives.filter((p) => !traits.some((t) => t.statName === p))
  const foreignKey = foreign.join(',')
  useEffect(() => {
    const missing = foreign.filter((p) => !known[p])
    if (missing.length === 0) return
    api
      .describePassives(missing)
      .then((list) => setKnown((k) => ({ ...k, ...Object.fromEntries(list.map((p) => [p.name, p])) })))
      .catch(() => undefined)
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [foreignKey])
  const toggle = (name: string) =>
    props.onChange({ passives: passives.includes(name) ? passives.filter((p) => p !== name) : [...passives, name] })
  return (
    <div className="field">
      <span>Powers</span>
      <small className="muted">What {props.what} does. Add effects one at a time; each line is one effect.</small>
      <ul className="plain-list">
        {splitBoosts(boosts).length === 0 && passives.length === 0 && <li className="muted">None yet</li>}
        {splitBoosts(boosts).map((b, x) => (
          <li key={x} className="row">
            <code style={{ flex: 1 }}>{describeBoost(b, project)}</code>
            <button className="btn" onClick={() => props.onChange({ boosts: splitBoosts(boosts).filter((_, y) => y !== x).join(';') })}>
              Remove
            </button>
          </li>
        ))}
        {foreign.map((p) => (
          <li key={p} className="row">
            <span style={{ flex: 1 }}>
              <strong>{known[p]?.displayName ?? p}</strong> <small className="muted">game passive · {known[p]?.description ?? ''}</small>
            </span>
            <button className="btn" onClick={() => toggle(p)}>
              Remove
            </button>
          </li>
        ))}
      </ul>
      <TraitEffectAdder spells={project.spells ?? []} onAdd={(b) => props.onChange({ boosts: [...splitBoosts(boosts), b].join(';') })} />
      {traits.length > 0 && (
        <div className="row" style={{ flexWrap: 'wrap' }}>
          <small className="muted">Traits of this mod:</small>
          {traits
            .filter((t) => t.statName)
            .map((t) => (
              <label key={t.id} className="inline">
                <input type="checkbox" checked={passives.includes(t.statName!)} onChange={() => toggle(t.statName!)} /> {t.displayName}
              </label>
            ))}
        </div>
      )}
      <div className="row">
        <button className="btn" onClick={() => setPicking(true)}>
          + Add one of the game's passives
        </button>
      </div>
      <details>
        <summary className="muted">Type effects in the game's own notation</summary>
        <input value={boosts} onChange={(e) => props.onChange({ boosts: e.target.value })} spellCheck={false} style={{ width: '100%' }} />
      </details>
      {picking && (
        <GamePicker<PassiveInfo>
          placeholder="Search the game's passives (e.g. savage attacker, darkvision)"
          search={(q) => api.findPassives(q)}
          render={(p) => ({ key: p.name, title: p.displayName, detail: p.name + (p.description ? ' · ' + p.description.slice(0, 140) : '') })}
          onPick={(p) => {
            if (!passives.includes(p.name)) props.onChange({ passives: [...passives, p.name] })
            setKnown((k) => ({ ...k, [p.name]: p }))
            setPicking(false)
          }}
          onClose={() => setPicking(false)}
        />
      )}
    </div>
  )
}

/** A spell of this mod is shown by its name instead of its internal one. */
function describeBoost(boost: string, project: ModProject) {
  const m = /^UnlockSpell\((\w+)\)$/.exec(boost)
  const spell = m ? (project.spells ?? []).find((s) => s.statName === m[1]) : undefined
  return spell ? 'Grants the spell “' + spell.displayName + '”' : boost
}

/** Shared shape of the list editors: local edits, one Save button. */
function useListEditor<T>(saved: T[], save: (list: T[]) => Promise<ModProject>, onProject: (p: ModProject) => void) {
  const [list, setList] = useState<T[]>(saved)
  const { busy, error, run } = useAsync()
  const savedKey = JSON.stringify(saved)
  useEffect(() => {
    setList(JSON.parse(savedKey))
  }, [savedKey])
  const dirty = JSON.stringify(list) !== savedKey
  const commit = async (next: T[]) => {
    const p = await run(() => save(next))
    if (p) onProject(p)
  }
  const change = (index: number, patch: Partial<T>) => setList(list.map((x, i) => (i === index ? { ...x, ...patch } : x)))
  return { list, setList, busy, error, dirty, commit, change }
}

function SaveRow(props: { busy: boolean; dirty: boolean; error: string | null; label: string; onSave: () => void }) {
  return (
    <>
      <div className="row">
        <button className="btn primary" disabled={props.busy || !props.dirty} onClick={props.onSave}>
          {props.label}
        </button>
        {props.dirty && <span className="warn-text">Unsaved changes</span>}
      </div>
      {props.error && <small className="err">{props.error}</small>}
    </>
  )
}

const DICE = ['1d4', '1d6', '1d8', '1d10', '1d12', '2d4', '2d6', '2d8', '2d10', '3d6', '3d8', '4d6', '4d8', '6d6', '8d6']

function DamageFields(props: { damage: string; damageType: string; keep: string; onChange: (patch: { damage?: string; damageType?: string }) => void }) {
  return (
    <div className="row" style={{ flexWrap: 'wrap' }}>
      <label className="inline">
        Damage
        <select value={props.damage} onChange={(e) => props.onChange({ damage: e.target.value })}>
          <option value="">{props.keep}</option>
          {DICE.map((d) => (
            <option key={d} value={d}>
              {d}
            </option>
          ))}
        </select>
      </label>
      <label className="inline">
        Type
        <select value={props.damageType} onChange={(e) => props.onChange({ damageType: e.target.value })}>
          <option value="">{props.keep}</option>
          {DAMAGE_TYPES.map((d) => (
            <option key={d} value={d}>
              {d}
            </option>
          ))}
        </select>
      </label>
    </div>
  )
}

/* ---------- gear ---------- */

const newSpawn = (): SpawnOptions => ({ tutorialChest: true, vendors: [], debugSpell: true })

const TAKES_MODEL = ['weapon', 'shield', 'instrument']

function GearEditor(props: {
  project: ModProject
  catalog: Catalog | null
  onProject: (p: ModProject) => void
  onOpenModel: (p: ModProject, modelItemId: string) => void
}) {
  const { project } = props
  const model = useAsync()
  const openModel = async (g: ModGear) => {
    if (g.modelItemId && project.items.some((i) => i.id === g.modelItemId)) {
      props.onOpenModel(project, g.modelItemId)
      return
    }
    const p = await model.run(() => api.addGearModel(project.id, g.id))
    const id = p?.gear?.find((x) => x.id === g.id)?.modelItemId
    if (p && id) props.onOpenModel(p, id)
  }
  const removeModel = async (g: ModGear) => {
    if (!window.confirm('Remove your own model from “' + g.displayName + '”? It will look like the game item again.')) return
    const p = await model.run(() => api.removeGearModel(project.id, g.id))
    if (p) props.onProject(p)
  }
  const e = useListEditor<ModGear>(project.gear ?? [], (l) => api.saveGear(project.id, l), props.onProject)
  const [open, setOpen] = useState<number | null>(null)
  const [picking, setPicking] = useState<number | null>(null)
  const add = (kind: string) => {
    e.setList([
      ...e.list,
      {
        id: '', kind, displayName: 'New ' + gearLabel(kind), description: '', rarity: 'Uncommon', price: null, baseStat: '', baseName: '',
        keepBasePowers: false, boosts: '', passives: [], damage: '', damageType: '', enchantment: 0, armorClass: null, spawn: newSpawn(),
      },
    ])
    setOpen(e.list.length)
    setPicking(e.list.length)
  }
  return (
    <div className="field">
      <small className="muted">
        A new item that looks like one of the game's own, with its own name, description and powers. No model or Blender
        needed. Pick a kind to add one.
      </small>
      <div className="kind-grid" style={{ gridTemplateColumns: 'repeat(3, 1fr)' }}>
        {GEAR_KINDS.map((k) => (
          <button key={k.kind} className="kind-card" disabled={e.busy} onClick={() => add(k.kind)}>
            <strong>{k.label}</strong>
            <small>{k.hint}</small>
          </button>
        ))}
      </div>
      <ul className="plain-list">
        {e.list.length === 0 && <li className="muted">None yet</li>}
        {e.list.map((g, i) => {
          const spawn = g.spawn ?? newSpawn()
          const setSpawn = (patch: Partial<SpawnOptions>) => e.change(i, { spawn: { ...spawn, ...patch } })
          return (
            <li key={g.id || 'new' + i}>
              <div className="row">
                <button className="item-tab" style={{ flex: 1 }} onClick={() => setOpen(open === i ? null : i)}>
                  <GameIcon icon={g.baseIcon} />
                  <span>
                    <strong>{g.displayName}</strong>
                    <small>
                      {gearLabel(g.kind)} ·{' '}
                      {g.imported ? 'came with the mod' : g.baseStat ? 'looks like ' + (g.baseName || g.baseStat) : 'no look picked yet'}
                    </small>
                  </span>
                </button>
                <button className="btn" disabled={e.busy} onClick={() => e.commit(e.list.filter((_, x) => x !== i))}>
                  Remove
                </button>
              </div>
              {open === i && (
                <>
                  {g.imported ? (
                    <small className="muted">
                      This item came with the mod. What you change here is written into the mod's own files when you build; its
                      model and icon stay the mod's own.
                    </small>
                  ) : (
                    <div className="row">
                      <button className="btn" onClick={() => setPicking(i)}>
                        {g.baseStat ? 'Change the look…' : 'Pick the game item it looks like…'}
                      </button>
                      {!g.baseStat && <span className="warn-text">Needed before the item can be built</span>}
                    </div>
                  )}
                  {!g.imported && TAKES_MODEL.includes(g.kind) && (
                    <div className="field">
                      <span>Model</span>
                      {(() => {
                        const modelItem = g.modelItemId ? project.items.find((x) => x.id === g.modelItemId) : undefined
                        const received = !!modelItem && Object.keys(modelItem.fits ?? {}).length > 0
                        return (
                          <>
                            <small className="muted">
                              {received
                                ? 'Uses your own model.'
                                : modelItem
                                  ? 'Your own model has not come back from Blender yet; until it does, the item looks like the game item.'
                                  : 'Uses the game item\'s model. You can give it one of your own, made or imported in Blender.'}
                            </small>
                            <div className="row">
                              <button
                                className="btn"
                                disabled={model.busy || e.dirty || !g.id || !g.baseStat}
                                onClick={() => openModel(g)}
                                title={e.dirty || !g.id ? 'Save the items first' : !g.baseStat ? 'Pick the look first' : ''}
                              >
                                {modelItem ? 'Open my model…' : 'Make my own model…'}
                              </button>
                              {modelItem && (
                                <button className="btn" disabled={model.busy} onClick={() => removeModel(g)}>
                                  Use the game item's model
                                </button>
                              )}
                              {(e.dirty || !g.id) && <small className="muted">Save the items first.</small>}
                            </div>
                            {model.error && <small className="err">{model.error}</small>}
                          </>
                        )
                      })()}
                    </div>
                  )}
                  <label className="field">
                    <span>Name</span>
                    <input value={g.displayName} maxLength={60} onChange={(ev) => e.change(i, { displayName: ev.target.value })} />
                  </label>
                  <label className="field">
                    <span>Description</span>
                    <textarea value={g.description} rows={3} maxLength={500} onChange={(ev) => e.change(i, { description: ev.target.value })} />
                  </label>
                  <div className="row" style={{ flexWrap: 'wrap' }}>
                    <label className="inline">
                      Rarity
                      <select value={g.rarity} onChange={(ev) => e.change(i, { rarity: ev.target.value })}>
                        {RARITIES.map((r) => (
                          <option key={r} value={r}>
                            {r === 'VeryRare' ? 'Very Rare' : r}
                          </option>
                        ))}
                      </select>
                    </label>
                    <label className="inline">
                      Price (gold)
                      <input
                        type="number"
                        min={0}
                        style={{ width: 110 }}
                        value={g.price ?? ''}
                        placeholder="by rarity"
                        onChange={(ev) => e.change(i, { price: Number(ev.target.value) > 0 ? Math.floor(Number(ev.target.value)) : null })}
                      />
                    </label>
                    {g.kind !== 'weapon' && ['armor', 'shield', 'helmet', 'gloves', 'boots'].includes(g.kind) && (
                      <label className="inline">
                        Armour class
                        <input
                          type="number"
                          min={1}
                          max={30}
                          style={{ width: 80 }}
                          value={g.armorClass ?? ''}
                          placeholder="same"
                          onChange={(ev) => e.change(i, { armorClass: Number(ev.target.value) > 0 ? Math.floor(Number(ev.target.value)) : null })}
                        />
                      </label>
                    )}
                  </div>
                  {g.kind === 'weapon' && (
                    <>
                      <DamageFields damage={g.damage} damageType={g.damageType} keep="Same as the game weapon" onChange={(patch) => e.change(i, patch)} />
                      <label className="inline">
                        Magic bonus
                        <select value={g.enchantment} onChange={(ev) => e.change(i, { enchantment: Number(ev.target.value) })}>
                          <option value={0}>None</option>
                          <option value={1}>+1 to hit and damage</option>
                          <option value={2}>+2 to hit and damage</option>
                          <option value={3}>+3 to hit and damage</option>
                        </select>
                      </label>
                    </>
                  )}
                  <label className="option compact" style={g.imported ? { display: 'none' } : undefined}>
                    <input type="checkbox" checked={g.keepBasePowers} onChange={(ev) => e.change(i, { keepBasePowers: ev.target.checked })} />
                    <span>
                      <strong>Keep what the game item does</strong>
                      <small>On: its own powers stay and yours are added. Off: only the powers below.</small>
                    </span>
                  </label>
                  <PowersEditor project={project} boosts={g.boosts} passives={g.passives} what="the item, while worn or held," onChange={(patch) => e.change(i, patch)} />
                  <div className="field">
                    <span>Where to find it</span>
                    <label className="option compact">
                      <input type="checkbox" checked={spawn.debugSpell} onChange={(ev) => setSpawn({ debugSpell: ev.target.checked })} />
                      <span>
                        <strong>Debug spawn</strong>
                        <small>The “Mod Maker: Spawn Test Items” action hands it over. Turn off before publishing.</small>
                      </span>
                    </label>
                    <label className="option compact">
                      <input type="checkbox" checked={spawn.tutorialChest} onChange={(ev) => setSpawn({ tutorialChest: ev.target.checked })} />
                      <span>
                        <strong>Tutorial chest</strong>
                        <small>In the chest on the Nautiloid (new game).</small>
                      </span>
                    </label>
                    <details>
                      <summary className="muted">Traders ({spawn.vendors.length} picked)</summary>
                      {(props.catalog?.vendors ?? []).map((v) => (
                        <label key={v.table} className="option compact">
                          <input
                            type="checkbox"
                            checked={spawn.vendors.includes(v.table)}
                            onChange={() =>
                              setSpawn({ vendors: spawn.vendors.includes(v.table) ? spawn.vendors.filter((x) => x !== v.table) : [...spawn.vendors, v.table] })
                            }
                          />
                          <span>
                            <strong>{v.label}</strong>
                            <small>{v.act}</small>
                          </span>
                        </label>
                      ))}
                    </details>
                  </div>
                  {g.statName && (
                    <small className="muted">
                      In the game's files: <code>{g.statName}</code>
                    </small>
                  )}
                </>
              )}
            </li>
          )
        })}
      </ul>
      <SaveRow busy={e.busy} dirty={e.dirty} error={e.error} label="Save items" onSave={() => e.commit(e.list)} />
      {picking !== null && e.list[picking] && (
        <GamePicker<GearBase>
          placeholder={'Search the game for a ' + gearLabel(e.list[picking].kind).toLowerCase() + ' to copy the look of'}
          search={(q) => api.findGear(e.list[picking].kind, q)}
          render={(b) => ({
            key: b.stat,
            icon: b.icon,
            title: b.name,
            detail: [b.rarity, b.damage && b.damage + ' ' + b.damageType, b.armorClass && 'AC ' + b.armorClass, b.powers && 'has powers of its own', b.stat]
              .filter(Boolean)
              .join(' · '),
          })}
          onPick={(b) => {
            e.change(picking, { baseStat: b.stat, baseName: b.name, baseIcon: b.icon })
            setPicking(null)
          }}
          onClose={() => setPicking(null)}
        />
      )}
    </div>
  )
}

/* ---------- spells ---------- */

const COOLDOWNS = [
  ['keep', 'Same as the game spell'],
  ['none', 'No limit'],
  ['OncePerTurn', 'Once per turn'],
  ['OncePerCombat', 'Once per fight'],
  ['OncePerShortRest', 'Once per short rest'],
  ['OncePerRest', 'Once per long rest'],
]
const COSTS = [
  ['keep', 'Same as the game spell'],
  ['action', 'An action'],
  ['bonus', 'A bonus action'],
  ['free', 'Nothing (free)'],
]

function SpellsEditor(props: { project: ModProject; onProject: (p: ModProject) => void }) {
  const { project } = props
  const e = useListEditor<ModSpell>(project.spells ?? [], (l) => api.saveSpells(project.id, l), props.onProject)
  const [open, setOpen] = useState<number | null>(null)
  const [picking, setPicking] = useState<number | null>(null)
  return (
    <div className="field">
      <small className="muted">
        A spell or action made from one of the game's: it keeps that spell's animation, effects and sound, and gets its
        own name, description and the changes you choose. A character gets it from a trait, a feat or an item: add the
        effect “Grants a spell of this mod” there.
      </small>
      <ul className="plain-list">
        {e.list.length === 0 && <li className="muted">None yet</li>}
        {e.list.map((s, i) => (
          <li key={s.id || 'new' + i}>
            <div className="row">
              <button className="item-tab" style={{ flex: 1 }} onClick={() => setOpen(open === i ? null : i)}>
                <GameIcon icon={s.baseIcon} />
                <span>
                  <strong>{s.displayName}</strong>
                  <small>
                    {s.imported
                      ? 'came with the mod' + (s.baseName && s.baseName !== 'its own definition' ? ' · based on ' + s.baseName : '')
                      : s.baseSpell
                        ? 'made from ' + (s.baseName || s.baseSpell)
                        : 'no game spell picked yet'}
                  </small>
                </span>
              </button>
              <button className="btn" disabled={e.busy} onClick={() => e.commit(e.list.filter((_, x) => x !== i))}>
                Remove
              </button>
            </div>
            {open === i && (
              <>
                {s.imported ? (
                  <small className="muted">
                    This spell came with the mod. What you change here is written into the mod's own files when you build;
                    “Same as the game spell” below means “as the mod has it”.
                  </small>
                ) : (
                  <div className="row">
                    <button className="btn" disabled={!!s.statName} onClick={() => setPicking(i)}>
                      {s.baseSpell ? 'Change the game spell…' : 'Pick the game spell it is made from…'}
                    </button>
                    {!s.baseSpell && <span className="warn-text">Needed before the spell can be built</span>}
                    {s.statName && <small className="muted">Fixed once saved; remove the spell and add a new one to change it.</small>}
                  </div>
                )}
                <label className="field">
                  <span>Name</span>
                  <input value={s.displayName} maxLength={60} onChange={(ev) => e.change(i, { displayName: ev.target.value })} />
                </label>
                <label className="field">
                  <span>Description</span>
                  <textarea value={s.description} rows={3} maxLength={600} onChange={(ev) => e.change(i, { description: ev.target.value })} />
                </label>
                <div className="row" style={{ flexWrap: 'wrap' }}>
                  <label className="inline">
                    Costs
                    <select value={s.cost} onChange={(ev) => e.change(i, { cost: ev.target.value })}>
                      {COSTS.map(([v, l]) => (
                        <option key={v} value={v}>
                          {l}
                        </option>
                      ))}
                    </select>
                  </label>
                  <label className="inline">
                    How often
                    <select value={s.cooldown} onChange={(ev) => e.change(i, { cooldown: ev.target.value })}>
                      {COOLDOWNS.map(([v, l]) => (
                        <option key={v} value={v}>
                          {l}
                        </option>
                      ))}
                    </select>
                  </label>
                  <label className="inline">
                    Range (m)
                    <input
                      type="number"
                      min={0}
                      max={100}
                      step={1.5}
                      style={{ width: 80 }}
                      value={s.range ?? ''}
                      placeholder="same"
                      onChange={(ev) => e.change(i, { range: Number(ev.target.value) > 0 ? Number(ev.target.value) : null })}
                    />
                  </label>
                </div>
                <label className="option compact">
                  <input type="checkbox" checked={s.noSpellSlot} onChange={(ev) => e.change(i, { noSpellSlot: ev.target.checked })} />
                  <span>
                    <strong>Uses no spell slot</strong>
                    <small>Cast as often as “How often” allows, without spending a slot.</small>
                  </span>
                </label>
                <DamageFields damage={s.damage} damageType={s.damageType} keep="Same as the game spell" onChange={(patch) => e.change(i, patch)} />
                {s.statName && (
                  <small className="muted">
                    In the game's files: <code>{s.statName}</code>
                  </small>
                )}
              </>
            )}
          </li>
        ))}
      </ul>
      <div className="row">
        <button
          className="btn"
          disabled={e.busy}
          onClick={() => {
            e.setList([
              ...e.list,
              { id: '', displayName: 'New Spell', description: '', baseSpell: '', baseName: '', cooldown: 'keep', cost: 'keep', noSpellSlot: false, damage: '', damageType: '', range: null },
            ])
            setOpen(e.list.length)
            setPicking(e.list.length)
          }}
        >
          + Add a spell
        </button>
      </div>
      <SaveRow busy={e.busy} dirty={e.dirty} error={e.error} label="Save spells" onSave={() => e.commit(e.list)} />
      {picking !== null && e.list[picking] && (
        <GamePicker<SpellBase>
          placeholder="Search the game's spells and actions (e.g. fire bolt, misty step, cleave)"
          search={(q) => api.findSpells(q)}
          render={(b) => ({
            key: b.stat,
            icon: b.icon,
            title: b.name,
            detail: [b.level && b.level !== '0' ? 'level ' + b.level : b.level === '0' ? 'cantrip' : '', b.type, b.stat, b.description.slice(0, 110)]
              .filter(Boolean)
              .join(' · '),
          })}
          onPick={(b) => {
            const current = e.list[picking]
            e.change(picking, {
              baseSpell: b.stat,
              baseName: b.name,
              baseIcon: b.icon,
              displayName: current.displayName === 'New Spell' ? b.name + ' (custom)' : current.displayName,
              description: current.description || b.description,
            })
            setPicking(null)
          }}
          onClose={() => setPicking(null)}
        />
      )}
    </div>
  )
}

/* ---------- feats ---------- */

function FeatsEditor(props: { project: ModProject; onProject: (p: ModProject) => void }) {
  const { project } = props
  const e = useListEditor<ModFeat>(project.feats ?? [], (l) => api.saveFeats(project.id, l), props.onProject)
  return (
    <div className="field">
      <small className="muted">
        A feat is offered to every character at the levels the game gives a feat (4, 8, 12…), next to the game's own.
      </small>
      <ul className="plain-list">
        {e.list.length === 0 && <li className="muted">None yet</li>}
        {e.list.map((x, i) => (
          <li key={x.id || 'new' + i}>
            <div className="row">
              <input value={x.displayName} maxLength={40} placeholder="Name of the feat" style={{ flex: 1 }} onChange={(ev) => e.change(i, { displayName: ev.target.value })} />
              <button className="btn" disabled={e.busy} onClick={() => e.commit(e.list.filter((_, y) => y !== i))}>
                Remove
              </button>
            </div>
            <textarea value={x.description} rows={2} maxLength={600} placeholder="What the game says this feat does" onChange={(ev) => e.change(i, { description: ev.target.value })} />
            <label className="inline">
              <input type="checkbox" checked={x.repeatable} onChange={(ev) => e.change(i, { repeatable: ev.target.checked })} /> Can be taken more than once
            </label>
            <PowersEditor project={project} boosts={x.boosts} passives={x.passives} what="the feat" onChange={(patch) => e.change(i, patch)} />
          </li>
        ))}
      </ul>
      <div className="row">
        <button
          className="btn"
          disabled={e.busy}
          onClick={() => e.setList([...e.list, { id: '', displayName: 'New Feat', description: '', boosts: '', passives: [], repeatable: false }])}
        >
          + Add a feat
        </button>
      </div>
      <SaveRow busy={e.busy} dirty={e.dirty} error={e.error} label="Save feats" onSave={() => e.commit(e.list)} />
    </div>
  )
}

/* ---------- dyes ---------- */

// The game stores colours as light amounts; a colour picker works in screen values.
const toHex = (c: number[] | undefined) =>
  '#' + (c ?? [0.5, 0.5, 0.5]).map((v) => Math.round(Math.pow(Math.min(1, Math.max(0, v)), 1 / 2.2) * 255).toString(16).padStart(2, '0')).join('')
const toLinear = (h: string) => [1, 3, 5].map((i) => Math.pow(parseInt(h.slice(i, i + 2), 16) / 255, 2.2))
const shade = (c: number[], by: number) => c.map((v) => Math.min(1, Math.max(0, v * by)))

const DYE_GROUPS: { title: string; hint: string; slots: [string, string][] }[] = [
  { title: 'Cloth', hint: 'Fabric: robes, shirts, padding', slots: [['Cloth_Primary', 'Main'], ['Cloth_Secondary', 'Second'], ['Cloth_Tertiary', 'Third']] },
  { title: 'Leather', hint: 'Straps, belts, leather armour', slots: [['Leather_Primary', 'Main'], ['Leather_Secondary', 'Second'], ['Leather_Tertiary', 'Third']] },
  { title: 'Metal', hint: 'Plates, buckles, studs', slots: [['Metal_Primary', 'Main'], ['Metal_Secondary', 'Second'], ['Metal_Tertiary', 'Third']] },
  { title: 'Other', hint: 'Used by some items only: trims, gems, glow', slots: [['Color_01', 'Colour 1'], ['Color_02', 'Colour 2'], ['Color_03', 'Colour 3'], ['Accent_Color', 'Accent'], ['Custom_1', 'Custom 1'], ['Custom_2', 'Custom 2']] },
]

function SpawnFields(props: { spawn: SpawnOptions; catalog: Catalog | null; onChange: (s: SpawnOptions) => void }) {
  const { spawn } = props
  const set = (patch: Partial<SpawnOptions>) => props.onChange({ ...spawn, ...patch })
  return (
    <div className="field">
      <span>Where to find it</span>
      <label className="option compact">
        <input type="checkbox" checked={spawn.debugSpell} onChange={(ev) => set({ debugSpell: ev.target.checked })} />
        <span>
          <strong>Debug spawn</strong>
          <small>The “Mod Maker: Spawn Test Items” action hands it over. Turn off before publishing.</small>
        </span>
      </label>
      <label className="option compact">
        <input type="checkbox" checked={spawn.tutorialChest} onChange={(ev) => set({ tutorialChest: ev.target.checked })} />
        <span>
          <strong>Tutorial chest</strong>
          <small>In the chest on the Nautiloid (new game).</small>
        </span>
      </label>
      <details>
        <summary className="muted">Traders ({spawn.vendors.length} picked)</summary>
        {(props.catalog?.vendors ?? []).map((v) => (
          <label key={v.table} className="option compact">
            <input
              type="checkbox"
              checked={spawn.vendors.includes(v.table)}
              onChange={() => set({ vendors: spawn.vendors.includes(v.table) ? spawn.vendors.filter((x) => x !== v.table) : [...spawn.vendors, v.table] })}
            />
            <span>
              <strong>{v.label}</strong>
              <small>{v.act}</small>
            </span>
          </label>
        ))}
      </details>
    </div>
  )
}

function DyesEditor(props: { project: ModProject; catalog: Catalog | null; onProject: (p: ModProject) => void }) {
  const { project } = props
  const e = useListEditor<ModDye>(project.dyes ?? [], (l) => api.saveDyes(project.id, l), props.onProject)
  const [open, setOpen] = useState<number | null>(null)
  const [picking, setPicking] = useState<number | null>(null)
  const [quick, setQuick] = useState('#3366cc')
  const setColor = (i: number, slot: string, rgb: number[]) => e.change(i, { colors: { ...e.list[i].colors, [slot]: rgb } })
  // One colour for everything: the main of each material, with darker seconds and thirds, as the game's plain dyes are.
  const fill = (i: number) => {
    const c = toLinear(quick)
    const colors = { ...e.list[i].colors }
    for (const material of ['Cloth', 'Leather', 'Metal']) {
      colors[material + '_Primary'] = c
      colors[material + '_Secondary'] = shade(c, 0.4)
      colors[material + '_Tertiary'] = shade(c, 0.15)
    }
    colors.Color_01 = c
    colors.Color_02 = shade(c, 0.4)
    colors.Color_03 = shade(c, 0.15)
    colors.Accent_Color = shade(c, 0.4)
    e.change(i, { colors })
  }
  return (
    <div className="field">
      <small className="muted">
        A dye bottle that recolours the game's clothing and armour. It starts from one of the game's dyes (its bottle
        and its colours); then you set the colours for cloth, leather and metal. It also recolours outfits made in
        this mod whose materials are set as a dye area (Preview step, Materials).
      </small>
      <ul className="plain-list">
        {e.list.length === 0 && <li className="muted">None yet</li>}
        {e.list.map((d, i) => (
          <li key={d.id || 'new' + i}>
            <div className="row">
              <button className="item-tab" style={{ flex: 1 }} onClick={() => setOpen(open === i ? null : i)}>
                <GameIcon icon={d.baseIcon} />
                <span>
                  <strong>{d.displayName}</strong>
                  <small>{d.baseStat ? 'bottle of ' + (d.baseName || d.baseStat) : 'no game dye picked yet'}</small>
                </span>
                <span style={{ display: 'flex', gap: 2, marginLeft: 'auto' }}>
                  {['Cloth_Primary', 'Leather_Primary', 'Metal_Primary'].map((s) => (
                    <span key={s} style={{ width: 16, height: 16, borderRadius: 3, background: toHex(d.colors[s]), border: '1px solid #0006' }} />
                  ))}
                </span>
              </button>
              <button className="btn" disabled={e.busy} onClick={() => e.commit(e.list.filter((_, x) => x !== i))}>
                Remove
              </button>
            </div>
            {open === i && (
              <>
                <div className="row">
                  <button className="btn" onClick={() => setPicking(i)}>
                    {d.baseStat ? 'Start again from another game dye…' : 'Pick the game dye to start from…'}
                  </button>
                  {!d.baseStat && <span className="warn-text">Needed before the dye can be built</span>}
                </div>
                <label className="field">
                  <span>Name</span>
                  <input value={d.displayName} maxLength={60} onChange={(ev) => e.change(i, { displayName: ev.target.value })} />
                </label>
                <label className="field">
                  <span>Description</span>
                  <textarea value={d.description} rows={2} maxLength={400} onChange={(ev) => e.change(i, { description: ev.target.value })} />
                </label>
                <label className="inline">
                  Rarity
                  <select value={d.rarity} onChange={(ev) => e.change(i, { rarity: ev.target.value })}>
                    <option value="Uncommon">Uncommon</option>
                    <option value="Rare">Rare</option>
                    <option value="VeryRare">Very Rare</option>
                  </select>
                </label>
                {d.baseStat && (
                  <div className="field">
                    <span>Colours</span>
                    <div className="row" style={{ flexWrap: 'wrap' }}>
                      <input type="color" value={quick} style={{ width: 56, height: 32, padding: 2, flex: 'none' }} onChange={(ev) => setQuick(ev.target.value)} />
                      <button className="btn" onClick={() => fill(i)}>
                        Use this colour for everything
                      </button>
                      <small className="muted">Sets every main colour, with darker seconds and thirds. Fine-tune below.</small>
                    </div>
                    {DYE_GROUPS.map((g) => (
                      <div key={g.title} className="row" style={{ flexWrap: 'wrap', alignItems: 'center' }}>
                        <span style={{ width: 150 }}>
                          <strong>{g.title}</strong>
                          <small className="muted" style={{ display: 'block' }}>
                            {g.hint}
                          </small>
                        </span>
                        {g.slots
                          .filter(([slot]) => d.colors[slot])
                          .map(([slot, label]) => (
                            <label key={slot} className="inline" title={slot}>
                              {label}
                              <input type="color" value={toHex(d.colors[slot])} onChange={(ev) => setColor(i, slot, toLinear(ev.target.value))} />
                            </label>
                          ))}
                      </div>
                    ))}
                  </div>
                )}
                <SpawnFields spawn={d.spawn ?? newSpawn()} catalog={props.catalog} onChange={(spawn) => e.change(i, { spawn })} />
                {d.statName && (
                  <small className="muted">
                    In the game's files: <code>{d.statName}</code>
                  </small>
                )}
              </>
            )}
          </li>
        ))}
      </ul>
      <div className="row">
        <button
          className="btn"
          disabled={e.busy}
          onClick={() => {
            e.setList([...e.list, { id: '', displayName: 'New Dye', description: '', rarity: 'Uncommon', baseStat: '', baseName: '', colors: {}, spawn: newSpawn() }])
            setOpen(e.list.length)
            setPicking(e.list.length)
          }}
        >
          + Add a dye
        </button>
      </div>
      <SaveRow busy={e.busy} dirty={e.dirty} error={e.error} label="Save dyes" onSave={() => e.commit(e.list)} />
      {picking !== null && e.list[picking] && (
        <GamePicker<GameDye>
          placeholder="Search the game's dyes (e.g. azure, black, red)"
          search={(q) => api.gameDyes(q)}
          render={(g) => ({ key: g.stat, icon: g.icon, title: g.name, detail: (g.rarity === 'VeryRare' ? 'Very Rare' : g.rarity) + ' · ' + g.stat })}
          onPick={(g) => {
            const current = e.list[picking]
            e.change(picking, {
              baseStat: g.stat,
              baseName: g.name,
              baseIcon: g.icon,
              colors: { ...g.colors },
              displayName: current.displayName === 'New Dye' ? g.name + ' (custom)' : current.displayName,
            })
            setPicking(null)
          }}
          onClose={() => setPicking(null)}
        />
      )}
    </div>
  )
}

/* ---------- classes and subclasses ---------- */

const emptyLevel = (level: number): ClassLevel => ({ level, passives: [], boosts: '', selectors: '', passivesRemoved: '' })

function levelSummary(l: ClassLevel | undefined) {
  if (!l) return 'nothing'
  const parts = [
    l.passives.length > 0 && l.passives.length + ' passive' + (l.passives.length === 1 ? '' : 's'),
    splitBoosts(l.boosts).length > 0 && splitBoosts(l.boosts).length + ' effect' + (splitBoosts(l.boosts).length === 1 ? '' : 's'),
    splitBoosts(l.selectors).length > 0 && splitBoosts(l.selectors).length + ' choice' + (splitBoosts(l.selectors).length === 1 ? '' : 's') + ' / spell grant',
  ].filter(Boolean)
  return parts.length > 0 ? parts.join(', ') : 'nothing'
}

function ClassesEditor(props: { project: ModProject; onProject: (p: ModProject) => void }) {
  const { project } = props
  const e = useListEditor<ModClass>(project.classes ?? [], (l) => api.saveClasses(project.id, l), props.onProject)
  const adding = useAsync()
  const [open, setOpen] = useState<string | null>(null)
  const [picking, setPicking] = useState<'class' | 'subclass' | null>(null)
  const [forParent, setForParent] = useState('')
  const ownClasses = e.list.filter((c) => !c.subclass)
  const add = async (g: GameClass) => {
    setPicking(null)
    const p = await adding.run(() => api.addClass(project.id, g.id, g.parentId ? forParent : undefined))
    if (p) {
      props.onProject(p)
      const made = (p.classes ?? []).find((c) => !(project.classes ?? []).some((o) => o.id === c.id) && c.baseId === g.id)
      if (made) setOpen(made.id)
    }
  }
  const change = (id: string, patch: Partial<ModClass>) => {
    const index = e.list.findIndex((c) => c.id === id)
    if (index >= 0) e.change(index, patch)
  }
  const setLevel = (c: ModClass, level: number, patch: Partial<ClassLevel>) => {
    const current = c.levels.find((l) => l.level === level) ?? emptyLevel(level)
    const levels = [...c.levels.filter((l) => l.level !== level), { ...current, ...patch }].sort((a, b) => a.level - b.level)
    change(c.id, { levels })
  }
  const ordered = [
    ...ownClasses.flatMap((c) => [c, ...e.list.filter((s) => s.subclass && s.parentId === c.id)]),
    ...e.list.filter((s) => s.subclass && !ownClasses.some((c) => c.id === s.parentId)),
  ]
  return (
    <div className="field">
      <small className="muted">
        A class or subclass starts as a copy of one of the game's, level by level; then you rename it and change what
        each level gives. A new class brings copies of its subclasses along, since a class needs its own.
      </small>
      <div className="row" style={{ flexWrap: 'wrap' }}>
        <button className="btn" disabled={adding.busy || e.dirty} onClick={() => setPicking('subclass')}>
          + Add a subclass
        </button>
        <button className="btn" disabled={adding.busy || e.dirty} onClick={() => setPicking('class')}>
          + Add a class
        </button>
        {ownClasses.length > 0 && (
          <label className="inline">
            New subclasses go under
            <select value={forParent} onChange={(ev) => setForParent(ev.target.value)}>
              <option value="">the game class of the one copied</option>
              {ownClasses.map((c) => (
                <option key={c.id} value={c.id}>
                  {c.displayName} (this mod)
                </option>
              ))}
            </select>
          </label>
        )}
        {e.dirty && <small className="muted">Save first to add another.</small>}
        {adding.busy && <small className="muted">Copying from the game…</small>}
      </div>
      {adding.error && <small className="err">{adding.error}</small>}
      <ul className="plain-list">
        {ordered.length === 0 && <li className="muted">None yet</li>}
        {ordered.map((c) => (
          <li key={c.id} style={c.subclass && ownClasses.some((p) => p.id === c.parentId) ? { marginLeft: 22 } : undefined}>
            <div className="row">
              <button className="item-tab" style={{ flex: 1 }} onClick={() => setOpen(open === c.id ? null : c.id)}>
                <span className="race-badge">{c.subclass ? 'S' : 'C'}</span>
                <span>
                  <strong>{c.displayName}</strong>
                  <small>
                    {c.subclass ? 'subclass of ' + c.parentName : 'class'} · copy of {c.baseName}
                  </small>
                </span>
              </button>
              <button
                className="btn"
                disabled={e.busy}
                onClick={() => {
                  const subs = e.list.filter((s) => s.subclass && s.parentId === c.id).length
                  if (!window.confirm('Remove “' + c.displayName + '”' + (subs > 0 ? ' and its ' + subs + ' subclass(es)' : '') + '? Characters in saves that have it will lose it.')) return
                  e.commit(e.list.filter((x) => x.id !== c.id && !(x.subclass && x.parentId === c.id)))
                }}
              >
                Remove
              </button>
            </div>
            {open === c.id && (
              <>
                <label className="field">
                  <span>Name</span>
                  <input value={c.displayName} maxLength={40} onChange={(ev) => change(c.id, { displayName: ev.target.value })} />
                </label>
                <label className="field">
                  <span>Description</span>
                  <textarea value={c.description} rows={3} maxLength={800} onChange={(ev) => change(c.id, { description: ev.target.value })} />
                </label>
                {!c.subclass && (
                  <div className="row" style={{ flexWrap: 'wrap' }}>
                    <label className="inline">
                      Hit points at level 1
                      <input
                        type="number"
                        min={1}
                        max={100}
                        style={{ width: 80 }}
                        value={c.baseHp ?? ''}
                        placeholder="same"
                        onChange={(ev) => change(c.id, { baseHp: Number(ev.target.value) > 0 ? Math.floor(Number(ev.target.value)) : null })}
                      />
                    </label>
                    <label className="inline">
                      per level after
                      <input
                        type="number"
                        min={1}
                        max={100}
                        style={{ width: 80 }}
                        value={c.hpPerLevel ?? ''}
                        placeholder="same"
                        onChange={(ev) => change(c.id, { hpPerLevel: Number(ev.target.value) > 0 ? Math.floor(Number(ev.target.value)) : null })}
                      />
                    </label>
                  </div>
                )}
                <div className="field">
                  <span>What each level gives</span>
                  <small className="muted">
                    Levels count in this {c.subclass ? 'subclass’s class' : 'class'}. Spell slots, the feat every fourth level and the
                    subclass choice come from the copied {c.subclass ? 'subclass' : 'class'} and stay as they are.
                  </small>
                  {Array.from({ length: 12 }, (_, n) => n + 1).map((level) => {
                    const l = c.levels.find((x) => x.level === level)
                    return (
                      <details key={level}>
                        <summary>
                          <strong>Level {level}</strong>{' '}
                          <small className="muted" style={{ display: 'inline' }}>
                            {levelSummary(l)}
                          </small>
                        </summary>
                        <PowersEditor
                          project={project}
                          boosts={l?.boosts ?? ''}
                          passives={l?.passives ?? []}
                          what={'level ' + level}
                          onChange={(patch) => setLevel(c, level, patch)}
                        />
                        <label className="field">
                          <span>Choices and spell grants</span>
                          <small className="muted">
                            Copied from the game, in its own notation (pick skills, pick or add spells from a list…). Leave as
                            it is unless you know the notation; “;” between entries.
                          </small>
                          <textarea
                            value={l?.selectors ?? ''}
                            rows={2}
                            spellCheck={false}
                            onChange={(ev) => setLevel(c, level, { selectors: ev.target.value })}
                          />
                        </label>
                        {l?.passivesRemoved ? (
                          <small className="muted">
                            This level also takes away: <code>{l.passivesRemoved}</code> (an upgrade replacing an earlier passive).
                          </small>
                        ) : null}
                      </details>
                    )
                  })}
                </div>
                <small className="muted">
                  In the game's files: <code>{c.internalName}</code>
                </small>
              </>
            )}
          </li>
        ))}
      </ul>
      <SaveRow busy={e.busy} dirty={e.dirty} error={e.error} label="Save classes" onSave={() => e.commit(e.list)} />
      {picking && (
        <GamePicker<GameClass>
          placeholder={picking === 'class' ? 'Pick the game class to copy' : 'Pick the game subclass to copy'}
          search={async (q) => {
            const all = await api.gameClasses()
            const words = q.toLowerCase().split(' ').filter(Boolean)
            return all.filter(
              (g) => (picking === 'class') === !g.parentId && words.every((w) => (g.name + ' ' + g.parentName).toLowerCase().includes(w)),
            )
          }}
          render={(g) => ({
            key: g.id,
            title: g.name,
            detail: (g.parentId ? g.parentName + ' subclass · ' : g.baseHp ? g.baseHp + ' hit points · ' : '') + g.description.slice(0, 150),
          })}
          onPick={add}
          onClose={() => setPicking(null)}
        />
      )}
    </div>
  )
}

/* ---------- the section on "Choose What to Make" ---------- */

export function ModExtras(props: {
  project: ModProject
  catalog: Catalog | null
  onProject: (p: ModProject) => void
  onOpenModel: (p: ModProject, modelItemId: string) => void
}) {
  const { project } = props
  const tabs: { id: string; label: string; count: number }[] = [
    { id: 'gear', label: 'Items', count: (project.gear ?? []).length },
    { id: 'dyes', label: 'Dyes', count: (project.dyes ?? []).length },
    { id: 'classes', label: 'Classes', count: (project.classes ?? []).length },
    { id: 'spells', label: 'Spells', count: (project.spells ?? []).length },
    { id: 'feats', label: 'Feats', count: (project.feats ?? []).length },
    { id: 'traits', label: 'Traits', count: (project.traits ?? []).length },
    { id: 'gods', label: 'Gods', count: (project.gods ?? []).length },
  ]
  const [tab, setTab] = useState<string | null>(null)
  return (
    <>
      <h2>No model needed</h2>
      <p className="muted">Rules and items made right here, without Blender. They are built into the mod with everything else.</p>
      <div className="row" style={{ flexWrap: 'wrap' }}>
        {tabs.map((t) => (
          <button key={t.id} className={'btn' + (tab === t.id ? ' primary' : '')} onClick={() => setTab(tab === t.id ? null : t.id)}>
            {t.label}
            {t.count > 0 ? ' (' + t.count + ')' : ''}
          </button>
        ))}
      </div>
      {tab === 'gear' && <GearEditor project={project} catalog={props.catalog} onProject={props.onProject} onOpenModel={props.onOpenModel} />}
      {tab === 'dyes' && <DyesEditor project={project} catalog={props.catalog} onProject={props.onProject} />}
      {tab === 'classes' && <ClassesEditor project={project} onProject={props.onProject} />}
      {tab === 'spells' && <SpellsEditor project={project} onProject={props.onProject} />}
      {tab === 'feats' && <FeatsEditor project={project} onProject={props.onProject} />}
      {tab === 'traits' && <TraitsEditor project={project} onProject={props.onProject} />}
      {tab === 'gods' && <GodsEditor project={project} onProject={props.onProject} />}
      {project.adopted && <ModKindSections project={project} />}
    </>
  )
}

export type { ModTrait }
