// The page inside the BG3 Mod Maker Windows program (src/App): what the program offers that a web page
// cannot have, such as Windows' own folder picker.

interface WebViewBridge {
  postMessage: (message: string) => void
  addEventListener: (type: 'message', listener: (e: { data: unknown }) => void) => void
}

const bridge = (): WebViewBridge | undefined => (window as unknown as { chrome?: { webview?: WebViewBridge } }).chrome?.webview

/** True when the page runs inside the Windows program rather than a browser. */
export const inApp = () => !!bridge()

let nextId = 1
const waiting = new Map<number, (path: string | null) => void>()
let listening = false

/**
 * Windows' folder picker (or file picker, with an extension such as "exe"). Resolves to the chosen path, or
 * null when the user cancels.
 */
export function pickNative(kind: 'folder' | 'file', title: string, start = '', extension = ''): Promise<string | null> {
  const b = bridge()
  if (!b) return Promise.resolve(null)
  if (!listening) {
    listening = true
    b.addEventListener('message', (e) => {
      const m = e.data as { type?: string; id?: number; path?: string | null }
      if (m?.type !== 'picked' || typeof m.id !== 'number') return
      waiting.get(m.id)?.(m.path ?? null)
      waiting.delete(m.id)
    })
  }
  const id = nextId++
  const clean = (s: string) => s.replace(/\|/g, ' ')
  return new Promise((resolve) => {
    waiting.set(id, resolve)
    // the start path goes last: it is the one part that may hold any character
    b.postMessage(['pick', id, kind, clean(extension), clean(title), start].join('|'))
  })
}
