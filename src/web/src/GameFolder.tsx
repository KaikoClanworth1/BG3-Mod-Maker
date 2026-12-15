// The game on the computer of the person using the page.
//
// The mod maker may run on another computer than the one the page is open on. The user picks their
// Baldur's Gate 3 folder once per visit; the page tells the mod maker which files it holds and then hands
// over the pieces the mod maker asks for, read from the user's disk. The mod maker keeps every piece, so a
// piece travels once.

import { useEffect, useRef, useState } from 'react'
import type { Status } from './api'

interface RangeRequest {
  id: string
  path: string
  offset: number
  length: number
}

/** The picked folder's files by their path inside the game folder, lower case ("data/gustav.pak"). */
let picked = new Map<string, File>()
let pumping = false
let state = { connected: false, files: 0, fetched: 0, waiting: 0, sending: 0, error: null as string | null }
const listeners = new Set<() => void>()

function set(patch: Partial<typeof state>) {
  state = { ...state, ...patch }
  listeners.forEach((l) => l())
}

/** What of the game folder the mod maker reads: the archives, and the two files that tell what is installed. */
function wanted(path: string) {
  const p = path.toLowerCase()
  if (p.startsWith('data/') && p.endsWith('.pak')) {
    const rest = p.slice(5)
    return !rest.includes('/') || rest.startsWith('localization/')
  }
  return p === 'bin/dwrite.dll' || p === 'bin/bg3.exe' || p === 'bin/bg3_dx11.exe'
}

/**
 * Takes the files of a picked folder (the game folder, its Data folder, or a folder above it) and connects
 * them. Returns the new status of the mod maker.
 */
export async function connectGameFolder(list: { file: File; path: string }[]): Promise<Status> {
  // where the game folder starts inside what was picked: the folder that holds Data/Gustav.pak
  const anchor = list.find((f) => /(^|\/)data\/gustav\.pak$/i.test(f.path))
  if (!anchor) {
    throw new Error("That is not a Baldur's Gate 3 folder: there is no Data\\Gustav.pak in it. Pick the folder that holds bin and Data.")
  }
  const prefix = anchor.path.slice(0, anchor.path.length - 'Data/Gustav.pak'.length)
  const map = new Map<string, File>()
  const manifest: { path: string; size: number; modified: number }[] = []
  for (const f of list) {
    if (!f.path.startsWith(prefix)) continue
    const rel = f.path.slice(prefix.length)
    if (!wanted(rel)) continue
    map.set(rel.toLowerCase(), f.file)
    manifest.push({ path: rel, size: f.file.size, modified: f.file.lastModified })
  }
  const res = await fetch('/api/gamesource/connect', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify(manifest),
  })
  if (!res.ok) {
    let message = `${res.status} ${res.statusText}`
    try {
      message = (await res.json()).error ?? message
    } catch {
      /* not json */
    }
    throw new Error(message)
  }
  picked = map
  set({ connected: true, files: manifest.length, error: null })
  if (!pumping) void pump()
  return (await res.json()) as Status
}

/** The files of a folder input (<input type="file" webkitdirectory>). */
export function filesOfInput(input: HTMLInputElement) {
  return Array.from(input.files ?? []).map((file) => ({ file, path: (file.webkitRelativePath || file.name).replace(/\\/g, '/') }))
}

async function send(r: RangeRequest) {
  const file = picked.get(r.path.toLowerCase())
  try {
    if (!file) throw new Error('the file is not in the folder that was picked')
    const res = await fetch(`/api/gamesource/data/${r.id}`, {
      method: 'POST',
      headers: { 'Content-Type': 'application/octet-stream' },
      body: file.slice(r.offset, r.offset + r.length),
    })
    if (!res.ok) throw new Error(`${res.status} ${res.statusText}`)
  } catch (e) {
    const why = e instanceof Error ? e.message : String(e)
    // a file that can no longer be read (moved, the game is updating): tell the mod maker so it stops waiting
    await fetch(`/api/gamesource/fail/${r.id}?why=${encodeURIComponent(why)}`, { method: 'POST' }).catch(() => {})
    set({ error: `Could not send a piece of ${r.path}: ${why}` })
  }
}

/** Asks the mod maker, again and again, which pieces it wants, and sends them. */
async function pump() {
  pumping = true
  let failures = 0
  while (picked.size > 0) {
    try {
      const res = await fetch('/api/gamesource/next')
      if (!res.ok) throw new Error(`${res.status}`)
      const data = (await res.json()) as { requests: RangeRequest[]; fetched: number; waiting: number }
      failures = 0
      set({ connected: true, fetched: data.fetched, waiting: data.waiting })
      for (const r of data.requests) {
        set({ sending: state.sending + 1 })
        void send(r).finally(() => set({ sending: state.sending - 1 }))
      }
    } catch {
      failures++
      set({ connected: false })
      await new Promise((r) => setTimeout(r, Math.min(15000, 1000 * failures)))
    }
  }
  pumping = false
  set({ connected: false })
}

export function useGameFolder() {
  const [, bump] = useState(0)
  useEffect(() => {
    const l = () => bump((n) => n + 1)
    listeners.add(l)
    return () => {
      listeners.delete(l)
    }
  }, [])
  return state
}

const mb = (n: number) => (n >= 1 << 30 ? `${(n / (1 << 30)).toFixed(1)} GB` : `${Math.max(0, Math.round(n / (1 << 20)))} MB`)

/**
 * The button that asks for the game folder. A folder input rather than the newer folder picker, which
 * refuses folders under Program Files (where Steam puts the game).
 */
export function ConnectGameButton(props: { label?: string; primary?: boolean; onConnected: (s: Status) => void }) {
  const input = useRef<HTMLInputElement>(null)
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string | null>(null)
  return (
    <>
      <input
        ref={input}
        type="file"
        style={{ display: 'none' }}
        // @ts-expect-error not in the type definitions: pick a folder instead of files
        webkitdirectory=""
        multiple
        onChange={async (e) => {
          const el = e.currentTarget
          setBusy(true)
          setError(null)
          try {
            props.onConnected(await connectGameFolder(filesOfInput(el)))
          } catch (err) {
            setError(err instanceof Error ? err.message : String(err))
          }
          el.value = ''
          setBusy(false)
        }}
      />
      <button className={'btn' + (props.primary ? ' primary' : '')} disabled={busy} onClick={() => input.current?.click()}>
        {busy ? 'Reading the folder…' : props.label ?? 'Connect my game folder'}
      </button>
      {error && <span className="err"> {error}</span>}
    </>
  )
}

/** One line about the connection, for the top of the page while the game is read through the browser. */
export function GameFolderLine(props: { status: Status; onConnected: (s: Status) => void }) {
  const g = useGameFolder()
  if (props.status.gameSource !== 'browser' || !props.status.gameOk) return null
  if (!g.connected) {
    return (
      <div className="banner warn">
        Your game folder is not connected on this page. What the mod maker already fetched keeps working; anything new
        (another race's body, a texture it has not seen) needs it.{' '}
        <ConnectGameButton label="Connect my game folder" onConnected={props.onConnected} />
      </div>
    )
  }
  if (g.waiting > 0 || g.sending > 0 || g.error) {
    return (
      <div className={'banner ' + (g.error ? 'error' : 'warn')}>
        {g.error ?? `Sending game files from your computer to the mod maker… ${mb(g.waiting)} to go (${mb(g.fetched)} sent so far). Each piece is only sent once.`}
      </div>
    )
  }
  return null
}

export function GameFolderHelp() {
  return (
    <p className="muted">
      Pick the folder that holds <code>bin</code> and <code>Data</code> (in Steam: right-click the game → Manage → Browse local
      files). Your browser will ask whether to “upload” the folder: that only lets this page read it. Nothing is copied
      up front; the mod maker asks for the pieces it needs (a few hundred MB the first time) and keeps them.
    </p>
  )
}
