// The page reloads itself when a newer version of it has been put in the app's folder, and comes back
// where the user was: the same mod, the same entry, the same step, scrolled to the same spot.

const KEY = 'bg3mm-place'

export type Place = { projectId: string | null; itemId: string | null; step: number; scroll: number }

export function savedPlace(): Place | null {
  try {
    const raw = sessionStorage.getItem(KEY)
    return raw ? (JSON.parse(raw) as Place) : null
  } catch {
    return null
  }
}

export function savePlace(place: Partial<Place>) {
  try {
    const now = savedPlace() ?? { projectId: null, itemId: null, step: 0, scroll: 0 }
    sessionStorage.setItem(KEY, JSON.stringify({ ...now, ...place }))
  } catch {
    // no storage: the page just opens at the start after a reload
  }
}

const scroller = () => document.querySelector<HTMLElement>('.step-panel .panel-body')

/** Puts the step's panel back at the saved scroll position once its content is there. */
export function restoreScroll(scroll: number) {
  if (!scroll) return
  let tries = 0
  const again = () => {
    const el = scroller()
    if (el) {
      el.scrollTop = scroll
      if (Math.abs(el.scrollTop - scroll) < 4) return
    }
    if (++tries < 20) setTimeout(again, 150)
  }
  again()
}

const typingNow = () => {
  const el = document.activeElement as HTMLInputElement | null
  if (!el) return false
  if (el.tagName === 'TEXTAREA') return true
  return el.tagName === 'INPUT' && !['range', 'checkbox', 'radio', 'button', 'file'].includes(el.type)
}

/** Looks every few seconds for a newer page and reloads when there is one. Returns how to stop looking. */
export function watchForNewVersion(): () => void {
  const mine = document.querySelector('script[type="module"][src*="assets/"]')?.getAttribute('src')
  // the development server swaps code in by itself
  if (!mine) return () => {}
  window.addEventListener('pagehide', () => savePlace({ scroll: scroller()?.scrollTop ?? 0 }))

  let waiting = false
  const look = async () => {
    try {
      if (!waiting) {
        const html = await (await fetch('/index.html', { cache: 'no-store' })).text()
        const script = /["'](\/?assets\/[^"']+\.js)["']/.exec(html)?.[1]
        if (!script || script === mine) return
        // the new page's files may still be on their way in
        const files = [script, ...[...html.matchAll(/["'](\/?assets\/[^"']+\.css)["']/g)].map((m) => m[1])]
        for (const f of files) {
          if (!(await fetch(f, { method: 'HEAD', cache: 'no-store' })).ok) return
        }
        waiting = true
      }
      // not in the middle of a word the user is typing
      if (typingNow()) return
      savePlace({ scroll: scroller()?.scrollTop ?? 0 })
      location.reload()
    } catch {
      // the engine is being swapped; the app reloads the page when it is back
    }
  }
  const timer = setInterval(look, 3000)
  return () => clearInterval(timer)
}
