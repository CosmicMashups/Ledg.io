import { ArrowDown, ArrowUp, CheckCircle, Circle, PencilSimple, WarningCircle } from '@phosphor-icons/react'
import { type ReactNode, useRef } from 'react'
import { Link } from 'react-router'
import type { components } from '@/api/schema'
import { useSession } from '@/auth/session'
import { NoCompany, useCompany } from '@/frame/company'
import { showDate, today } from '@/lib/dates'
import { daysLeft, performance, recentPeriods, sum } from '@/lib/figures'
import { money } from '@/lib/money'
import { Badge, Card, Loading, PageHead, Table, useLoad, useSort } from '@/ui/layout'
import { useEnterOnChange } from '@/ui/motion'
import { Chart } from './Chart'
import { useTitle } from './pages'

type Period = components['schemas']['Period']
type TrialBalance = components['schemas']['TrialBalance']

// the server's totals are debit positive; these three normally sit on the credit side
const types = [['asset', 'Assets', 1], ['liability', 'Liabilities', -1], ['equity', 'Equity', -1], ['revenue', 'Revenue', -1], ['expense', 'Expenses', 1]] as const

export function Overview() {
  useTitle('Overview')
  const { company, period } = useCompany()
  return (
    <>
      <PageHead title="Overview" note={period ? `Where the open period stands, as of ${showDate(today())}` : undefined} />
      {!company ? <div className="mt-4"><NoCompany>Add a company in Settings first.</NoCompany></div> : (
        <div className="mt-4 flex flex-col gap-4">
          {period ? <Standing key={period.id} period={period} /> : <p>No period is open.</p>}
          <div className="grid gap-4 xl:grid-cols-[minmax(0,2fr)_minmax(0,1fr)]">
            <Journals status="draft" title="Drafts" none="No drafts waiting." />
            <Journals status="posted" title="Recently posted" none="Nothing posted yet." />
          </div>
        </div>
      )}
    </>
  )
}

/** The open period: its figures, how they compare, the balances and what is left before closing. */
function Standing({ period }: { period: Period }) {
  const { api } = useSession()
  const entityId = useCompany().company!.id
  const read = (periodId: string) => api.GET('/api/entities/{entityId}/reports/trial-balance', { params: { path: { entityId }, query: { periodId } } })
  const history = useLoad(async () => {
    const periods = await api.GET('/api/entities/{entityId}/periods', { params: { path: { entityId } } })
    if (!periods.data) return { data: undefined }
    const shown = recentPeriods(periods.data, period.id, 6)
    const answers = await Promise.all(shown.map((p) => read(p.id)))
    if (answers.some((a) => !a.data)) return { data: undefined }
    return { data: shown.map((p, i) => ({ period: p, tb: answers[i].data! })) }
  }, `${entityId} ${period.id}`)
  const drafts = useLoad(() => api.GET('/api/entities/{entityId}/journals', {
    params: { path: { entityId }, query: { status: 'draft', from: period.startDate, to: period.endDate, pageSize: 100 } },
  }), `${entityId} ${period.id}`)
  const figures = useRef<HTMLDivElement>(null)
  useEnterOnChange(figures, !!history.data, {})

  if (!history.data?.length || !drafts.data)
    return <Loading failed={history.failed || drafts.failed} what="figures" retry={() => { history.reload(); drafts.reload() }} />
  const now = history.data.at(-1)!.tb, before = history.data.at(-2)?.tb
  const here = performance(now.rows), then = before && performance(before.rows)
  const waiting = Number(drafts.data.total)
  const amounts = drafts.data.journals
  const balanced = Number(now.totals.debit) === Number(now.totals.credit) && Number(now.totals.closingBalance) === 0

  return (
    <div ref={figures} className="flex flex-col gap-4">
      <Card>
        <dl className="grid sm:grid-cols-2 xl:grid-cols-4 [&>div]:border-line [&>div]:px-4 [&>div]:py-3 max-sm:[&>div+div]:border-t xl:[&>div+div]:border-l">
          <Figure label="Revenue this period" value={money(here.revenue)}><Change from={then?.revenue} to={here.revenue} good="up" /></Figure>
          <Figure label="Expenses this period" value={money(here.expense)}><Change from={then?.expense} to={here.expense} good="down" /></Figure>
          <Figure label="Net income this period" value={money(here.net)}>{now.currency}, before closing entries</Figure>
          <Figure label="Drafts in this period" value={String(waiting)} warn={waiting > 0}>
            {waiting === 0 ? 'Nothing waiting' : amounts.length === waiting ? `${money(sum(amounts.map((j) => j.amount)))} not yet in the books` : 'Not yet in the books'}
          </Figure>
        </dl>
      </Card>

      <div className="grid gap-4 xl:grid-cols-[minmax(0,2fr)_minmax(0,1fr)]">
        <Card title="Revenue and expenses" note={`${now.currency}, by period`}>
          <Chart points={history.data.map(({ period: p, tb }) => ({ label: showDate(p.startDate).slice(2), ...performance(tb.rows) }))} />
        </Card>
        <Balances tb={now} balanced={balanced} />
      </div>

      <Card title="Closing the period" note={`${daysLeft(period.endDate, today())} days left`}>
        <ul className="grid gap-x-6 px-4 py-2 sm:grid-cols-2 xl:grid-cols-4">
          <Step state={balanced ? 'done' : 'blocked'}>{balanced ? 'Trial balance agrees' : 'Trial balance does not agree'}</Step>
          <Step state={waiting ? 'blocked' : 'done'}>{waiting ? `${waiting} ${waiting === 1 ? 'draft' : 'drafts'} to post or discard` : 'No drafts in the way'}</Step>
          <Step><Link className="underline" to="/reports/books">Export the books</Link></Step>
          <Step><Link className="underline" to="/periods">Close the period</Link></Step>
        </ul>
      </Card>
    </div>
  )
}

function Figure({ label, value, warn, children }: { label: string; value: string; warn?: boolean; children: ReactNode }) {
  return (
    <div>
      <dt className="text-muted text-sm">{label}</dt>
      <dd className={`text-2xl font-semibold ${warn ? 'text-warn' : ''}`}>{value}</dd>
      <dd className="text-muted text-sm">{children}</dd>
    </div>
  )
}

/** The difference from the period before, said with an arrow and in words, not by colour alone. */
function Change({ from, to, good }: { from?: number; to: number; good: 'up' | 'down' }) {
  if (from === undefined) return <>No earlier period to compare</>
  const difference = sum([to, -from])
  if (!difference) return <>Same as the period before</>
  const Icon = difference > 0 ? ArrowUp : ArrowDown
  return (
    <>
      <span className={(difference > 0) === (good === 'up') ? 'text-info' : 'text-warn'}>
        <Icon size={14} aria-hidden className="mr-1 inline align-text-bottom" />{money(Math.abs(difference))} {difference > 0 ? 'more' : 'less'}
      </span> than the period before
    </>
  )
}

function Balances({ tb, balanced }: { tb: TrialBalance; balanced: boolean }) {
  return (
    <Card title="Balances" actions={balanced
      ? <Badge tone="info" icon={<CheckCircle size={14} aria-hidden />}>Trial balance balances</Badge>
      : <Badge tone="error" icon={<WarningCircle size={14} aria-hidden />}>Does not balance. Verify the books under Reports.</Badge>}>
      <table className="w-full border-collapse text-left [&_td]:px-4 [&_td]:py-3 [&_th]:px-4 [&_th]:py-3">
        <caption className="sr-only">Totals by account type ({tb.currency})</caption>
        <tbody>
          {types.map(([key, label, sign]) => (
            <tr key={key} className="border-b border-line last:border-b-0">
              <th scope="row" className="font-normal">{label}</th>
              <td className="text-right">{money(sign * Number(tb.totalsByType[key] ?? 0))}</td>
            </tr>
          ))}
        </tbody>
      </table>
      {Number(tb.unclosedEarnings) !== 0 && <p className="border-t border-line px-4 py-2 text-muted text-sm">Earlier years' result not yet closed: {money(-Number(tb.unclosedEarnings))}</p>}
    </Card>
  )
}

function Step({ state, children }: { state?: 'done' | 'blocked'; children: ReactNode }) {
  return (
    <li className="flex min-h-9 pointer-coarse:min-h-11 items-center gap-2">
      {state === 'done' ? <CheckCircle size={20} aria-hidden className="shrink-0 text-info" />
        : state === 'blocked' ? <WarningCircle size={20} aria-hidden className="shrink-0 text-warn" />
          : <Circle size={20} aria-hidden className="shrink-0 text-muted" />}
      {children}
    </li>
  )
}

function Journals({ status, title, none }: { status: 'draft' | 'posted'; title: string; none: string }) {
  const { api } = useSession()
  const { company } = useCompany()
  const entityId = company!.id
  const list = useLoad(() => api.GET('/api/entities/{entityId}/journals', { params: { path: { entityId }, query: { status, pageSize: 5 } } }), `${entityId} ${status}`)
  const total = Number(list.data?.total ?? 0)
  const order = useSort<NonNullable<typeof list.data>['journals'][number]>([(j) => j.accountingDate, (j) => j.description || '', (j) => Number(j.amount)])
  return (
    <Card title={title} actions={total > 5 ? <Link className="underline" to={`/journals?status=${status}`}>View all {total}</Link> : undefined}>
      {!list.data ? <div className="p-4"><Loading failed={list.failed} what={title.toLowerCase()} retry={list.reload} /></div>
        : total === 0 ? <p className="p-4 text-muted">{none}</p> : (
          <Table order={order} flush label={title} figures={[2]} head={['Date', 'Description', `Amount (${company!.functionalCurrency})`]}>
            {order.apply(list.data.journals).map((j) => (
              <tr key={j.id}>
                <td className="whitespace-nowrap">{showDate(j.accountingDate)}</td>
                <td>
                  <Link className="underline" to={`/journals/${j.id}`}>{status === 'draft' && <PencilSimple size={14} aria-hidden className="mr-1.5" />}{j.description || 'No description'}</Link>
                </td>
                <td className="text-right">{money(j.amount)}</td>
              </tr>
            ))}
          </Table>
        )}
    </Card>
  )
}
