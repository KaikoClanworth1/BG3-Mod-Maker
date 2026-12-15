import { Experimental } from './About'
import { useCallback, useEffect, useState } from 'react'
import { api, subscribeEvents } from './api'
import type { LiveStatus } from './api'

// Live fitting: while the game runs, the models and textures that changed since the mod was installed are put
// into the game's folder, so the game shows them the next time it loads that model (armour off and on).

const fileName = (rel: string) => rel.split('/').pop() ?? rel
const time = (iso?: string) => (iso ? new Date(iso).toLocaleTimeString([], { hour: '2-digit', minute: '2-digit', second: '2-digit' }) : '')

/** The mod's live fitting state, kept up to date as fits come back from Blender. */
export function useLive(projectId: string | undefined) {
  const [live, setLive] = useState<LiveStatus | null>(null)
  const refresh = useCallback(() => {
    if (!projectId) return setLive(null)
    api
      .live(projectId)
      .then(setLive)
      .catch(() => undefined)
  }, [projectId])
  useEffect(() => {
    setLive(null)
    refresh()
    return subscribeEvents((type, data) => {
      const d = data as { projectId?: string }
      if ((type === 'live-pushed' || type === 'mesh-received') && d.projectId === projectId) refresh()
    })
  }, [projectId, refresh])
  // while a push is being made, look again until it is done
  useEffect(() => {
    if (!live?.busy) return
    const t = setTimeout(refresh, 1000)
    return () => clearTimeout(t)
  }, [live, refresh])
  return { live, setLive, refresh }
}

function outcome(live: LiveStatus) {
  if (live.busy) return 'Sending the changes to the game…'
  if (live.error) return live.error
  if (!live.lastPushAt) return 'Waiting for the first change. Send a fit from Blender, or press “Send changes now”.'
  const parts: string[] = []
  if (live.copied.length > 0) parts.push(`${live.copied.length} file${live.copied.length === 1 ? '' : 's'} sent to the game at ${time(live.lastPushAt)}`)
  else if (live.waiting.length === 0) parts.push(`Nothing to send at ${time(live.lastPushAt)}: the game already has these models and textures`)
  if (live.waiting.length > 0)
    parts.push(`${live.waiting.length} file${live.waiting.length === 1 ? ' is' : 's are'} held open by the game: take the item off, then press “Send changes now”`)
  return parts.join('. ') + '.'
}

/** One line at the top of the page while live fitting is on. */
export function LiveLine(props: { live: LiveStatus | null }) {
  const live = props.live
  if (!live?.on) return null
  const bad = !!live.error || live.waiting.length > 0
  return (
    <div className={`banner live${bad ? ' warn' : ''}`}>
      <strong>Live fitting:</strong> {outcome(live)}
      {!live.busy && live.copied.length > 0 && !live.startGameAgain && ' Take the item off and put it back on (or load your save) to see it.'}
      {live.startGameAgain && ' Close the game and start it again once: it was already running when this mod’s files were put in its folder, and it keeps using the ones it started with.'}
      {!live.busy && live.needsRestart.length > 0 && ' Part of this change is in the mod’s definitions and only shows after Install and a restart of the game.'}
    </div>
  )
}

/** The switch and the details, on the Test step. */
export function LivePanel(props: { projectId: string; live: LiveStatus | null; onLive: (l: LiveStatus) => void }) {
  const { projectId, live } = props
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const run = async (what: () => Promise<LiveStatus>) => {
    setBusy(true)
    setError(null)
    try {
      props.onLive(await what())
    } catch (e) {
      setError(e instanceof Error ? e.message : String(e))
    } finally {
      setBusy(false)
    }
  }
  return (
    <div className="stock-item live-panel">
      <h2>
        Live fitting <Experimental note="Puts the mod's models into the game's own Data folder as loose files while it is on, and takes them out again when you switch it off." />
      </h2>
      <p className="muted">
        Switch this on, then start the game. The mod’s models and textures are put in the game’s folder as loose files, and
        each time a fit comes back from Blender, or you change a texture, the changed ones are replaced there while the game
        runs. In game, take the item off and put it back on; if it still shows the old one, load your save. New items, names,
        stats and a model that gains or loses a material still need Install and a restart.
      </p>
      {!live?.on ? (
        <div className="row">
          <button className="btn primary" disabled={busy} onClick={() => run(() => api.liveOn(projectId))}>
            Switch live fitting on
          </button>
        </div>
      ) : (
        <>
          <p className={live.error || live.waiting.length > 0 ? 'warn-text' : 'ok'}>{outcome(live)}</p>
          {live.needsRestart.length > 0 && (
            <p className="warn-text">
              Part of the last change is in the mod’s definitions ({live.needsRestart.map(fileName).join(', ')}). The game reads
              those only when it starts: close the game, install the mod, and start it again to see that part.
            </p>
          )}
          {live.startGameAgain && (
            <p className="warn-text">
              The game was already running when this mod’s files were put in its folder. Close it and start it again once; after
              that, changes can go in while it runs.
            </p>
          )}
          {!live.gameRunning && <p className="muted">The game is not running at the moment. Start it now: live fitting is ready.</p>}
          <div className="row">
            <button className="btn" disabled={busy || live.busy} onClick={() => run(() => api.livePush(projectId))}>
              {busy || live.busy ? 'Sending…' : 'Send changes now'}
            </button>
            <button className="btn ghost" disabled={busy || live.busy} onClick={() => run(() => api.liveOff(projectId))}>
              Switch off and remove the files from the game
            </button>
          </div>
          {live.inGame.length > 0 && (
            <details>
              <summary>
                {live.inGame.length} file{live.inGame.length === 1 ? '' : 's'} of this mod in <code>{live.dataDir}</code>
              </summary>
              <ul className="files">
                {live.inGame.map((f) => (
                  <li key={f}>
                    <code>{f}</code>
                  </li>
                ))}
              </ul>
            </details>
          )}
        </>
      )}
      {error && <p className="err">{error}</p>}
    </div>
  )
}
