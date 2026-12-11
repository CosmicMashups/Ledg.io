// Shared shapes of the setup screens: a list with a form panel beside it, tables and plain fields.
import { type ReactNode, type SelectHTMLAttributes, useCallback, useEffect, useRef, useState } from 'react'
import { Form } from 'react-aria-components'
import { NavLink } from 'react-router'
import { CaretDown, CaretUp, CaretUpDown } from '@phosphor-icons/react'
import { type Key, nextSort, type Sort, sortRows } from '@/lib/sort'
import { Button, Problem } from './controls'
import { enter, gsap, leave, reduced, useGSAP } from './motion'

/** Links to the parts of one screen, each with its own address. */
export function Tabs({ label, base, tabs }: { label: string; base: string; tabs: [id: string, text: ReactNode][] }) {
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

export function PageHead({ title, note, crumb, badge, children }: { title: string; note?: ReactNode; crumb?: ReactNode; badge?: ReactNode; children?: ReactNode }) {
  return (
    <div className="flex flex-wrap items-end justify-between gap-3">
      <div className="min-w-0">
        {crumb}
        <div className="flex flex-wrap items-center gap-3">
          <h1>{title}</h1>
          {badge}
        </div>
        {note && <p className="text-muted text-sm">{note}</p>}
      </div>
      {children}
    </div>
  )
}

/** A white panel on the grey ground, with its own heading when it has one. */
export function Card({ title, note, actions, children, className = '' }: { title?: string; note?: ReactNode; actions?: ReactNode; children: ReactNode; className?: string }) {
  return (
    <section aria-label={title} className={`min-w-0 overflow-hidden rounded-lg border border-line bg-page shadow-sm ${className}`}>
      {title && (
        <div className="flex min-h-12 flex-wrap items-center gap-x-3 gap-y-1 border-b border-line px-4 py-2">
          <h2>{title}</h2>
          {note && <p className="text-muted text-sm">{note}</p>}
          {actions && <div className="ml-auto flex flex-wrap items-center gap-2">{actions}</div>}
        </div>
      )}
      {children}
    </section>
  )
}


// tints are mixed into the panel colour, so the words read the same on any ground
const tones = { ok: 'bg-[color-mix(in_srgb,var(--ok)_10%,var(--page))] text-ok', info: 'bg-[color-mix(in_srgb,var(--info)_8%,var(--page))] text-info', warn: 'bg-[color-mix(in_srgb,var(--warn)_8%,var(--page))] text-warn', error: 'bg-[color-mix(in_srgb,var(--error)_8%,var(--page))] text-error', plain: 'bg-panel text-muted' }

/** A state in a word, with its mark. */
export function Badge({ tone = 'plain', icon, children }: { tone?: keyof typeof tones; icon?: ReactNode; children: ReactNode }) {
  return <span className={`inline-flex items-center gap-1.5 rounded-full px-2.5 py-0.5 text-sm font-medium whitespace-nowrap ${tones[tone]}`}>{icon}{children}</span>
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
    <aside ref={box} data-pane aria-label={title} onKeyDown={(e) => e.key === 'Escape' && e.currentTarget.contains(e.target as Node) && close()}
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

/** The order of one table: give it to the table, and its rows through `apply`. A column without a key does not sort. */
export function useSort<T>(keys: Key<T>[]) {
  const [sort, setSort] = useState<Sort>(null)
  return { sort, sorts: (column: number) => !!keys[column], toggle: (column: number) => setSort((s) => nextSort(s, column)), apply: (rows: T[]) => sortRows(rows, sort, keys) }
}

/** The header cells of a table; one that sorts is a button. */
export function Headers({ head, order, figures = [], className = '' }: { head: ReactNode[]; order?: SortOrder; figures?: number[]; className?: string }) {
  return head.map((h, i) => {
    const sorted = order?.sort?.column === i ? order.sort.direction : undefined
    const Icon = sorted === 'ascending' ? CaretUp : sorted === 'descending' ? CaretDown : CaretUpDown
    const right = figures.includes(i)
    return (
      <th key={i} scope="col" aria-sort={sorted} className={`${className} ${right ? 'text-right' : ''}`}>
        {!order?.sorts(i) ? h : (
          <button type="button" onClick={() => order.toggle(i)}
            className={`-my-1.5 inline-flex min-h-9 pointer-coarse:min-h-11 min-w-6 pointer-coarse:min-w-11 cursor-pointer items-center gap-1 font-semibold hover:text-ink ${right ? 'flex-row-reverse' : ''} ${sorted ? 'text-ink' : ''}`}>
            {h}<Icon size={12} weight="bold" aria-hidden className={sorted ? '' : 'opacity-50'} />
          </button>
        )}
      </th>
    )
  })
}
type SortOrder = { sort: Sort; sorts: (column: number) => boolean; toggle: (column: number) => void }

export function Table({ label, head, order, figures = [], flush, children }: { label: string; head: string[]; order?: SortOrder; /** Columns of amounts, headed on the right. */ figures?: number[]; /** Already inside a panel. */ flush?: boolean; children: ReactNode }) {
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
    <div className={`overflow-x-auto ${flush ? '' : 'rounded-lg border border-line bg-page shadow-sm'}`} tabIndex={0} role="region" aria-label={label}>
      <table className="w-full border-collapse text-left [&_td]:border-b [&_td]:border-line [&_td]:px-4 [&_td]:py-2.5 [&_td]:align-middle [&_tbody_tr:last-child_td]:border-b-0">
        <thead>
          <tr className="border-b border-line bg-panel">
            <Headers head={head} order={order} figures={figures} className="px-4 py-2 text-sm font-semibold text-muted whitespace-nowrap" />
          </tr>
        </thead>
        <tbody ref={body}>{children}</tbody>
      </table>
    </div>
  )
}

/** One choice among a few, as rounded buttons with how many each holds. */
export function Chips({ label, options, value, onChange }: { label: string; options: (readonly [id: string, text: string, count?: number])[]; value: string; onChange: (id: string) => void }) {
  return (
    <div role="group" aria-label={label} className="flex flex-wrap gap-2">
      {options.map(([id, text, count]) => (
        <button key={id} type="button" aria-pressed={value === id} onClick={() => onChange(id)}
          className="flex min-h-8 pointer-coarse:min-h-11 cursor-pointer items-center gap-2 rounded-full border border-line bg-page px-3 text-sm hover:bg-panel aria-pressed:border-primary aria-pressed:bg-primary aria-pressed:font-semibold aria-pressed:text-on-primary">
          {text}
          {count !== undefined && <span className="text-xs tabular-nums">{count}</span>}
        </button>
      ))}
    </div>
  )
}

/** Chips that narrow rows already read. `keep` is true for a row the chosen chip lets through. */
export function useChips<T>(label: string, all: T[], options: (readonly [text: string, test: (row: T) => boolean])[], every = 'All') {
  const [value, setValue] = useState('')
  const test = options.find(([text]) => text === value)?.[1]
  return {
    on: !!test,
    keep: (row: T) => !test || test(row),
    chips: <Chips label={label} value={value} onChange={setValue}
      options={[['', every, all.length], ...options.map(([text, has]) => [text, text, all.filter(has).length] as const)]} />,
  }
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
