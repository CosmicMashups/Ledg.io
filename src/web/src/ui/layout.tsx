// Shared shapes of the setup screens: a list with a form panel beside it, tables and plain fields.
import { type ReactNode, type SelectHTMLAttributes, useCallback, useEffect, useRef, useState } from 'react'
import { Form } from 'react-aria-components'
import { NavLink } from 'react-router'
import { Button, Problem } from './controls'
import { enter, gsap, leave, reduced, useGSAP } from './motion'

/** Links to the parts of one screen, each with its own address. */
export function Tabs({ label, base, tabs }: { label: string; base: string; tabs: string[][] }) {
  return (
    <nav aria-label={label} className="mt-3 flex flex-wrap gap-1 border-b border-line">
      {tabs.map(([id, text]) => (
        <NavLink key={id} to={`${base}/${id}`} className={({ isActive }) =>
          `flex min-h-9 pointer-coarse:min-h-11 items-center border-b-2 px-3 ${isActive ? 'border-brass font-semibold' : 'border-transparent text-muted hover:text-ink'}`}>
          {text}
        </NavLink>
      ))}
    </nav>
  )
}

export function PageHead({ title, children }: { title: string; children?: ReactNode }) {
  return (
    <div className="flex flex-wrap items-center justify-between gap-3">
      <h1>{title}</h1>
      {children}
    </div>
  )
}

/** A list and, when open, the pane that adds to it or edits it. */
export function Split({ children, panel }: { children: ReactNode; panel?: ReactNode }) {
  return (
    <>
      <div className="mt-4 min-w-0">{children}</div>
      {panel}
    </>
  )
}

/**
 * A form in a pane that slides in from the right. On wide screens the page makes room and stays usable;
 * on narrow ones the pane covers it, so what is behind cannot be reached. Focus goes in when it opens
 * and back to where it was when it closes.
 */
export function Panel({ title, action, onSave, onClose, children }: {
  title: string
  action: string
  /** Returns a problem to show, or nothing when it is saved. */
  onSave: (values: FormData) => Promise<string | void>
  onClose: () => void
  children: ReactNode
}) {
  const [problem, setProblem] = useState('')
  const [busy, setBusy] = useState(false)
  const box = useRef<HTMLElement>(null)
  // not while saving: a refusal would have nowhere to show
  const close = () => { if (!busy) leave(box.current, onClose, { xPercent: 100 }) }
  useGSAP(() => enter(box.current, { xPercent: 100 }, 0.3))
  useEffect(() => {
    const from = document.activeElement as HTMLElement | null
    const wide = matchMedia('(min-width: 64rem)')
    // every neighbour of the pane and of its ancestors, up to the app's root (dialogs live outside it)
    const behind: Element[] = []
    for (let el: Element = box.current!; el.parentElement && el.id !== 'root'; el = el.parentElement)
      behind.push(...[...el.parentElement.children].filter((other) => other !== el && el.parentElement !== document.body))
    const cover = () => behind.forEach((el) => el.toggleAttribute('inert', !wide.matches))
    cover()
    wide.addEventListener('change', cover)
    box.current?.querySelector<HTMLElement>('input:not([type=hidden]), select, textarea')?.focus({ preventScroll: true })
    return () => {
      wide.removeEventListener('change', cover)
      behind.forEach((el) => el.removeAttribute('inert'))
      if (from?.isConnected) from.focus()
    }
  }, [])
  return (
    <aside ref={box} data-pane aria-label={title} onKeyDown={(e) => e.key === 'Escape' && close()}
      className="fixed inset-y-0 right-0 z-10 w-full border-l border-line bg-panel sm:w-96">
      <Form className="flex h-full flex-col" onSubmit={async (e) => {
        e.preventDefault()
        const values = new FormData(e.currentTarget)
        setBusy(true)
        setProblem('')
        const wrong = await onSave(values).catch(() => 'That was not saved. Check your connection and try again.')
        setBusy(false)
        if (wrong) setProblem(wrong)
      }}>
        <h2 className="border-b-2 border-brass px-5 py-4">{title}</h2>
        <div className="flex min-h-0 flex-1 flex-col gap-4 overflow-y-auto px-5 py-4">
          <Problem>{problem}</Problem>
          {children}
        </div>
        <div className="flex gap-2 border-t border-line px-5 py-4">
          <Button type="submit" isPending={busy}>{action}</Button>
          <Button variant="quiet" isDisabled={busy} onPress={close}>Cancel</Button>
        </div>
      </Form>
    </aside>
  )
}

export function Table({ label, head, figures = [], children }: { label: string; head: string[]; /** Columns of amounts, headed on the right. */ figures?: number[]; children: ReactNode }) {
  const body = useRef<HTMLTableSectionElement>(null)
  const seen = useRef<Set<string>>(undefined)
  useGSAP(() => {
    const rows = [...(body.current?.rows ?? [])]
    const known = seen.current
    if (known) {
      const fresh = rows.filter((r) => !known.has(r.textContent!))
      if (fresh.length && !reduced()) gsap.fromTo(fresh, { backgroundColor: 'color-mix(in srgb, var(--brass) 30%, transparent)' },
        { backgroundColor: 'rgba(0,0,0,0)', duration: 1.2, ease: 'power1.in', clearProps: 'backgroundColor' })
    }
    seen.current = new Set([...(known ?? []), ...rows.map((r) => r.textContent!)])
  })
  return (
    <div className="overflow-x-auto" tabIndex={0} role="region" aria-label={label}>
      <table className="w-full border-collapse text-left [&_td]:border-b [&_td]:border-line [&_td]:px-2 [&_td]:py-2 [&_td]:align-top [&_th]:px-2 [&_th]:py-2">
        <thead>
          <tr className="border-b-2 border-brass">
            {head.map((h, i) => <th key={h} scope="col" className={`font-semibold whitespace-nowrap ${figures.includes(i) ? 'text-right' : ''}`}>{h}</th>)}
          </tr>
        </thead>
        <tbody ref={body}>{children}</tbody>
      </table>
    </div>
  )
}

export function Select({ label, children, ...props }: SelectHTMLAttributes<HTMLSelectElement> & { label: string }) {
  return (
    <label className="flex flex-col gap-1 font-medium">
      {label}
      <select {...props} className="min-h-9 pointer-coarse:min-h-11 w-full rounded-[4px] border border-field bg-page px-2 font-normal">{children}</select>
    </label>
  )
}

export function Check({ label, ...props }: { label: string; name: string; defaultChecked?: boolean }) {
  return (
    <label className="flex min-h-6 pointer-coarse:min-h-11 items-center gap-2">
      <input type="checkbox" {...props} className="size-4 accent-primary" />
      {label}
    </label>
  )
}

/** Reads from the server, keeping the last answer while reading again. */
export function useLoad<T>(read: () => Promise<{ data?: T }>, key: string) {
  const [state, setState] = useState<{ key: string; data?: T; failed?: boolean }>({ key })
  const [round, setRound] = useState(0)
  const reader = useRef(read)
  reader.current = read
  useEffect(() => {
    let stale = false
    // what was already read for this key stays
    const failed = () => setState((last) => ({ key, data: last.key === key ? last.data : undefined, failed: true }))
    reader.current().then(
      ({ data }) => { if (!stale) data === undefined ? failed() : setState({ key, data }) },
      () => { if (!stale) failed() })
    return () => { stale = true }
  }, [key, round])
  const reload = useCallback(() => setRound((r) => r + 1), [])
  const current = state.key === key ? state : undefined
  return { data: current?.data, failed: !!current?.failed, reload }
}

export function Loading({ failed, what, retry }: { failed: boolean; what: string; retry: () => void }) {
  if (!failed) return <p role="status" className="text-muted">Loading {what}.</p>
  return (
    <div className="flex flex-col items-start gap-2">
      <Problem>{`The ${what} could not be loaded.`}</Problem>
      <Button variant="quiet" onPress={retry}>Try again</Button>
    </div>
  )
}
