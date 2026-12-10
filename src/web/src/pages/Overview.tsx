import { CheckCircle, WarningCircle } from '@phosphor-icons/react'
import { Link } from 'react-router'
import { useSession } from '@/auth/session'
import { NoCompany, useCompany } from '@/frame/company'
import { showDate } from '@/lib/dates'
import { money } from '@/lib/money'
import { Loading, useLoad } from '@/ui/layout'
import { useTitle } from './pages'

// the server's totals are debit positive; these three normally sit on the credit side
const types = [['asset', 'Assets', 1], ['liability', 'Liabilities', -1], ['equity', 'Equity', -1], ['revenue', 'Revenue', -1], ['expense', 'Expenses', 1]] as const

export function Overview() {
  useTitle('Overview')
  const { company, period } = useCompany()
  return (
    <>
      <h1>Overview</h1>
      {!company ? <div className="mt-4"><NoCompany>Add a company in Settings first.</NoCompany></div> : (
        <div className="mt-4 grid gap-8 lg:grid-cols-[minmax(0,3fr)_minmax(0,2fr)]">
          <div className="flex flex-col gap-8">
            <Journals status="draft" title="Drafts" none="No drafts waiting." />
            <Journals status="posted" title="Recently posted" none="Nothing posted yet." />
          </div>
          <div className="flex flex-col gap-4">
            <section>
              <h2>Open period</h2>
              <p>{period ? `${showDate(period.startDate)} to ${showDate(period.endDate)}` : 'No period is open.'}</p>
            </section>
            {period && <Totals periodId={period.id} />}
          </div>
        </div>
      )}
    </>
  )
}

function Journals({ status, title, none }: { status: 'draft' | 'posted'; title: string; none: string }) {
  const { api } = useSession()
  const entityId = useCompany().company!.id
  const list = useLoad(() => api.GET('/api/entities/{entityId}/journals', { params: { path: { entityId }, query: { status, pageSize: 5 } } }), `${entityId} ${status}`)
  const total = Number(list.data?.total ?? 0)
  return (
    <section>
      <h2 className="mb-1">{title}{total > 0 && status === 'draft' && ` (${total})`}</h2>
      {!list.data ? <Loading failed={list.failed} what={title.toLowerCase()} retry={list.reload} />
        : total === 0 ? <p>{none}</p> : (
          <ul>
            {list.data.journals.map((j) => (
              <li key={j.id} className="grid grid-cols-[7rem_minmax(0,1fr)_auto] gap-3 border-b border-line py-2">
                <span>{showDate(j.accountingDate)}</span>
                <Link className="underline" to={`/journals/${j.id}`}>{j.description || 'No description'}</Link>
                <span>{money(j.amount)}</span>
              </li>
            ))}
          </ul>
        )}
      {total > 5 && <Link className="underline" to="/journals">All journals</Link>}
    </section>
  )
}

function Totals({ periodId }: { periodId: string }) {
  const { api } = useSession()
  const entityId = useCompany().company!.id
  const tb = useLoad(() => api.GET('/api/entities/{entityId}/reports/trial-balance', { params: { path: { entityId }, query: { periodId } } }), `${entityId} ${periodId}`)
  if (!tb.data) return <Loading failed={tb.failed} what="totals" retry={tb.reload} />
  const t = tb.data
  const balanced = Number(t.totals.debit) === Number(t.totals.credit) && Number(t.totals.closingBalance) === 0
  return (
    <>
      {balanced
        ? <p className="flex items-center gap-2 text-info"><CheckCircle size={20} aria-hidden />Trial balance balances</p>
        : <p className="flex items-center gap-2 text-error"><WarningCircle size={20} aria-hidden />Trial balance does not balance. Verify the books under Reports.</p>}
      <table className="w-full border-collapse text-left [&_td]:py-1 [&_th]:py-1">
        <caption className="text-left font-semibold">Totals by account type ({t.currency})</caption>
        <tbody>
          {types.map(([key, label, sign]) => (
            <tr key={key} className="border-b border-line">
              <th scope="row" className="font-normal">{label}</th>
              <td className="text-right">{money(sign * Number(t.totalsByType[key] ?? 0))}</td>
            </tr>
          ))}
        </tbody>
      </table>
      {Number(t.unclosedEarnings) !== 0 && <p className="text-muted text-sm">Earlier years' result not yet closed: {money(-Number(t.unclosedEarnings))}</p>}
    </>
  )
}
