import { CheckCircle, WarningCircle } from '@phosphor-icons/react'
import { type ChangeEvent, Fragment, useRef, useState } from 'react'
import { Link, Navigate, useParams, useSearchParams } from 'react-router'
import { useSession } from '@/auth/session'
import { NoCompany, useCompany } from '@/frame/company'
import { showDate, today } from '@/lib/dates'
import { sum } from '@/lib/figures'
import { parseDate } from '@/lib/journal'
import { money, saveFile } from '@/lib/money'
import { problemText } from '@/lib/problem'
import { Button, Field, Problem } from '@/ui/controls'
import { Badge, Card, Loading, PageHead, Select, Table, useChips, Tabs, useLoad, useSort } from '@/ui/layout'
import { useEnterOnChange } from '@/ui/motion'
import { useTitle } from '../pages'

const tabs: [string, string][] = [['trial-balance', 'Trial balance'], ['general-ledger', 'General ledger'], ['changes', 'Changes since close'], ['books', 'Books'], ['verify', 'Verify books']]

export function Reports() {
  const { tab } = useParams()
  const { company } = useCompany()
  useTitle('Reports')
  const content = useRef<HTMLDivElement>(null)
  useEnterOnChange(content, tab, { x: 12 })
  if (!tabs.some(([id]) => id === tab)) return <Navigate to="/reports/trial-balance" replace />
  return (
    <>
      <PageHead title="Reports" />
      <Card className="mt-4">
      <div className="px-3 [&_nav]:mt-0"><Tabs label="Reports" base="/reports" tabs={tabs} /></div>
      <div ref={content} className="p-4">
        {!company ? <NoCompany>Add a company in Settings first.</NoCompany>
          : tab === 'trial-balance' ? <TrialBalance />
            : tab === 'general-ledger' ? <GeneralLedger />
              : tab === 'changes' ? <Changes />
                : tab === 'books' ? <Books /> : <Verify />}
      </div>
      </Card>
    </>
  )
}

const formats = ['xlsx', 'csv', 'html', 'pdf']

/** One button per file format. The file is fetched with the sign-in, then handed to the browser to save. */
function Export({ name, label, fetch }: {
  name: string; label: string
  fetch: (format: string) => Promise<{ data?: unknown; error?: unknown; response: Response }>
}) {
  const [problem, setProblem] = useState('')
  const [busy, setBusy] = useState('')
  return (
    <div className="flex flex-col gap-1">
      <div role="group" aria-label={label} className="flex flex-wrap items-center gap-2">
        {formats.map((format) => (
          <Button key={format} variant="quiet" isPending={busy === format} onPress={async () => {
            setBusy(format)
            setProblem('')
            try {
              const { data, error, response } = await fetch(format)
              if (response.ok) saveFile(data as Blob, `${name}.${format}`)
              else setProblem(problemText(error, response.status))
            } catch {
              setProblem('The file did not arrive. Check your connection and try again.')
            }
            setBusy('')
          }}>{format.toUpperCase()}</Button>
        ))}
      </div>
      <Problem>{problem}</Problem>
    </div>
  )
}

const kinds = [['asset', 'Assets'], ['liability', 'Liabilities'], ['equity', 'Equity'], ['revenue', 'Revenue'], ['expense', 'Expenses']] as const
const columns = ['openingBalance', 'debit', 'credit', 'closingBalance'] as const

const totalRow = 'border-t-[3px] border-double border-ink font-semibold'

function TrialBalance() {
  const { api } = useSession()
  const { company, period } = useCompany()
  const entityId = company!.id
  const periods = useLoad(() => api.GET('/api/entities/{entityId}/periods', { params: { path: { entityId } } }), entityId)
  const [chosen, setChosen] = useState('')
  const periodId = chosen || period?.id || periods.data?.at(-1)?.id || ''
  const tb = useLoad(async () => (periodId
    ? api.GET('/api/entities/{entityId}/reports/trial-balance', { params: { path: { entityId }, query: { periodId } } })
    : { data: undefined }), `${entityId} ${periodId}`)

  type Row = NonNullable<typeof tb.data>['rows'][number]
  // accounts sort within their type, so the subtotals stay true
  const order = useSort<Row>([(r) => `${r.code} ${r.name}`, ...columns.map((c) => (r: Row) => Number(r[c]))])

  const type = useChips<Row>('Account type', tb.data?.rows ?? [], kinds.map(([kind, name]) => [name, (r: Row) => r.accountType === kind] as const))

  if (!periods.data) return <Loading failed={periods.failed} what="periods" retry={periods.reload} />
  if (!periods.data.length) return <p>No fiscal year yet, so there is nothing to report.</p>
  const t = tb.data
  return (
    <>
      <div className="flex flex-wrap items-end justify-between gap-3">
        <Select label="Period" value={periodId} onChange={(e) => setChosen(e.target.value)}>
          {periods.data.map((p) => <option key={p.id} value={p.id}>{showDate(p.startDate)} to {showDate(p.endDate)}</option>)}
        </Select>
        {t && Number(t.totals.debit) === Number(t.totals.credit) && !!t.rows.length && (
          <span className="mr-auto mb-1.5"><Badge tone="ok" icon={<CheckCircle size={14} aria-hidden />}>Debits equal credits</Badge></span>
        )}
        {t && <Export name="trial-balance" label="Download trial balance" fetch={(format) =>
          api.GET('/api/entities/{entityId}/reports/trial-balance/export', { params: { path: { entityId }, query: { periodId, asOf: t.asOf, format } }, parseAs: 'blob' })} />}
      </div>
      <div className="mt-4">
        {!t ? <Loading failed={tb.failed} what="trial balance" retry={tb.reload} />
          : !t.rows.length ? <p>Nothing is posted up to this period.</p> : (
            <>
            <div className="mb-3">{type.chips}</div>
            <Table order={order} flush label="Trial balance" figures={[1, 2, 3, 4]} head={['Account', `Opening (${t.currency})`, 'Debit', 'Credit', 'Closing']}>
              {kinds.map(([kind, name]) => {
                const of = t.rows.filter((r) => r.accountType === kind && type.keep(r))
                return !of.length ? null : (
                  <Fragment key={kind}>
                    <tr className="bg-panel/50"><th scope="rowgroup" colSpan={5} className="border-b border-line px-4 py-1.5 text-left text-sm">{name}</th></tr>
                    {order.apply(of).map((r) => (
                      <tr key={r.accountId}>
                        <td className="pl-8!"><Link className="underline" to={`/reports/general-ledger?account=${r.accountId}&from=${t.from}&to=${t.to}`}>{r.code} {r.name}</Link></td>
                        {columns.map((c) => <td key={c} className="text-right">{money(r[c])}</td>)}
                      </tr>
                    ))}
                    <tr className="font-semibold text-muted">
                      <td>Total {name.toLowerCase()}</td>
                      {columns.map((c) => <td key={c} className="text-right">{money(sum(of.map((r) => r[c])))}</td>)}
                    </tr>
                  </Fragment>
                )
              })}
              {!type.on && Number(t.unclosedEarnings) !== 0 && (
                <tr><td>Unclosed earnings (calculated)</td><td className="text-right">{money(t.unclosedEarnings)}</td><td /><td /><td className="text-right">{money(t.unclosedEarnings)}</td></tr>
              )}
              {!type.on && (
                <tr className={totalRow}>
                  <td>Total</td>
                  {[t.totals.openingBalance, t.totals.debit, t.totals.credit, t.totals.closingBalance].map((v, i) => <td key={i} className="text-right">{money(v)}</td>)}
                </tr>
              )}
            </Table>
            </>
          )}
      </div>
    </>
  )
}

/** The two dates of a report, read as typed; a date half typed asks for nothing yet. */
function useRange(from: string, to: string) {
  const [typed, setTyped] = useState({ from: from ? showDate(from) : '', to: to ? showDate(to) : '' })
  return {
    from: parseDate(typed.from, today()), to: parseDate(typed.to, today()),
    fields: (
      <>
        <Field label="From date" value={typed.from} onChange={(v) => setTyped((t) => ({ ...t, from: v }))} />
        <Field label="To date" value={typed.to} onChange={(v) => setTyped((t) => ({ ...t, to: v }))} />
      </>
    ),
  }
}

function GeneralLedger() {
  const { api } = useSession()
  const { company, period } = useCompany()
  const entityId = company!.id
  const [search, setSearch] = useSearchParams()
  const accounts = useLoad(() => api.GET('/api/entities/{entityId}/accounts', { params: { path: { entityId } } }), entityId)
  const accountId = search.get('account') ?? ''
  const range = useRange(search.get('from') ?? period?.startDate ?? '', search.get('to') ?? period?.endDate ?? '')
  const [page, setPage] = useState(1)
  const { from, to } = range
  const ask = `${entityId} ${accountId} ${from} ${to} ${page}`
  const [refused, setRefused] = useState({ ask: '', text: '' })
  const ledger = useLoad(async () => {
    if (!accountId || !from || !to) return { data: undefined }
    const { data, error, response } = await api.GET('/api/entities/{entityId}/reports/general-ledger', { params: { path: { entityId }, query: { accountId, from, to, page } } })
    setRefused({ ask, text: data ? '' : problemText(error, response.status) })
    return { data }
  }, ask)

  type Entry = NonNullable<typeof ledger.data>['rows'][number]
  const order = useSort<Entry>([(r) => r.date, (r) => Number(r.journalNumber), (r) => r.description || '', (r) => Number(r.debit), (r) => Number(r.credit), (r) => Number(r.balance)])

  if (!accounts.data) return <Loading failed={accounts.failed} what="accounts" retry={accounts.reload} />
  const g = ledger.data
  const pages = g ? Math.max(1, Math.ceil(Number(g.total) / Number(g.pageSize))) : 1
  return (
    <>
      <div className="grid gap-3 sm:grid-cols-[minmax(0,2fr)_minmax(0,1fr)_minmax(0,1fr)]">
        <Select label="Account" value={accountId} onChange={(e) => { setPage(1); setSearch((s) => { s.set('account', e.target.value); return s }, { replace: true }) }}>
          <option value="">Choose an account</option>
          {accounts.data.map((a) => <option key={a.id} value={a.id}>{a.code} {a.name}</option>)}
        </Select>
        {range.fields}
      </div>
      <div className="mt-4">
        {!accountId || !from || !to ? <p>Choose an account and both dates.</p>
          : !g ? (refused.ask === ask && refused.text ? <Problem>{refused.text}</Problem> : <Loading failed={ledger.failed} what="ledger" retry={ledger.reload} />) : (
            <>
              <Table order={order} flush label="General ledger" figures={[3, 4, 5]} head={['Date', 'Journal', 'Description', `Debit (${g.currency})`, 'Credit', 'Balance']}>
                <tr><td colSpan={5}>Opening balance</td><td className="text-right">{money(g.openingBalance)}</td></tr>
                {order.apply(g.rows).map((r) => (
                  <tr key={`${r.journalId} ${r.lineNo}`}>
                    <td className="whitespace-nowrap">{showDate(r.date)}</td>
                    <td className="whitespace-nowrap"><Link className="underline" to={`/journals/${r.journalId}`}>GJ-{r.journalNumber}</Link></td>
                    <td>{r.description}</td>
                    {[r.debit, r.credit, r.balance].map((v, i) => <td key={i} className="text-right">{money(v)}</td>)}
                  </tr>
                ))}
                <tr className={totalRow}>
                  <td colSpan={3}>Totals and closing balance</td>
                  {[g.debit, g.credit, g.closingBalance].map((v, i) => <td key={i} className="text-right">{money(v)}</td>)}
                </tr>
              </Table>
              {pages > 1 && <Pager page={page} pages={pages} go={setPage} sorted={!!order.sort} />}
            </>
          )}
      </div>
    </>
  )
}

function Pager({ page, pages, go, sorted }: { page: number; pages: number; go: (page: number) => void; sorted: boolean }) {
  return (
    <div className="mt-3 flex items-center gap-3">
      <Button variant="quiet" isDisabled={page === 1} onPress={() => go(page - 1)}>Previous</Button>
      <p role="status">Page {page} of {pages}{sorted && '. Sorting covers this page only.'}</p>
      <Button variant="quiet" isDisabled={page >= pages} onPress={() => go(page + 1)}>Next</Button>
    </div>
  )
}

function Changes() {
  const { api } = useSession()
  const entityId = useCompany().company!.id
  const [page, setPage] = useState(1)
  const changes = useLoad(() => api.GET('/api/entities/{entityId}/reports/changes-since-close', { params: { path: { entityId }, query: { page } } }), `${entityId} ${page}`)
  const c = changes.data
  const order = useSort<NonNullable<typeof c>['journals'][number]>([(j) => j.date, (j) => Number(j.journalNumber), (j) => j.description || '', (j) => Number(j.amount)])
  if (!c) return <Loading failed={changes.failed} what="changes" retry={changes.reload} />
  if (!c.lastClose) return <p>No period has been closed yet, so there is nothing to compare with.</p>
  const pages = Math.max(1, Math.ceil(Number(c.total) / Number(c.pageSize)))
  return (
    <>
      <p>Posted since the close of {new Date(c.lastClose.closedAt).toLocaleString('en-GB')}.</p>
      {!c.journals.length ? <p className="mt-2">Nothing has been posted since.</p> : (
        <div className="mt-3">
          <Table order={order} flush label="Changes since close" figures={[3]} head={['Date', 'Journal', 'Description', 'Amount']}>
            {order.apply(c.journals).map((j) => (
              <tr key={j.journalId}>
                <td className="whitespace-nowrap">{showDate(j.date)}</td>
                <td className="whitespace-nowrap"><Link className="underline" to={`/journals/${j.journalId}`}>GJ-{j.journalNumber}</Link></td>
                <td>{j.description}{j.reversesJournalId && ' (reversal)'}</td>
                <td className="text-right">{money(j.amount)}</td>
              </tr>
            ))}
          </Table>
        </div>
      )}
      {pages > 1 && <Pager page={page} pages={pages} go={setPage} sorted={!!order.sort} />}
    </>
  )
}

function Books() {
  const { api } = useSession()
  const { company, period } = useCompany()
  const entityId = company!.id
  const me = useLoad(() => api.GET('/api/me'), 'me')
  const range = useRange(period ? `${period.startDate.slice(0, 4)}-01-01` : '', today())
  const { from, to } = range
  const books = [
    ['general-journal', 'General journal', '/api/entities/{entityId}/reports/books/general-journal'],
    ['general-ledger', 'General ledger', '/api/entities/{entityId}/reports/books/general-ledger'],
    // names users and roles, so the server gives it to the administrator only
    ...(me.data?.isAdmin ? [['audit-trail', 'Audit trail', '/api/entities/{entityId}/reports/books/audit-trail']] : []),
  ] as const
  return (
    <>
      <div className="grid max-w-md grid-cols-2 gap-3">{range.fields}</div>
      {!from || !to ? <p className="mt-4">Give both dates.</p> : (
        <ul className="mt-4 max-w-xl">
          {books.map(([name, label, path]) => (
            <li key={name} className="flex flex-wrap items-center justify-between gap-3 border-b border-line py-3">
              <h2>{label}</h2>
              <Export name={name} label={`Download ${label.toLowerCase()}`} fetch={(format) =>
                api.GET(path as '/api/entities/{entityId}/reports/books/general-journal', { params: { path: { entityId }, query: { from, to, format } }, parseAs: 'blob' })} />
            </li>
          ))}
        </ul>
      )}
    </>
  )
}

type Digest = { ledgerSeq?: number; ledgerHash?: string; auditSeq?: number; auditHash?: string }
const parts = [['ledger', 'Ledger'], ['audit', 'Audit trail'], ['documents', 'Documents']] as const

function Verify() {
  const { api } = useSession()
  const entityId = useCompany().company!.id
  const [digest, setDigest] = useState<Digest>()
  const [content, setContent] = useState(false)
  const [result, setResult] = useState<Record<string, string>>()
  const [problem, setProblem] = useState('')
  const [busy, setBusy] = useState(false)
  const read = async (e: ChangeEvent<HTMLInputElement>) => {
    setResult(undefined)
    setProblem('')
    setDigest(undefined)
    const file = e.target.files?.[0]
    if (!file) return
    try {
      const d = JSON.parse(await file.text()) as Digest
      if (typeof d.auditSeq !== 'number' || !d.auditHash) throw new Error()
      setDigest(d)
    } catch {
      setProblem('That file is not a digest saved when a period was closed.')
    }
  }
  const run = async () => {
    setBusy(true)
    setProblem('')
    setResult(undefined)
    try {
      const query = {
        content: content || undefined, auditSeq: digest?.auditSeq, auditHash: digest?.auditHash,
        ledgerSeq: digest?.ledgerSeq, ledgerHash: digest?.ledgerHash ?? undefined,
      }
      const { data, error, response } = await api.GET('/api/entities/{entityId}/verify', { params: { path: { entityId }, query } })
      if (response.ok) setResult(data as unknown as Record<string, string>)
      else setProblem(problemText(error, response.status))
    } catch {
      setProblem('The check did not finish. Check your connection and try again.')
    }
    setBusy(false)
  }
  return (
    <div className="flex max-w-xl flex-col items-start gap-3">
      <p>Checks that nothing posted or recorded has been altered since it was written.</p>
      <label className="flex flex-col gap-1 font-medium">
        Digest saved at a period close (optional)
        <input type="file" accept="application/json,.json" onChange={read} className="min-h-9 pointer-coarse:min-h-11 font-normal" />
      </label>
      <label className="flex min-h-6 pointer-coarse:min-h-11 items-center gap-2">
        <input type="checkbox" className="size-4 accent-primary" checked={content} onChange={(e) => setContent(e.target.checked)} />
        Also read every document and compare it (slower)
      </label>
      <Button isPending={busy} onPress={run}>Verify books</Button>
      <Problem>{problem}</Problem>
      {result && (
        <ul className="w-full">
          {parts.map(([key, label]) => (
            <li key={key} className={`flex items-center gap-2 border-b border-line py-2 ${result[key] === 'OK' ? 'text-ok' : 'text-error'}`}>
              {result[key] === 'OK' ? <CheckCircle size={20} aria-hidden /> : <WarningCircle size={20} aria-hidden />}
              <span className="font-medium text-ink">{label}</span>
              <span>{result[key] === 'OK' ? 'Intact' : `Problem: ${result[key]}`}</span>
            </li>
          ))}
        </ul>
      )}
    </div>
  )
}
