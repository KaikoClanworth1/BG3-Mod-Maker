import { Experimental } from './About'
import { useEffect, useState } from 'react'
import { api } from './api'
import type { ModItem, ModProject, SetInfo } from './api'

// Fitting a whole set of armour in one Blender file: the pieces are opened together and each one is sent back
// to its own item.

export function SetFitting(props: { project: ModProject; item: ModItem; blenderOk: boolean; onProject: (p: ModProject) => void }) {
  const { project, item } = props
  const [info, setInfo] = useState<SetInfo | null>(null)
  const [picked, setPicked] = useState<Record<string, boolean>>({})
  const [wanted, setWanted] = useState<Record<string, boolean>>({})
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const [opened, setOpened] = useState(false)

  const load = () =>
    api
      .itemSet(project.id, item.id)
      .then((s) => {
        setInfo(s)
        setPicked((old) => Object.fromEntries(s.inMod.map((m) => [m.id, old[m.id] ?? false])))
      })
      .catch(() => setInfo(null))
  useEffect(() => {
    setInfo(null)
    setOpened(false)
    void load()
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [project.id, item.id, project.items.length])

  if (!info || (info.inMod.length === 0 && info.inGame.length === 0)) return null
  const run = async (what: () => Promise<void>) => {
    setBusy(true)
    setError(null)
    try {
      await what()
    } catch (e) {
      setError(e instanceof Error ? e.message : String(e))
    } finally {
      setBusy(false)
    }
  }
  const ids = info.inMod.filter((m) => picked[m.id]).map((m) => m.id)
  const stats = info.inGame.filter((g) => wanted[g.stat]).map((g) => g.stat)

  return (
    <div className="stock-item">
      <h2>
        Fit a whole set at once <Experimental />
      </h2>
      <p className="muted">
        Open this piece together with others fitted to the same body in one Blender file. Each piece sits in its own collection
        there, and “Send Back to Mod Maker” hands every piece to its own item, so they stay separate items in the game.
      </p>
      {info.inMod.length > 0 && (
        <>
          <ul className="plain-list">
            {info.inMod.map((m) => (
              <li key={m.id}>
                <label className="inline">
                  <input type="checkbox" checked={!!picked[m.id]} onChange={(e) => setPicked({ ...picked, [m.id]: e.target.checked })} /> {m.name}{' '}
                  <small className="muted">
                    {m.kind}
                    {m.fitted ? ' · fitted before: starts from what you last sent' : ''}
                  </small>
                </label>
              </li>
            ))}
          </ul>
          <div className="row">
            <button
              className="btn primary"
              disabled={busy || !props.blenderOk || ids.length === 0}
              onClick={() =>
                run(async () => {
                  await api.launchBlenderSet(project.id, item.id, ids)
                  setOpened(true)
                })
              }
            >
              Open the set in Blender ({ids.length + 1} pieces)
            </button>
          </div>
          {opened && <p className="ok">Blender is starting with the set. Each piece shows up here as it comes back.</p>}
        </>
      )}
      {info.inGame.length > 0 && (
        <>
          <p className="muted">
            Game items that seem to belong with “{item.stockItem?.name ?? item.displayName}” (the game does not mark sets, so this
            goes by their names). Tick the ones to add to the mod for the same race:
          </p>
          <ul className="plain-list">
            {info.inGame.map((g) => (
              <li key={g.stat}>
                <label className="inline">
                  <input type="checkbox" checked={!!wanted[g.stat]} onChange={(e) => setWanted({ ...wanted, [g.stat]: e.target.checked })} /> {g.name}{' '}
                  <small className="muted">{g.kind}</small>
                </label>
              </li>
            ))}
          </ul>
          <div className="row">
            <button
              className="btn"
              disabled={busy || stats.length === 0}
              onClick={() =>
                run(async () => {
                  props.onProject(await api.addSetPieces(project.id, item.id, stats))
                  setWanted({})
                })
              }
            >
              Add {stats.length || ''} to the mod
            </button>
          </div>
        </>
      )}
      {error && <p className="err">{error}</p>}
    </div>
  )
}
