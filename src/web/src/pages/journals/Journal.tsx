import { Check, PencilSimple, Warning, X } from '@phosphor-icons/react'
import { type ClipboardEvent, type KeyboardEvent, useEffect, useRef, useState } from 'react'
import { Link, useNavigate, useParams } from 'react-router'
import { toast } from 'sonner'
import type { components } from '@/api/schema'
import { useSession } from '@/auth/session'
import { NoCompany, useCompany } from '@/frame/company'
import { rolesIn } from '@/lib/access'
import { showDate, today } from '@/lib/dates'
import { blankLine, faultsByLine, formatAmount, isBlank, type Line, parseAmount, parseDate, parsePaste, problems, toInput, totals } from '@/lib/journal'
import { journalsChanged, totalsPlace, unsaved } from '@/lib/preferences'
import { problemText } from '@/lib/problem'
import { Button, Field, Problem } from '@/ui/controls'
import { Confirm } from '@/ui/confirm'
import { Badge, Card, Loading, Headers, PageHead, useLoad, useSort } from '@/ui/layout'
import { useTitle } from '../pages'
import { AccountPicker } from './AccountPicker'
import { Documents } from './Documents'
import { copyKey, dropCopy, type Entry, readCopy, same, writeCopy } from './localCopy'

type Saved = components['schemas']['Journal']
type Account = components['schemas']['Account']

const amountText = (n: number | string) => (Number(n) ? formatAmount(BigInt(Math.round(Number(n) * 10000))) : '')
const entryOf = (j: Saved): Entry => ({
  date: showDate(j.accountingDate),
  description: j.description ?? '',
  lines: j.lines.map((l) => ({
    key: crypto.randomUUID(), accountId: l.accountId, debit: amountText(l.debit), credit: amountText(l.credit),
    currency: l.currency?.trim() ?? '', rate: String(Number(l.rate)), isRounding: l.isRounding,
  })),
})

// checking a changed draft saves it and starts the form afresh, so the faults are carried over to the new form
const carried = new Map<string, string[]>()

export function JournalPage() {
  const { id } = useParams()
  const { api } = useSession()
  const { company } = useCompany()
  const entityId = company?.id ?? ''
  const me = useLoad(() => api.GET('/api/me'), 'me')
  const accounts = useLoad(async () => (entityId ? api.GET('/api/entities/{entityId}/accounts', { params: { path: { entityId } } }) : { data: undefined }), entityId)
  const journal = useLoad<Saved | null>(async () => (!id ? { data: null }
    : entityId ? api.GET('/api/entities/{entityId}/journals/{id}', { params: { path: { entityId, id } } }) : { data: undefined }), `${entityId} ${id}`)
  const [round, setRound] = useState(0)

  if (!company) return <NoCompany>Add a company in Settings first.</NoCompany>
  if (!me.data || !accounts.data || journal.data === undefined) {
    const failed = me.failed || accounts.failed || journal.failed
    return <Loading failed={failed} what="journal" retry={() => { me.reload(); accounts.reload(); journal.reload() }} />
  }
  const roles = rolesIn(me.data, entityId)
  const writes = roles.includes('preparer') || roles.includes('approver')
  const saved = journal.data ?? undefined
  // a new version from the server starts the form afresh
  return <Sheet key={`${saved?.id}.${saved?.version}.${saved?.status}.${round}`} saved={saved} accounts={accounts.data} userId={me.data.id}
    writes={writes} posts={roles.includes('approver')} reload={() => { setRound((r) => r + 1); journal.reload() }} />
}

function Sheet({ saved, accounts, userId, writes, posts, reload }: {
  saved?: Saved; accounts: Account[]; userId: string; writes: boolean; posts: boolean; reload: () => void
}) {
  const { api } = useSession()
  const { company, period } = useCompany()
  const navigate = useNavigate()
  const entityId = company!.id
  const home = company!.functionalCurrency
  const editable = writes && (!saved || saved.status === 'draft')
  const usable = accounts.filter((a) => a.isActive && !accounts.some((c) => c.parentId === a.id))
  const title = !saved ? 'New journal' : saved.status === 'posted' ? `Journal GJ-${saved.journalNumber}` : 'Draft journal'
  useTitle(title)

  const [server] = useState<Entry>(() => saved ? entryOf(saved)
    : { date: showDate(period && today() > period.endDate ? period.endDate : today()), description: '', lines: [blankLine(), blankLine()] })
  const [entry, setEntry] = useState(server)
  const key = copyKey(userId, entityId, saved?.id ?? 'new')
  const [offer, setOffer] = useState(() => {
    const copy = editable ? readCopy(key) : undefined
    return copy && !same(copy.entry, server) ? copy : undefined
  })
  const dirty = editable && !same(entry, server)
  const [foreign, setForeign] = useState(() => server.lines.some((l) => l.currency && l.currency !== home))
  const [problem, setProblem] = useState('')
  const [faults, setFaults] = useState<string[]>(() => carried.get(saved?.id ?? '') ?? [])
  const [marked, setMarked] = useState(false)
  const [busy, setBusy] = useState('')
  const [ask, setAsk] = useState<'post' | 'discard' | 'reverse' | 'correct'>()
  const [on, setOn] = useState(() => showDate(today()))
  const [keys] = useState(() => new Map<string, string>())   // the same request sent twice happens once
  const keyed = (what: string) => {
    if (!keys.has(what)) keys.set(what, crypto.randomUUID())
    return { 'Idempotency-Key': keys.get(what)! }
  }
  const table = useRef<HTMLTableElement>(null)
  const focusLine = useRef<number>(undefined)
  const place = totalsPlace()
  const sum = totals(entry.lines, home)
  const wrong = problems(entry.lines, home)
  const found = faultsByLine(faults, entry.lines, accounts)
  const named = (l: Line) => { const a = accounts.find((x) => x.id === l.accountId); return a ? `${a.code} ${a.name}` : '' }
  const amount = (side: 'debit' | 'credit') => (l: Line) => (l[side] ? Number(l[side].replaceAll(',', '')) : '')
  // lines being written keep their order; only a read journal sorts
  const order = useSort<Line>(editable ? [] : [named, ...(foreign ? [(l: Line) => l.currency, (l: Line) => Number(l.rate)] : []), amount('debit'), amount('credit')])

  useEffect(() => {
    unsaved.journal = dirty
    if (!offer) dirty ? writeCopy(key, Number(saved?.version ?? 0), entry) : dropCopy(key)
    if (!dirty) return
    const warn = (e: BeforeUnloadEvent) => e.preventDefault()
    addEventListener('beforeunload', warn)
    return () => { unsaved.journal = false; removeEventListener('beforeunload', warn) }
  }, [dirty, entry, key, offer, saved?.version])

  useEffect(() => {
    if (focusLine.current === undefined) return
    table.current?.querySelectorAll<HTMLInputElement>('[role=combobox]')[focusLine.current]?.focus()
    focusLine.current = undefined
  })

  const change = (next: Partial<Entry>) => { setEntry((e) => ({ ...e, ...next })); setFaults([]); carried.delete(saved?.id ?? '') }
  const edit = (i: number, next: Partial<Line>) => change({ lines: entry.lines.map((l, n) => (n === i ? { ...l, ...next, fault: undefined } : l)) })
  const addAfter = (i: number) => {
    change({ lines: [...entry.lines.slice(0, i + 1), blankLine(), ...entry.lines.slice(i + 1)] })
    focusLine.current = i + 1
  }
  const paste = (i: number, e: ClipboardEvent) => {
    const rows = parsePaste(e.clipboardData.getData('text/plain'), usable)
    if (!rows) return
    e.preventDefault()
    const rest = entry.lines.slice(isBlank(entry.lines[i]) ? i + 1 : i)
    change({ lines: [...entry.lines.slice(0, i), ...rows, ...rest.filter((l) => !isBlank(l))] })
    setMarked(true)
  }

  /** Saves what is on screen and gives the journal's id, or undefined after saying why not. */
  const save = async (): Promise<string | undefined> => {
    setProblem('')
    setFaults([])
    carried.delete(saved?.id ?? '')
    setMarked(true)
    const date = parseDate(entry.date, today())
    if (!date) return void setProblem('Give the date like 10 Dec 2026, 12/10/2026 or 2026-12-10.')
    if (wrong.some(Boolean)) return void setProblem('Correct the marked lines first.')
    const body = { accountingDate: date, description: entry.description.trim() || null, references: saved?.references ?? [], lines: toInput(entry.lines, home) }
    const { data, error, response } = saved
      ? await api.PUT('/api/entities/{entityId}/journals/{id}', { params: { path: { entityId, id: saved.id } }, body: { ...body, version: saved.version } })
      : await api.POST('/api/entities/{entityId}/journals', { params: { path: { entityId } }, body, headers: keyed(JSON.stringify(body)) })
    if (!data) return void setProblem(problemText(error, response.status))
    dropCopy(key)
    unsaved.journal = false
    dispatchEvent(new Event(journalsChanged))
    return data.id
  }
  const arrive = (id: string) => (saved ? reload() : navigate(`/journals/${id}`, { replace: true }))

  const act = async (name: string, work: () => Promise<void>) => {
    setBusy(name)
    await work().catch(() => setProblem('That did not go through. Check your connection and try again.'))
    setBusy('')
  }
  const onSave = () => act('save', async () => {
    const id = await save()
    if (!id) return
    toast.success('Draft saved')
    arrive(id)
  })
  const check = async (id: string) => {
    const { data, error, response } = await api.GET('/api/entities/{entityId}/journals/{id}/preflight', { params: { path: { entityId, id } } })
    if (!data) { setProblem(problemText(error, response.status)); return }
    const found = data.faults.map((f) => f.message)
    carried.set(id, found)
    setFaults(found)
    return data.faults.length === 0
  }
  // checking and posting work on what the server has, so unsaved work is saved first
  const onCheck = (then: 'say' | 'post') => act(then === 'say' ? 'check' : 'post', async () => {
    const id = dirty || !saved ? await save() : saved.id
    if (!id) return
    const fresh = dirty || !saved
    if (fresh) toast.success('Draft saved')
    const fine = await check(id)
    if (fresh) arrive(id)
    if (!fine) return
    if (then === 'say') toast.success('Ready to post')
    else if (fresh) toast('Press Post again to post it.')
    else setAsk('post')
  })

  const onPost = async () => {
    const { data, error, response } = await api.POST('/api/entities/{entityId}/journals/{id}/post', { params: { path: { entityId, id: saved!.id }, query: { version: Number(saved!.version) } } })
    if (!data) return problemText(error, response.status)
    setAsk(undefined)
    toast.success(`Posted as GJ-${data.result}`)
    dispatchEvent(new Event(journalsChanged))
    reload()
  }
  const onDiscard = async () => {
    const { error, response } = await api.DELETE('/api/entities/{entityId}/journals/{id}', { params: { path: { entityId, id: saved!.id } } })
    if (!response.ok) return problemText(error, response.status)
    dropCopy(key)
    unsaved.journal = false
    toast.success('Draft discarded')
    dispatchEvent(new Event(journalsChanged))
    navigate('/journals', { replace: true })
  }
  const onTakeBack = async () => {
    const date = parseDate(on, today())
    if (!date) return 'Give the date like 10 Dec 2026, 12/10/2026 or 2026-12-10.'
    const params = { path: { entityId, id: saved!.id }, query: { date } }
    if (ask === 'correct') {
      const { data, error, response } = await api.POST('/api/entities/{entityId}/journals/{id}/correct', { params, headers: keyed(`correct ${date}`) })
      if (!data) return problemText(error, response.status)
      toast.success('Reversed. This is the replacement draft.')
      navigate(`/journals/${data.draftId}`)
    } else {
      const { data, error, response } = await api.POST('/api/entities/{entityId}/journals/{id}/reverse', { params })
      if (!data) return problemText(error, response.status)
      toast.success('Journal reversed')
      navigate(`/journals/${data.result}`)
    }
  }

  const cell = 'min-h-9 pointer-coarse:min-h-11 w-full rounded-[4px] border border-field bg-page px-2 aria-invalid:border-error'
  const number = `${cell} text-right`
  const enter = (i: number) => (e: KeyboardEvent) => { if (e.key === 'Enter') { e.preventDefault(); addAfter(i) } }
  const tidy = (i: number, side: 'debit' | 'credit') => () => {
    const value = parseAmount(entry.lines[i][side])
    if (value) edit(i, { [side]: formatAmount(value) })
  }

  const bar = (
    <div className={`sticky z-[5] flex flex-wrap items-center justify-between gap-3 rounded-lg border border-line bg-page px-4 py-3 shadow-sm ${place === 'top' ? 'top-0' : 'bottom-0'}`}>
      <p role="status" aria-label="Totals" className="flex flex-wrap gap-x-5 border-b-[3px] border-double border-ink pb-1 font-semibold">
        <span>Debit {home} {formatAmount(sum.debit)}</span>
        <span>Credit {formatAmount(sum.credit)}</span>
        <span className={sum.difference ? 'text-warn' : ''}>{!!sum.difference && <Warning size={18} aria-hidden className="mr-1 inline align-text-bottom text-warn" />}Difference {formatAmount(sum.difference < 0n ? -sum.difference : sum.difference)}</span>
      </p>
      <div className="flex flex-wrap gap-2">
        {editable && <Button variant={saved && posts && !dirty ? 'quiet' : 'primary'} isPending={busy === 'save'} onPress={onSave}>Save draft</Button>}
        {editable && <Button variant="quiet" isPending={busy === 'check'} onPress={() => onCheck('say')}>Check</Button>}
        {editable && posts && <Button variant={saved && !dirty ? 'primary' : 'quiet'} isPending={busy === 'post'} onPress={() => onCheck('post')}>Post</Button>}
        {editable && saved && <Button variant="quiet" onPress={() => setAsk('discard')}>Discard</Button>}
        {posts && saved?.status === 'posted' && <>
          <Button variant="quiet" onPress={() => setAsk('reverse')}>Reverse</Button>
          <Button onPress={() => setAsk('correct')}>Correct</Button>
        </>}
      </div>
    </div>
  )

  return (
    <div className="flex flex-col gap-4">
      <div>
        <PageHead title={title} crumb={<Link to="/journals" className="text-sm underline">All journals</Link>}
          badge={saved?.status === 'posted'
            ? <Badge tone="info" icon={<Check size={12} weight="bold" aria-hidden />}>Posted</Badge>
            : saved && <Badge tone="warn" icon={<PencilSimple size={12} aria-hidden />}>Draft</Badge>} />
        {saved?.reversesJournalId && <p><Link className="underline" to={`/journals/${saved.reversesJournalId}`}>Reverses an earlier journal</Link></p>}
        {saved?.correctsJournalId && <p><Link className="underline" to={`/journals/${saved.correctsJournalId}`}>Replaces a corrected journal</Link></p>}
      </div>

      {offer && (
        <div className="flex flex-wrap items-center gap-3 border border-warn p-3">
          <p>
            <Warning size={18} aria-hidden className="mr-1 inline align-text-bottom text-warn" /><strong>Not saved to the server.</strong> This browser kept changes from {new Date(offer.at).toLocaleString('en-GB')}.
            {offer.version !== Number(saved?.version ?? 0) && ' The saved draft has changed since then.'}
          </p>
          <Button onPress={() => { setEntry(offer.entry); setForeign(offer.entry.lines.some((l) => l.currency && l.currency !== home)); setOffer(undefined) }}>Restore</Button>
          <Button variant="quiet" onPress={() => { dropCopy(key); setOffer(undefined) }}>Discard my copy</Button>
        </div>
      )}

      {place === 'top' && bar}
      <Problem>{problem}</Problem>
      {problem.includes('changed') && <Button variant="quiet" className="self-start" onPress={() => { dropCopy(key); reload() }}>Load the newest version</Button>}
      <div role="alert" className="empty:sr-only">
        {faults.length > 0 && <ul className="list-disc pl-5 text-error">{faults.map((f) => <li key={f}>{f}</li>)}</ul>}
      </div>

      <div className="grid items-start gap-4 xl:grid-cols-[minmax(0,1fr)_18rem]">
      <div className="flex min-w-0 flex-col gap-4">
      <Card title="Details">
      <div className="flex flex-col gap-3 p-4">
      {editable ? (
        <div className="grid gap-3 sm:grid-cols-[12rem_1fr]">
          <Field label="Date" value={entry.date} onChange={(date) => change({ date })}
            onBlur={() => { const iso = parseDate(entry.date, today()); if (iso) change({ date: showDate(iso) }) }} />
          <Field label="Description" value={entry.description} onChange={(description) => change({ description })} input={{ maxLength: 1000 }} />
        </div>
      ) : (
        <dl className="grid grid-cols-[auto_1fr] gap-x-4 gap-y-1">
          <dt className="font-medium">Date</dt><dd>{entry.date}</dd>
          <dt className="font-medium">Description</dt><dd>{entry.description || 'None'}</dd>
        </dl>
      )}
      {editable && (
        <label className="flex min-h-6 pointer-coarse:min-h-11 items-center gap-2 self-start">
          <input type="checkbox" className="size-4 accent-primary" checked={foreign} disabled={entry.lines.some((l) => l.currency && l.currency !== home)} onChange={(e) => setForeign(e.target.checked)} />
          Foreign currency
        </label>
      )}
      </div>
      </Card>

      <Card title="Lines" note={editable ? 'Enter adds a line. Rows can be pasted from a spreadsheet.' : undefined}
        actions={editable ? <Button variant="quiet" onPress={() => addAfter(entry.lines.length - 1)}>Add line</Button> : undefined}>
      <div className="relative overflow-x-auto" tabIndex={editable ? undefined : 0} role={editable ? undefined : 'region'} aria-label={editable ? undefined : 'Lines'}>
        <table ref={table} aria-label="Lines" className="w-full min-w-[36rem] border-collapse text-left [&_td]:border-b [&_td]:border-line [&_td]:px-2 [&_td]:py-1.5 [&_td]:align-top [&_th]:px-2 [&_th]:py-2">
          <colgroup><col />{foreign && <><col className="w-20" /><col className="w-28" /></>}<col className="w-40" /><col className="w-40" />{editable && <col className="w-10" />}</colgroup>
          <thead>
            <tr className="border-b border-line bg-panel text-sm text-muted">
              <Headers order={order} figures={foreign ? [2, 3, 4] : [1, 2]}
                head={['Account', ...(foreign ? ['Currency', 'Rate'] : []), `Debit${foreign ? '' : ` (${home})`}`, `Credit${foreign ? '' : ` (${home})`}`,
                  ...(editable ? [<span className="sr-only">Remove</span>] : [])]} />
            </tr>
          </thead>
          <tbody>
            {order.apply(entry.lines).map((l, i) => {
              const n = i + 1
              const account = accounts.find((a) => a.id === l.accountId)
              const bad = l.fault || (marked ? wrong[i] : '') || found[i]
              return (
                <tr key={l.key}>
                  <td onPaste={(e) => paste(i, e)}>
                    {editable
                      ? <AccountPicker aria-label={`Account, line ${n}`} aria-invalid={!!bad} className={cell} accounts={usable} value={l.accountId} onChange={(accountId) => edit(i, { accountId })} onEnter={() => addAfter(i)} />
                      : <span>{account ? `${account.code} ${account.name}` : 'Unknown account'}</span>}
                    {l.isRounding && <p className="text-muted text-sm">Rounding line</p>}
                    {bad && <p className="text-error text-sm">{bad}</p>}
                  </td>
                  {foreign && <>
                    <td>{editable
                      ? <input aria-label={`Currency, line ${n}`} className={cell} maxLength={3} value={l.currency} placeholder={home} readOnly={l.isRounding} onKeyDown={enter(i)} onChange={(e) => edit(i, { currency: e.target.value.toUpperCase() })} />
                      : l.currency}</td>
                    <td className="text-right">{editable
                      ? <input aria-label={`Rate, line ${n}`} className={number} inputMode="decimal" value={l.rate} readOnly={l.isRounding || !l.currency || l.currency === home} onKeyDown={enter(i)} onChange={(e) => edit(i, { rate: e.target.value })} />
                      : l.rate}</td>
                  </>}
                  {(['debit', 'credit'] as const).map((side) => (
                    <td key={side} className="text-right" onPaste={(e) => paste(i, e)}>{editable
                      ? <input aria-label={`${side === 'debit' ? 'Debit' : 'Credit'}, line ${n}`} aria-invalid={!!bad} className={number} inputMode="decimal" value={l[side]}
                          onKeyDown={enter(i)} onBlur={tidy(i, side)} onFocus={(e) => e.target.select()} onChange={(e) => edit(i, { [side]: e.target.value })} />
                      : l[side]}</td>
                  ))}
                  {editable && (
                    <td>
                      <button type="button" aria-label={`Remove line ${n}`} className="grid size-9 pointer-coarse:size-11 cursor-pointer place-items-center rounded-[4px] hover:bg-panel"
                        onClick={() => change({ lines: entry.lines.length > 1 ? entry.lines.filter((_, k) => k !== i) : [blankLine()] })}><X size={16} aria-hidden /></button>
                    </td>
                  )}
                </tr>
              )
            })}
          </tbody>
        </table>
      </div>
      </Card>
      </div>
      <div className="flex min-w-0 flex-col gap-4">
      {(saved || editable) && (
        <Documents files={saved?.attachments ?? []} canAdd={writes} canRemove={editable}
          ready={async () => (editable && (dirty || !saved) ? save() : saved?.id)} done={arrive} />
      )}
      {!!saved?.references.length && (
        <Card title="References">
          <ul className="px-4 py-3">{saved.references.map((r) => <li key={`${r.system} ${r.id}`}>{r.label} ({r.system} {r.id})</li>)}</ul>
        </Card>
      )}
      </div>
      </div>
      {place === 'bottom' && bar}

      {ask === 'post' && (
        <Confirm title="Post this journal?" action="Post journal" onConfirm={onPost} onClose={() => setAsk(undefined)}>
          <p>{company!.legalName}, dated {entry.date}, {home} {formatAmount(sum.debit)}. A posted journal cannot be edited; it can only be reversed.</p>
        </Confirm>
      )}
      {ask === 'discard' && (
        <Confirm title="Discard this draft?" action="Discard draft" onConfirm={onDiscard} onClose={() => setAsk(undefined)}>
          <p>The draft dated {entry.date} of {company!.legalName} is removed. This cannot be undone.</p>
        </Confirm>
      )}
      {(ask === 'reverse' || ask === 'correct') && (
        <Confirm title={ask === 'reverse' ? 'Reverse this journal?' : 'Correct this journal?'} action={ask === 'reverse' ? 'Reverse journal' : 'Reverse and open a new draft'}
          onConfirm={onTakeBack} onClose={() => setAsk(undefined)}>
          <p>GJ-{saved!.journalNumber} of {company!.legalName}. {ask === 'reverse' ? 'A reversing journal is posted.' : 'It is reversed, and a copy opens as a draft for you to correct.'}</p>
          <Field label="Date of the reversal" value={on} onChange={setOn} />
        </Confirm>
      )}
    </div>
  )
}
