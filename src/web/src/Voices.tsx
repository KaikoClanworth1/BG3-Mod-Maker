import { useEffect, useMemo, useRef, useState } from 'react'
import { api } from './api'
import type { GameVoice, GameVoiceLine, ModProject, ModVoice } from './api'

// Voices: a copy of one of the game's player voices in which lines are replaced by the modder's own recordings.

const KINDS: Record<string, string> = {
  P2_VoiceBark_AD: 'Remarks while exploring and fighting',
  P1_StoryDialog: 'Conversation lines',
  P3_StoryDialog_AD: 'Story remarks',
  P4_RepeatingDialog_AD: 'Repeated remarks',
}
const SHOWN = 120
const RATE = 48000

/** Any sound the browser can read (a recording, MP3, WAV, OGG…) as a one-channel 16-bit WAV file. */
async function toWav(source: Blob): Promise<Blob> {
  const context = new AudioContext()
  let decoded: AudioBuffer
  try {
    decoded = await context.decodeAudioData(await source.arrayBuffer())
  } catch {
    throw new Error('That file could not be read as sound. Use an MP3 or WAV file.')
  } finally {
    void context.close()
  }
  const frames = Math.max(1, Math.round(decoded.duration * RATE))
  const offline = new OfflineAudioContext(1, frames, RATE)
  const node = offline.createBufferSource()
  node.buffer = decoded
  node.connect(offline.destination)
  node.start()
  const mono = (await offline.startRendering()).getChannelData(0)
  // cut the silence before the first and after the last sound, leaving a short lead
  let first = 0
  let last = mono.length - 1
  while (first < last && Math.abs(mono[first]) < 0.01) first++
  while (last > first && Math.abs(mono[last]) < 0.01) last--
  first = Math.max(0, first - RATE / 20)
  last = Math.min(mono.length - 1, last + RATE / 5)
  const count = last - first + 1
  const out = new DataView(new ArrayBuffer(44 + count * 2))
  const text = (at: number, s: string) => [...s].forEach((c, i) => out.setUint8(at + i, c.charCodeAt(0)))
  text(0, 'RIFF')
  out.setUint32(4, 36 + count * 2, true)
  text(8, 'WAVEfmt ')
  out.setUint32(16, 16, true)
  out.setUint16(20, 1, true)
  out.setUint16(22, 1, true)
  out.setUint32(24, RATE, true)
  out.setUint32(28, RATE * 2, true)
  out.setUint16(32, 2, true)
  out.setUint16(34, 16, true)
  text(36, 'data')
  out.setUint32(40, count * 2, true)
  for (let i = 0; i < count; i++) out.setInt16(44 + i * 2, Math.round(Math.max(-1, Math.min(1, mono[first + i])) * 32767), true)
  return new Blob([out.buffer], { type: 'audio/wav' })
}

/** The microphone, one recording at a time. */
function useRecorder() {
  const [recording, setRecording] = useState<string | null>(null)
  const recorder = useRef<MediaRecorder | null>(null)
  const start = async (handle: string, done: (sound: Blob) => void, failed: (why: string) => void) => {
    try {
      const stream = await navigator.mediaDevices.getUserMedia({ audio: true })
      const parts: Blob[] = []
      const r = new MediaRecorder(stream)
      r.ondataavailable = (e) => parts.push(e.data)
      r.onstop = () => {
        stream.getTracks().forEach((t) => t.stop())
        setRecording(null)
        done(new Blob(parts, { type: r.mimeType }))
      }
      recorder.current = r
      r.start()
      setRecording(handle)
    } catch {
      failed('The microphone could not be used. Allow the mod maker to use it when asked, and check that one is plugged in.')
    }
  }
  const stop = () => recorder.current?.state === 'recording' && recorder.current.stop()
  useEffect(() => () => void (recorder.current?.state === 'recording' && recorder.current.stop()), [])
  return { recording, start, stop }
}

function LineList(props: { project: ModProject; voice: ModVoice; base: GameVoice | undefined; onProject: (p: ModProject) => void }) {
  const { project, voice } = props
  const [lines, setLines] = useState<GameVoiceLine[] | null>(null)
  const [error, setError] = useState<string | null>(null)
  const [q, setQ] = useState('')
  const [kind, setKind] = useState('spell')
  const [mineOnly, setMineOnly] = useState(false)
  const [working, setWorking] = useState<string | null>(null)
  const mic = useRecorder()
  const picker = useRef<HTMLInputElement>(null)
  const pickFor = useRef<string | null>(null)
  const recorded = voice.lines ?? {}
  const [tool, setTool] = useState<{ installed: boolean; source: string } | null>(null)
  const [fetching, setFetching] = useState(false)
  const playing = useRef<HTMLAudioElement | null>(null)
  useEffect(() => {
    api.soundTool().then(setTool).catch(() => undefined)
  }, [])
  const hear = (url: string) => {
    playing.current?.pause()
    const sound = new Audio(url)
    playing.current = sound
    sound.play().catch(() => setError('That sound could not be played.'))
  }
  const playGame = async (handle: string) => {
    setError(null)
    if (!tool?.installed) {
      // the decoder is fetched once, and only when asked for
      if (!window.confirm("To play the game’s own recordings the mod maker needs a small free sound decoder (vgmstream, about 5 MB, from github.com/vgmstream). Download it now?")) return
      setFetching(true)
      try {
        setTool(await api.getSoundTool())
      } catch (e) {
        return setError(e instanceof Error ? e.message : String(e))
      } finally {
        setFetching(false)
      }
    }
    const url = `/api/game/voices/${voice.baseVoiceId}/lines/${handle}/sound`
    // ask first, so a failure can be told in words
    const res = await fetch(url)
    if (!res.ok) {
      const data = await res.json().catch(() => null)
      return setError(data?.error ?? 'The game\'s sound of that line could not be read.')
    }
    hear(URL.createObjectURL(await res.blob()))
  }

  useEffect(() => {
    setLines(null)
    setError(null)
    api
      .gameVoiceLines(voice.baseVoiceId)
      .then(setLines)
      .catch((e) => setError(e instanceof Error ? e.message : String(e)))
  }, [voice.baseVoiceId])

  const words = q.toLowerCase().split(' ').filter(Boolean)
  const matching = useMemo(
    () =>
      (lines ?? []).filter(
        (l) => (kind === '' || (kind === 'spell' ? !!l.spell : l.kind === kind)) && (!mineOnly || recorded[l.handle]) && words.every((w) => l.text.toLowerCase().includes(w) || (l.spells ?? '').toLowerCase().includes(w) || (l.meaning ?? '').toLowerCase().includes(w)),
      ),
    // eslint-disable-next-line react-hooks/exhaustive-deps
    [lines, kind, mineOnly, q, voice.lines],
  )

  const save = async (handle: string, sound: Blob) => {
    setWorking(handle)
    setError(null)
    try {
      props.onProject(await api.saveVoiceLine(project.id, voice.id, handle, await toWav(sound)))
    } catch (e) {
      setError(e instanceof Error ? e.message : String(e))
    } finally {
      setWorking(null)
    }
  }
  const remove = async (handle: string) => {
    setWorking(handle)
    try {
      props.onProject(await api.removeVoiceLine(project.id, voice.id, handle))
    } catch (e) {
      setError(e instanceof Error ? e.message : String(e))
    } finally {
      setWorking(null)
    }
  }
  const play = (handle: string) => {
    const at = recorded[handle]?.updatedAt ?? ''
    hear(`/api/projects/${project.id}/files/voices/${voice.id}/${handle}.wav?t=${encodeURIComponent(at)}`)
  }

  if (error && !lines) return <p className="err">{error}</p>
  if (!lines) return <p className="muted">Reading the lines of {props.base?.name ?? 'the voice'}…</p>
  return (
    <div className="voice-lines">
      <div className="row" style={{ flexWrap: 'wrap' }}>
        <input value={q} placeholder="Search the lines, or a spell by name" style={{ flex: 1, minWidth: 180 }} onChange={(e) => setQ(e.target.value)} />
        <select value={kind} onChange={(e) => setKind(e.target.value)}>
          <option value="spell">Spells: what is said while casting</option>
          <option value="">Every kind of line</option>
          {Object.entries(KINDS).map(([id, label]) => (
            <option key={id} value={id}>
              {label}
            </option>
          ))}
        </select>
        <label className="inline">
          <input type="checkbox" checked={mineOnly} onChange={(e) => setMineOnly(e.target.checked)} /> Only my recordings ({Object.keys(recorded).length})
        </label>
      </div>
      <small className="muted">
        {matching.length} of {lines.length} lines{matching.length > SHOWN ? `, the first ${SHOWN} shown: search to narrow it down` : ''}. A line
        without a recording keeps the sound of {props.base?.name ?? 'the game voice'}.
      </small>
      {tool && !tool.installed && (
        <p className="muted">
          To hear the game's own recording of a line, the mod maker needs a small free sound decoder (vgmstream, about 5 MB,
          from <code>github.com/vgmstream</code>).{' '}
          <button
            className="btn"
            disabled={fetching}
            onClick={async () => {
              setFetching(true)
              setError(null)
              try {
                setTool(await api.getSoundTool())
              } catch (e) {
                setError(e instanceof Error ? e.message : String(e))
              } finally {
                setFetching(false)
              }
            }}
          >
            {fetching ? 'Downloading…' : 'Get the sound decoder'}
          </button>
        </p>
      )}
      {error && <p className="err">{error}</p>}
      <input
        ref={picker}
        type="file"
        accept="audio/*,.mp3,.wav,.ogg,.m4a,.flac"
        style={{ display: 'none' }}
        onChange={(e) => {
          const file = e.target.files?.[0]
          e.target.value = ''
          if (file && pickFor.current) void save(pickFor.current, file)
        }}
      />
      <ul className="plain-list">
        {matching.slice(0, SHOWN).map((l) => {
          const mine = recorded[l.handle]
          const busy = working === l.handle
          const live = mic.recording === l.handle
          return (
            <li key={l.handle} className={mine ? 'voice-line mine' : 'voice-line'}>
              <div className="voice-text">
                {l.text || <em className="muted">A sound without words</em>}
                <small className="muted">
                  {' '}
                  {l.seconds.toFixed(1)} s in the game{mine ? ` · yours: ${mine.seconds.toFixed(1)} s` : ''}
                </small>
                {l.spell && (l.meaning || l.spells) && (
                  <small className="muted" style={{ display: 'block' }}>
                    {l.meaning ? `Means “${l.meaning}”` : ''}
                    {l.meaning && l.spells ? ' · ' : ''}
                    {l.spells ? `Cast with: ${l.spells.length > 220 ? l.spells.slice(0, 220) + '…' : l.spells}` : ''}
                  </small>
                )}
              </div>
              <div className="row">
                <button className="btn" disabled={fetching} onClick={() => void playGame(l.handle)}>
                  ▶ Play the game's
                </button>
                {live ? (
                  <button className="btn primary" onClick={mic.stop}>
                    ■ Stop
                  </button>
                ) : (
                  <button
                    className="btn"
                    disabled={busy || mic.recording !== null}
                    onClick={() => void mic.start(l.handle, (sound) => void save(l.handle, sound), setError)}
                  >
                    ● Record
                  </button>
                )}
                <button
                  className="btn"
                  disabled={busy || mic.recording !== null}
                  onClick={() => {
                    pickFor.current = l.handle
                    picker.current?.click()
                  }}
                >
                  Import a file
                </button>
                {mine && (
                  <>
                    <button className="btn" disabled={busy} onClick={() => play(l.handle)}>
                      ▶ Play mine
                    </button>
                    <button className="btn ghost" disabled={busy} onClick={() => void remove(l.handle)}>
                      Delete my recording
                    </button>
                  </>
                )}
                {busy && <span className="muted">Saving…</span>}
                {live && <span className="warn-text">Recording… say the line, then press Stop</span>}
              </div>
            </li>
          )
        })}
      </ul>
    </div>
  )
}

export function VoicesEditor(props: { project: ModProject; onProject: (p: ModProject) => void }) {
  const { project } = props
  const voices = project.voices ?? []
  const [stock, setStock] = useState<GameVoice[] | null>(null)
  const [open, setOpen] = useState<string | null>(null)
  const [name, setName] = useState('')
  const [base, setBase] = useState('')
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string | null>(null)

  useEffect(() => {
    api
      .gameVoices()
      .then((v) => {
        setStock(v)
        setBase((b) => b || v[0]?.id || '')
      })
      .catch((e) => setError(e instanceof Error ? e.message : String(e)))
  }, [])

  const save = async (next: Partial<ModVoice>[]) => {
    setBusy(true)
    setError(null)
    try {
      const p = await api.saveVoices(project.id, next)
      props.onProject(p)
      return p
    } catch (e) {
      setError(e instanceof Error ? e.message : String(e))
      return null
    } finally {
      setBusy(false)
    }
  }
  const baseOf = (v: ModVoice) => stock?.find((s) => s.id === v.baseVoiceId)

  return (
    <div className="field">
      <small className="muted">
        A voice of your own starts as a copy of one of the game's voices. Record the lines you want to say yourself, or import
        them as MP3 or WAV files; every other line keeps the game's sound. The voice is then offered in character creation next
        to the game's own, and with the Script Extender the party gets a spell that switches the character who casts it to
        the voice (and one that gives their own voice back).
      </small>
      <ul className="plain-list">
        {voices.length === 0 && <li className="muted">None yet</li>}
        {voices.map((v) => (
          <li key={v.id}>
            <div className="row">
              <input
                defaultValue={v.displayName}
                maxLength={40}
                style={{ flex: 1 }}
                onBlur={(e) => {
                  const text = e.target.value.trim()
                  if (text && text !== v.displayName) void save(voices.map((x) => (x.id === v.id ? { ...x, displayName: text } : x)))
                }}
              />
              <span className="muted">
                from {baseOf(v)?.name ?? 'a game voice'} · {Object.keys(v.lines ?? {}).length} recorded
              </span>
              <button className={'btn' + (open === v.id ? ' primary' : '')} onClick={() => setOpen(open === v.id ? null : v.id)}>
                {open === v.id ? 'Close the lines' : 'Record lines'}
              </button>
              <button
                className="btn ghost"
                disabled={busy}
                onClick={() => {
                  const count = Object.keys(v.lines ?? {}).length
                  if (count > 0 && !window.confirm(`Remove “${v.displayName}” from the mod? Its ${count} recording${count === 1 ? '' : 's'} will no longer be used.`)) return
                  if (open === v.id) setOpen(null)
                  void save(voices.filter((x) => x.id !== v.id))
                }}
              >
                Remove
              </button>
            </div>
            <label className="inline">
              <input
                type="checkbox"
                checked={v.spell !== false}
                disabled={busy}
                onChange={(e) => void save(voices.map((x) => (x.id === v.id ? { ...x, spell: e.target.checked } : x)))}
              />{' '}
              Add a spell that switches a character to this voice
            </label>
            <label className="inline">
              <input
                type="checkbox"
                checked={v.replaceBase === true}
                disabled={busy}
                onChange={(e) => void save(voices.map((x) => (x.id === v.id ? { ...x, replaceBase: e.target.checked } : x)))}
              />{' '}
              Also replace these lines in {baseOf(v)?.name ?? 'the game voice'} itself (every character with that voice says them)
            </label>
            {open === v.id && <LineList project={project} voice={v} base={baseOf(v)} onProject={props.onProject} />}
          </li>
        ))}
      </ul>
      <div className="row" style={{ flexWrap: 'wrap' }}>
        <input value={name} maxLength={40} placeholder="Name of the new voice" style={{ flex: 1, minWidth: 160 }} onChange={(e) => setName(e.target.value)} />
        <select value={base} onChange={(e) => setBase(e.target.value)} disabled={!stock}>
          {(stock ?? []).map((s) => (
            <option key={s.id} value={s.id}>
              Starts from {s.name}
            </option>
          ))}
        </select>
        <button
          className="btn primary"
          disabled={busy || !stock || !base}
          onClick={async () => {
            const p = await save([...voices, { id: '', displayName: name.trim() || 'New Voice', baseVoiceId: base, spell: true }])
            if (p) {
              setName('')
              setOpen(p.voices?.[p.voices.length - 1]?.id ?? null)
            }
          }}
        >
          + Add a voice
        </button>
      </div>
      {error && <small className="err">{error}</small>}
    </div>
  )
}
