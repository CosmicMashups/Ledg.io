import { LockSimple, LockSimpleOpen } from '@phosphor-icons/react'
import { useState } from 'react'
import { toast } from 'sonner'
import { useSession } from '@/auth/session'
import { NoCompany, useCompany } from '@/frame/company'
import { rolesIn } from '@/lib/access'
import { capital, nextFiscalYearStart } from '@/lib/accounts'
import { showDate, today } from '@/lib/dates'
import { problemText } from '@/lib/problem'
import { Button, Field, IconButton } from '@/ui/controls'
import { Loading, PageHead, Panel, Badge, Split, Table, useChips, useLoad, useSort } from '@/ui/layout'
import { useTitle } from './pages'
import { Closing, type Ask } from './Closing'

type Period = Extract<Ask, { what: string }>['period']

function PeriodTable({ year, periods, approves, ask }: { year: number; periods: Period[]; approves: boolean; ask: (ask: Ask) => void }) {
  const order = useSort<Period>([(p) => p.startDate, (p) => p.endDate, (p) => p.status])
  return (
    <Table order={order} label={`Periods of fiscal year ${year}`} head={approves ? ['From', 'To', 'Status', 'Action'] : ['From', 'To', 'Status']}>
      {order.apply(periods).map((p) => (
        <tr key={p.id}><td>{showDate(p.startDate)}</td><td>{showDate(p.endDate)}</td><td><Badge tone={p.status === 'open' ? 'ok' : p.status === 'closed' ? 'plain' : 'warn'}>{capital(p.status.replace('_', ' '))}</Badge></td>
          {approves && <td>
            {p.status === 'open' && <IconButton label={`Close ${showDate(p.startDate)} to ${showDate(p.endDate)}`} tip="Close" icon={<LockSimple size={18} aria-hidden />} onPress={() => ask({ what: 'close', period: p })} />}
            {p.status === 'closed' && <IconButton label={`Reopen ${showDate(p.startDate)} to ${showDate(p.endDate)}`} tip="Reopen" icon={<LockSimpleOpen size={18} aria-hidden />} onPress={() => ask({ what: 'reopen', period: p })} />}
          </td>}
        </tr>
      ))}
    </Table>
  )
}

export function Periods({ isAdmin }: { isAdmin: boolean }) {
  useTitle('Periods')
  const { api } = useSession()
  const { company, reload: reloadFrame } = useCompany()
  const entityId = company?.id ?? ''
  const periods = useLoad(async () => (entityId ? api.GET('/api/entities/{entityId}/periods', { params: { path: { entityId } } }) : { data: [] }), entityId)
  const [adding, setAdding] = useState(false)
  const [ask, setAsk] = useState<Ask>()
  const me = useLoad(() => api.GET('/api/me'), 'me')
  const approves = !!me.data && rolesIn(me.data, entityId).includes('approver')
  const start = nextFiscalYearStart(periods.data ?? [], today())
  const years = [...new Set(periods.data?.map((p) => Number(p.fiscalYear)))].sort((a, b) => b - a)

  const status = useChips<Period>('Status', periods.data ?? [], [['Open', (p) => p.status === 'open'], ['Closed', (p) => p.status !== 'open']])
  const shown = (year: number) => (periods.data ?? []).filter((p) => Number(p.fiscalYear) === year && status.keep(p))

  return (
    <>
      <PageHead title="Periods">
        {isAdmin && company && periods.data && <Button onPress={() => setAdding(true)}>New fiscal year</Button>}
      </PageHead>
      {company && <Closing key={entityId} ask={ask} done={() => setAsk(undefined)} changed={() => { periods.reload(); reloadFrame() }} />}
      <Split panel={adding && company && (
        <Panel title="New fiscal year" action="Create fiscal year" onClose={() => setAdding(false)} onSave={async (v) => {
          const { error, response } = await api.POST('/api/entities/{entityId}/fiscal-years', {
            params: { path: { entityId } }, body: { fiscalYear: Number(v.get('year')), startDate: String(v.get('start')) },
          })
          if (!response.ok) return problemText(error, response.status)
          setAdding(false)
          periods.reload()
          reloadFrame()
          toast.success('Fiscal year created')
        }}>
          <Field label="Start date" name="start" type="date" isRequired defaultValue={start} hint="The first day of a month. It makes twelve monthly periods." />
          <Field label="Fiscal year" name="year" type="number" isRequired defaultValue={start.slice(0, 4)} hint="The calendar year it starts or ends in." />
        </Panel>
      )}>
        {!company ? <NoCompany>Add a company in Settings first.</NoCompany>
          : !periods.data ? <Loading failed={periods.failed} what="periods" retry={periods.reload} />
            : years.length === 0 ? <p>No fiscal year yet.{isAdmin && ' Create one so entries can be dated.'}</p>
              : [periods.failed && <Loading key="failed" failed what="periods" retry={periods.reload} />, years.length > 0 && <div key="chips" className="mb-4">{status.chips}</div>,
                years.every((year) => !shown(year).length) && <p key="none" role="status">No period matches.</p>,
                ...years.filter((year) => shown(year).length).map((year) => (
                <section key={year} className="mb-6">
                  <h2 className="mb-1">Fiscal year {year}</h2>
                  <PeriodTable year={year} periods={shown(year)} approves={approves} ask={setAsk} />
                </section>
              ))]}
      </Split>
    </>
  )
}
