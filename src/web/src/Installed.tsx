import { Experimental } from './About'
import { useCallback, useEffect, useMemo, useState } from 'react'
import { api } from './api'
import type { ContentCategory, ContentEntry, ContentField, ContentView, FileView, InstalledMod, ModProject, WorkspaceFile } from './api'
import { useAsync } from './App'

/* Mods already in the game's Mods folder: unpack one, read its files decoded, change them, pack it again. */

const size = (n: number) => (n >= 1048576 ? (n / 1048576).toFixed(1) + ' MB' : n >= 1024 ? Math.round(n / 1024) + ' KB' : n + ' B')

const KIND_LABELS: Record<string, string> = {
  all: 'All',
  edited: 'Changed',
  text: 'Text and stats',
  resource: 'Game data',
  loca: 'Names and descriptions',
  image: 'Images',
  model: 'Models',
  other: 'Other',
}

/**
 * The installed mods, for the first page. Clicking one opens it as a project of the mod maker, with its
 * races, items, spells and traits filled into the usual screens; it is unpacked first if it was not yet.
 */
export function useInstalledMods(onAdopted: (p: ModProject) => void) {
  const [mods, setMods] = useState<InstalledMod[] | null>(null)
  const { busy, error, run } = useAsync()
  const [opening, setOpening] = useState<string | null>(null)
  const refresh = useCallback(async () => {
    const list = await run(() => api.installedMods())
    if (list) setMods(list)
  }, [run])
  useEffect(() => {
    refresh()
  }, [refresh])
  const openAsProject = async (m: InstalledMod) => {
    setOpening(m.pak)
    const p = await run(() => api.adoptInstalled(m.pak))
    setOpening(null)
    if (p) {
      refresh()
      onAdopted(p)
    }
  }
  const remove = async (m: InstalledMod) => {
    if (
      !window.confirm(
        'Remove “' + m.name + '” from your mods? Its unpacked files' + (m.edited > 0 ? ' and your ' + m.edited + ' changed file(s)' : '') +
          ' go to the Recycle Bin. The mod itself stays installed in the game as it is now.',
      )
    )
      return
    const ok = await run(() => api.discardInstalled(m.pak).then(() => true))
    if (ok) refresh()
  }
  // a mod opened as a project is in the list of projects; the rest are listed here
  const unpacked = (mods ?? []).filter((m) => m.unpacked && !m.projectId)
  const packed = (mods ?? []).filter((m) => !m.unpacked && !m.projectId && !m.ownProject)
  const detail = (m: InstalledMod) =>
    [m.author && 'by ' + m.author, m.fileCount + ' files', size(m.size)].filter(Boolean).join(' · ')

  /** Rows for the list of existing mods: unpacked, not opened as a project yet. */
  const rows = unpacked.map((m) => (
    <li key={'installed:' + m.pak}>
      <button className="list-main" disabled={busy} onClick={() => openAsProject(m)}>
        <strong>{m.name}</strong>
        <small>
          installed mod, unpacked · {opening === m.pak ? 'opening…' : 'click to open it in the mod maker'}
          {m.edited > 0 ? ' · ' + m.edited + ' file' + (m.edited === 1 ? '' : 's') + ' changed' : ''}
          {m.author ? ' · by ' + m.author : ''}
        </small>
      </button>
      <button className="link danger" disabled={busy} onClick={() => remove(m)}>
        Delete
      </button>
    </li>
  ))

  const section = (
    <>
      <h2>
        Mods installed in the game <Experimental note="Opening somebody else's mod reads what it can; parts it does not understand are left exactly as they are." />
      </h2>
      <p className="muted">
        Click a mod to open it like one you made: its races, items, spells and traits fill in the usual screens, and it
        joins your existing mods above. The mod as it was is kept, so you can always go back.
      </p>
      {error && <p className="err">{error}</p>}
      {mods === null && !error && <p className="muted">Reading the Mods folder…</p>}
      {mods?.length === 0 && <p className="muted">No mods are installed.</p>}
      {mods !== null && mods.length > 0 && packed.length === 0 && <p className="muted">Every installed mod is listed above.</p>}
      <ul className="list">
        {packed.map((m) => (
          <li key={m.pak}>
            <button className="list-main" disabled={busy || !!m.error} onClick={() => openAsProject(m)}>
              <strong>{m.name}</strong>
              <small>{m.error ? m.error : detail(m)}</small>
            </button>
            <button className="link" disabled={busy || !!m.error} onClick={() => openAsProject(m)}>
              {opening === m.pak ? 'Unpacking and reading…' : 'Open'}
            </button>
          </li>
        ))}
      </ul>
      <div className="row">
        <button className="btn" disabled={busy} onClick={refresh}>
          Refresh
        </button>
      </div>
    </>
  )
  return { rows, section, count: unpacked.length }
}

/**
 * For a project that is an installed mod: a section on Choose What to Make for every kind of thing the
 * mod holds that has no screen of its own (statuses, creature stats, objects, looks, level tables,
 * templates, models, materials…). Each lists what the mod has of that kind and shows it as a form;
 * a new one is made as a copy of one that is there.
 */
export function ModKindSections(props: { project: ModProject }) {
  const { project } = props
  const pak = project.adopted?.pak
  const [kinds, setKinds] = useState<ContentCategory[]>([])
  const [kind, setKind] = useState<string | null>(null)
  const [dirty, setDirty] = useState(false)
  const { error, run } = useAsync()
  // what already has a screen: the entries read into races, traits, spells and items
  const taken = useMemo(() => {
    const stats = new Set<string>()
    for (const t of project.traits ?? []) if (t.imported && t.statName) stats.add(t.statName)
    for (const s of project.spells ?? []) if (s.imported && s.statName) stats.add(s.statName)
    for (const g of project.gear ?? []) if (g.imported && g.statName) stats.add(g.statName)
    const races = new Set((project.races ?? []).filter((r) => r.importedId).map((r) => (r.importedId as string).toLowerCase()))
    return { stats, races }
  }, [project])
  const hide = useCallback(
    (e: ContentEntry) => {
      if (e.id.startsWith('stat|')) return taken.stats.has(e.id.split('|')[2])
      if (e.category === 'rec:Race') return taken.races.has(e.detail.toLowerCase())
      return false
    },
    [taken],
  )
  const refresh = useCallback(async () => {
    if (!pak) return
    const c = await run(() => api.installedContents(pak))
    if (!c) return
    const visible = c.entries.filter((e) => !hide(e))
    setKinds(c.categories.map((k) => ({ ...k, count: visible.filter((e) => e.category === k.id).length })).filter((k) => k.count > 0))
  }, [pak, run, hide])
  useEffect(() => {
    refresh()
  }, [refresh])
  if (!pak) return null
  return (
    <>
      <h2>Also in this mod</h2>
      <p className="muted">
        Everything else the mod holds, each kind in a section of its own. Open one to see what the mod has of it and change
        it; “+ New, as a copy” adds another. These are saved straight into the mod's files.
      </p>
      {error && <p className="err">{error}</p>}
      {kinds.length === 0 && !error && <p className="muted">Nothing else: everything this mod holds is in the sections above.</p>}
      <div className="row" style={{ flexWrap: 'wrap' }}>
        {kinds.map((k) => (
          <button
            key={k.id}
            className={'btn' + (kind === k.id ? ' primary' : '')}
            onClick={() => {
              if (dirty && !window.confirm('Leave the open entry without saving your changes to it?')) return
              setDirty(false)
              setKind(kind === k.id ? null : k.id)
            }}
          >
            {k.label} ({k.count})
          </button>
        ))}
      </div>
      {kind && <ContentsPane mod={{ pak }} only={kind} hide={hide} compact onSaved={refresh} onDirty={setDirty} />}
    </>
  )
}

/**
 * For a project that is an installed mod: the way to everything the usual screens have no place for
 * (statuses, creature stats, models, materials, images), as forms and file by file.
 */
export function AdoptedModFiles(props: { project: ModProject }) {
  const pak = props.project.adopted?.pak
  const [mod, setMod] = useState<InstalledMod | null>(null)
  const { busy, error, run } = useAsync()
  if (!pak) return null
  const open = async () => {
    const list = await run(() => api.installedMods())
    const found = list?.find((m) => m.pak === pak)
    if (found) setMod(found)
  }
  return (
    <>
      <div className="row" style={{ flexWrap: 'wrap' }}>
        <button className="btn" disabled={busy} onClick={open}>
          Everything else in this mod…
        </button>
        <small className="muted">Statuses, creature stats, models, materials, images and every file, to read and change.</small>
      </div>
      {error && <p className="err">{error}</p>}
      {mod && <ModFileEditor mod={mod} onClose={() => setMod(null)} />}
    </>
  )
}

/** The mod's contents as things with named fields: pick a kind, pick an entry, change it in a form. */
function ContentsPane(props: {
  mod: { pak: string }
  onSaved: () => void
  onDirty: (dirty: boolean) => void
  /** Show only this kind, without the list of kinds. */
  only?: string
  /** Entries that have a screen of their own elsewhere. */
  hide?: (e: ContentEntry) => boolean
  /** One column, for the narrow step panel. */
  compact?: boolean
}) {
  const { mod } = props
  const [categories, setCategories] = useState<ContentCategory[]>([])
  const [entries, setEntries] = useState<ContentEntry[]>([])
  const [category, setCategory] = useState<string | null>(null)
  const [query, setQuery] = useState('')
  const [selected, setSelected] = useState<string | null>(null)
  const [view, setView] = useState<ContentView | null>(null)
  const [fields, setFields] = useState<Record<string, string>>({})
  const [texts, setTexts] = useState<Record<string, string>>({})
  const [newKey, setNewKey] = useState('')
  const [saved, setSaved] = useState(false)
  const list = useAsync()
  const entry = useAsync()

  const load = useCallback(async () => {
    const c = await list.run(() => api.installedContents(mod.pak))
    if (c) {
      const visible = props.hide ? c.entries.filter((e) => !props.hide!(e)) : c.entries
      const kinds = c.categories
        .map((k) => ({ ...k, count: visible.filter((e) => e.category === k.id).length }))
        .filter((k) => k.count > 0)
      setCategories(kinds)
      setEntries(visible)
      setCategory((current) => props.only ?? (current && kinds.some((x) => x.id === current) ? current : (kinds[0]?.id ?? null)))
    }
  }, [list.run, mod.pak])
  useEffect(() => {
    load()
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [mod.pak])

  // In a section of the step panel the 3D preview is beside it: a model or a whole character is shown there.
  const preview = (v: ContentView | null) => {
    if (!props.compact) return
    const bank = v?.id.split('|')[2]
    if (!v || (bank !== 'VisualBank' && bank !== 'CharacterVisualBank')) {
      window.dispatchEvent(new CustomEvent('bg3mm-preview', { detail: null }))
      return
    }
    window.dispatchEvent(new CustomEvent('bg3mm-preview', { detail: { message: 'Reading the model…' } }))
    api
      .installedPreview(mod.pak, v.id)
      .then((info) => window.dispatchEvent(new CustomEvent('bg3mm-preview', { detail: info })))
      .catch((e) => window.dispatchEvent(new CustomEvent('bg3mm-preview', { detail: { message: e instanceof Error ? e.message : String(e) } })))
  }
  useEffect(
    () => () => {
      if (props.compact) window.dispatchEvent(new CustomEvent('bg3mm-preview', { detail: null }))
    },
    // eslint-disable-next-line react-hooks/exhaustive-deps
    [],
  )
  const show = (v: ContentView) => {
    setView(v)
    setFields(Object.fromEntries(v.fields.map((f) => [f.key, f.value])))
    setTexts(Object.fromEntries(v.fields.filter((f) => f.textEditable).map((f) => [f.key, f.text ?? ''])))
    setNewKey('')
  }
  const dirty =
    !!view &&
    (view.fields.some((f) => !f.readOnly && fields[f.key] !== f.value) ||
      view.fields.some((f) => f.textEditable && texts[f.key] !== (f.text ?? '')) ||
      Object.keys(fields).some((k) => !view.fields.some((f) => f.key === k) && fields[k] !== ''))
  useEffect(() => {
    props.onDirty(dirty)
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [dirty])

  const open = async (id: string) => {
    if (dirty && !window.confirm('Leave this entry without saving your changes to it?')) return
    setSelected(id)
    setView(null)
    setSaved(false)
    const v = await entry.run(() => api.installedEntry(mod.pak, id))
    if (v) {
      show(v)
      preview(v)
    }
  }
  const save = async () => {
    if (!view) return
    const v = await entry.run(() => api.saveInstalledEntry(mod.pak, view.id, fields, texts))
    if (v) {
      show(v)
      setSaved(true)
      props.onSaved()
      load()
    }
  }

  const duplicate = async () => {
    if (!view) return
    if (dirty && !window.confirm('Copy this entry as it was last saved? Your unsaved changes to it are not in the copy.')) return
    const stat = view.kind === 'stat'
    const name = window.prompt(
      stat
        ? 'Name of the new entry in the game\'s files (letters, digits and underscores):'
        : 'Internal name of the copy (leave empty to keep the same name; it gets an id of its own):',
      stat ? view.title + '_Copy' : '',
    )
    if (name === null) return
    const v = await entry.run(() => api.duplicateInstalledEntry(mod.pak, view.id, name.trim()))
    if (v) {
      setSelected(v.id)
      show(v)
      setSaved(false)
      props.onSaved()
      load()
    }
  }

  // a section of one kind follows the kind it was given
  useEffect(() => {
    if (props.only) {
      setCategory(props.only)
      setSelected(null)
      setView(null)
    }
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [props.only])

  const words = query.toLowerCase().split(' ').filter(Boolean)
  const shown = entries.filter((e) => e.category === category && words.every((w) => (e.name + ' ' + e.detail).toLowerCase().includes(w)))
  const long = (f: ContentField, value: string) => value.length > 70 || f.key === 'Description' || value.includes(';')

  return (
    <div className={'mod-editor-body contents-body' + (props.compact ? ' compact' : '')}>
      <aside className="mod-editor-files">
        {!props.only && <small className="muted">What is in the mod</small>}
        <ul className="file-list" style={{ flex: 'none', maxHeight: '42%', display: props.only ? 'none' : undefined }}>
          {categories.length === 0 && <li className="muted">{list.busy ? 'Reading the mod…' : 'Nothing here is a stats entry or a definition. See Files.'}</li>}
          {categories.map((c) => (
            <li key={c.id}>
              <button className={c.id === category ? 'file-row selected' : 'file-row'} onClick={() => setCategory(c.id)}>
                <strong>
                  {c.label} <small style={{ display: 'inline', direction: 'ltr' }}>{c.count}</small>
                </strong>
              </button>
            </li>
          ))}
        </ul>
        <input value={query} onChange={(e) => setQuery(e.target.value)} placeholder="Search this kind by name…" />
        <ul className="file-list">
          {shown.slice(0, 500).map((e) => (
            <li key={e.id}>
              <button className={e.id === selected ? 'file-row selected' : 'file-row'} onClick={() => open(e.id)} title={e.file}>
                <strong>{e.name}</strong>
                <small style={{ direction: 'ltr' }}>{e.detail}</small>
              </button>
            </li>
          ))}
          {shown.length > 500 && <li className="muted">{shown.length - 500} more: search to narrow the list.</li>}
          {category && shown.length === 0 && !list.busy && <li className="muted">Nothing matches.</li>}
        </ul>
        {list.error && <small className="err">{list.error}</small>}
      </aside>
      <section className="mod-editor-view" style={{ overflowY: 'auto' }}>
        {!selected && <p className="muted">Pick a kind of thing, then one of them, to see and change what it is made of.</p>}
        {selected && entry.busy && !view && <p className="muted">Reading…</p>}
        {entry.error && <p className="err">{entry.error}</p>}
        {view && (
          <>
            <div className="row" style={{ flexWrap: 'wrap' }}>
              <span style={{ flex: 1, minWidth: 0 }}>
                <strong style={{ fontSize: 16 }}>{view.title}</strong>
                <small className="muted" style={{ display: 'block' }}>
                  {view.category}
                  {view.type ? ' · ' + view.type : ''} · in {view.file}
                </small>
              </span>
              <button className="btn primary" disabled={entry.busy || !dirty} onClick={save}>
                Save
              </button>
              <button className="btn" disabled={entry.busy} onClick={duplicate} title="Adds a new entry to the mod that starts as a copy of this one">
                + New, as a copy
              </button>
              {dirty ? <span className="warn-text">Unsaved changes</span> : saved && <span className="ok">Saved</span>}
            </div>
            {view.fields.map((f) => (
              <label key={f.key} className="field" style={{ margin: '6px 0' }}>
                <span>
                  {f.label}
                  {f.label !== f.key && (
                    <small className="muted" style={{ display: 'inline', marginLeft: 6 }}>
                      {f.key}
                    </small>
                  )}
                </span>
                {f.textEditable ? (
                  <textarea rows={f.key === 'DisplayName' ? 1 : 3} value={texts[f.key] ?? ''} onChange={(e) => setTexts({ ...texts, [f.key]: e.target.value })} />
                ) : f.readOnly ? (
                  <input value={f.text ? f.text : f.value} readOnly disabled />
                ) : long(f, fields[f.key] ?? '') ? (
                  <textarea rows={2} spellCheck={false} value={fields[f.key] ?? ''} onChange={(e) => setFields({ ...fields, [f.key]: e.target.value.replace(/\n/g, ' ') })} />
                ) : (
                  <input spellCheck={false} value={fields[f.key] ?? ''} onChange={(e) => setFields({ ...fields, [f.key]: e.target.value })} />
                )}
                {f.hint && <small className="muted">{f.hint}</small>}
              </label>
            ))}
            {Object.keys(fields)
              .filter((k) => !view.fields.some((f) => f.key === k))
              .map((k) => (
                <label key={k} className="field" style={{ margin: '6px 0' }}>
                  <span>{k} (new)</span>
                  <input spellCheck={false} value={fields[k]} onChange={(e) => setFields({ ...fields, [k]: e.target.value })} />
                </label>
              ))}
            {view.canAddFields && (
              <div className="row">
                <input value={newKey} onChange={(e) => setNewKey(e.target.value)} placeholder="Add a field the entry does not have yet (its name in the game's stats)" style={{ flex: 1 }} />
                <button
                  className="btn"
                  disabled={!newKey.trim() || newKey.trim() in fields}
                  onClick={() => {
                    setFields({ ...fields, [newKey.trim()]: '' })
                    setNewKey('')
                  }}
                >
                  + Add field
                </button>
              </div>
            )}
            {view.nested.length > 0 && (
              <small className="muted">
                Also holds lists that are changed in the Files view: {view.nested.join(', ')}.
              </small>
            )}
          </>
        )}
      </section>
    </div>
  )
}

function ModFileEditor(props: { mod: InstalledMod; onClose: () => void }) {
  const { mod } = props
  const [tab, setTab] = useState<'contents' | 'files'>('contents')
  const [formDirty, setFormDirty] = useState(false)
  const [files, setFiles] = useState<WorkspaceFile[]>([])
  const [query, setQuery] = useState('')
  const [kind, setKind] = useState('all')
  const [selected, setSelected] = useState<string | null>(null)
  const [view, setView] = useState<FileView | null>(null)
  const [text, setText] = useState('')
  const [message, setMessage] = useState<string | null>(null)
  const list = useAsync()
  const file = useAsync()
  const action = useAsync()

  const loadFiles = useCallback(async () => {
    const f = await list.run(() => api.installedFiles(mod.pak))
    if (f) setFiles(f)
  }, [list.run, mod.pak])
  useEffect(() => {
    loadFiles()
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [mod.pak])

  const dirty = !!view?.editable && view.text !== undefined && text !== view.text
  const openFile = async (path: string) => {
    if (dirty && !window.confirm('Leave this file without saving your changes to it?')) return
    setSelected(path)
    setView(null)
    setMessage(null)
    const v = await file.run(() => api.installedFile(mod.pak, path))
    if (v) {
      setView(v)
      setText(v.text ?? '')
    }
  }
  const save = async () => {
    if (!view) return
    const v = await file.run(() => api.saveInstalledFile(mod.pak, view.path, text))
    if (v) {
      setView(v)
      setText(v.text ?? '')
      setMessage('Saved.')
      loadFiles()
    }
  }
  const revert = async () => {
    if (!view || !window.confirm('Put this file back as it was in the mod when it was first unpacked?')) return
    const v = await file.run(() => api.revertInstalledFile(mod.pak, view.path))
    if (v) {
      setView(v)
      setText(v.text ?? '')
      setMessage('Back as it was.')
      loadFiles()
    }
  }
  const pack = async (install: boolean) => {
    if (dirty && !window.confirm('The open file has changes that are not saved; they will not be in the packed mod. Pack anyway?')) return
    if (install && !window.confirm('Replace “' + mod.name + '” in the game with your changed version? The mod as it was stays kept here, and “Put the original back” undoes this.')) return
    setMessage(null)
    const r = await action.run(() => api.packInstalled(mod.pak, install))
    if (r) setMessage(install ? 'Packed and put into the game (' + size(r.size) + ').' : 'Packed: ' + r.pak + ' (' + size(r.size) + '). Not put into the game.')
  }
  const restore = async () => {
    if (!window.confirm('Put “' + mod.name + '” back into the game as it was before any change made here? Your changed files here are kept.')) return
    const r = await action.run(() => api.restoreInstalled(mod.pak))
    if (r) setMessage('The original is back in the game.')
  }
  const startOver = async () => {
    if (!window.confirm('Throw away every change made here and unpack the mod again as it first was?')) return
    const ok = await action.run(() => api.unpackInstalled(mod.pak, true))
    if (ok) {
      setSelected(null)
      setView(null)
      setText('')
      setMessage('Unpacked again from the original.')
      loadFiles()
    }
  }

  const counts = useMemo(() => {
    const c = new Map<string, number>([['all', files.length], ['edited', files.filter((f) => f.edited).length]])
    for (const f of files) c.set(f.kind, (c.get(f.kind) ?? 0) + 1)
    return c
  }, [files])
  const words = query.toLowerCase().split(' ').filter(Boolean)
  const shown = files.filter(
    (f) => (kind === 'all' || (kind === 'edited' ? f.edited : f.kind === kind)) && words.every((w) => f.path.toLowerCase().includes(w)),
  )
  const close = () => {
    if ((dirty || formDirty) && !window.confirm('Close without saving your changes to what is open?')) return
    props.onClose()
  }

  return (
    <div className="mod-page">
      <div className="mod-editor">
        <header className="mod-editor-head">
          <div style={{ minWidth: 0 }}>
            <h1>{mod.name}</h1>
            <small className="muted">
              {mod.pak} · {files.length} files{mod.author ? ' · by ' + mod.author : ''}
            </small>
          </div>
          <div className="row" style={{ flexWrap: 'wrap', justifyContent: 'flex-end' }}>
            <button className="btn" disabled={action.busy} onClick={() => pack(false)}>
              Pack
            </button>
            <button className="btn" disabled={action.busy} onClick={() => pack(true)}>
              Pack and put into the game
            </button>
            <button className="btn" disabled={action.busy} onClick={restore}>
              Put the original back
            </button>
            <button className="btn" disabled={action.busy} onClick={startOver}>
              Start over
            </button>
            <button className="btn" onClick={() => api.openInstalledFolder(mod.pak)}>
              Open folder
            </button>
            <button className="btn" onClick={close}>
              Close
            </button>
          </div>
        </header>
        {(action.error || list.error) && <p className="err">{action.error || list.error}</p>}
        {action.busy && <p className="muted">Working…</p>}
        {message && !action.busy && <p className="ok">{message}</p>}
        <div className="row">
          <button className={'btn' + (tab === 'contents' ? ' primary' : '')} onClick={() => setTab('contents')}>
            Contents
          </button>
          <button
            className={'btn' + (tab === 'files' ? ' primary' : '')}
            onClick={() => {
              if (formDirty && !window.confirm('Leave the open entry without saving your changes to it?')) return
              setFormDirty(false)
              setTab('files')
            }}
          >
            Files
          </button>
          <small className="muted">
            {tab === 'contents'
              ? 'Everything the mod defines, as forms. Files shows the same mod file by file, with images and models.'
              : 'The mod file by file. Contents shows what it defines as forms.'}
          </small>
        </div>
        {tab === 'contents' && <ContentsPane mod={mod} onSaved={loadFiles} onDirty={setFormDirty} />}
        <div className="mod-editor-body" style={tab === 'files' ? undefined : { display: 'none' }}>
          <aside className="mod-editor-files">
            <input value={query} onChange={(e) => setQuery(e.target.value)} placeholder="Search files by name or folder…" />
            <div className="chips">
              {Object.keys(KIND_LABELS)
                .filter((k) => k === 'all' || (counts.get(k) ?? 0) > 0)
                .map((k) => (
                  <button key={k} className={kind === k ? 'chip selected' : 'chip'} onClick={() => setKind(k)}>
                    {KIND_LABELS[k]} <small>{counts.get(k) ?? 0}</small>
                  </button>
                ))}
            </div>
            <ul className="file-list">
              {shown.length === 0 && <li className="muted">{list.busy ? 'Reading…' : 'Nothing matches.'}</li>}
              {shown.slice(0, 600).map((f) => {
                const at = f.path.lastIndexOf('/')
                return (
                  <li key={f.path}>
                    <button className={f.path === selected ? 'file-row selected' : 'file-row'} onClick={() => openFile(f.path)} title={f.path}>
                      <strong>
                        {f.edited ? '● ' : ''}
                        {f.path.slice(at + 1)}
                      </strong>
                      <small>
                        {at > 0 ? f.path.slice(0, at) : ''} · {size(f.size)}
                      </small>
                    </button>
                  </li>
                )
              })}
              {shown.length > 600 && <li className="muted">{shown.length - 600} more: search to narrow the list.</li>}
            </ul>
          </aside>
          <section className="mod-editor-view">
            {!selected && <p className="muted">Pick a file on the left. Stats, game data and texts can be changed here; images and models are shown.</p>}
            {selected && file.busy && !view && <p className="muted">Decoding…</p>}
            {file.error && <p className="err">{file.error}</p>}
            {view && (
              <>
                <div className="row" style={{ flexWrap: 'wrap' }}>
                  <code style={{ flex: 1, minWidth: 0, overflow: 'hidden', textOverflow: 'ellipsis' }}>{view.path}</code>
                  {view.editable && (
                    <button className="btn primary" disabled={file.busy || !dirty} onClick={save}>
                      Save file
                    </button>
                  )}
                  {view.edited && (
                    <button className="btn" disabled={file.busy} onClick={revert}>
                      Put this file back
                    </button>
                  )}
                  {dirty && <span className="warn-text">Unsaved changes</span>}
                </div>
                {view.note && <small className="muted">{view.note}</small>}
                {view.kind === 'image' && (
                  <img className="mod-editor-image" src={'/api/installed/' + encodeURIComponent(mod.pak) + '/image?path=' + encodeURIComponent(view.path)} alt="" />
                )}
                {view.text !== undefined && view.text !== null && view.kind !== 'image' && (
                  <textarea
                    className="mod-editor-text"
                    value={text}
                    readOnly={!view.editable}
                    spellCheck={false}
                    wrap="off"
                    onChange={(e) => {
                      setText(e.target.value)
                      setMessage(null)
                    }}
                  />
                )}
              </>
            )}
          </section>
        </div>
      </div>
    </div>
  )
}
