import { useState } from 'react'
import { Link } from 'react-router'
import { useSession } from '@/auth/session'
import { NoCompany, useCompany } from '@/frame/company'
import { rolesIn } from '@/lib/access'
import { showDate, today } from '@/lib/dates'
import { parseDate } from '@/lib/journal'
import { money } from '@/lib/money'
import { Button, Field } from '@/ui/controls'
import { Loading, PageHead, Select, Table, useLoad } from '@/ui/layout'
import { useTitle } from '../pages'

export function JournalList() {
  useTitle('Journals')
  const { api } = useSession()
  const { company } = useCompany()
  const entityId = company?.id ?? ''
  const me = useLoad(() => api.GET('/api/me'), 'me')
  const [filter, setFilter] = useState({ status: '', from: '', to: '', q: '', page: 1 })
  const set = (change: Partial<typeof filter>) => setFilter((f) => ({ ...f, page: 1, ...change }))
  // a date that cannot be read filters nothing, and says so
  const unread = (typed: string) => (typed && !parseDate(typed, today()) ? 'Give the date like 10 Dec 2026.' : undefined)
  const query = {
    status: filter.status || undefined, from: parseDate(filter.from, today()), to: parseDate(filter.to, today()),
    q: filter.q || undefined, page: filter.page,
  }
  const list = useLoad(async () => (entityId
    ? api.GET('/api/entities/{entityId}/journals', { params: { path: { entityId }, query } })
    : { data: undefined }), `${entityId} ${JSON.stringify(query)}`)
  const writes = !!me.data && rolesIn(me.data, entityId).some((r) => r === 'preparer' || r === 'approver')
  const total = Number(list.data?.total ?? 0), pages = Math.max(1, Math.ceil(total / Number(list.data?.pageSize ?? 100)))

  return (
    <>
      <PageHead title="Journals">
        {writes && <Link to="/journals/new" className="flex min-h-9 pointer-coarse:min-h-11 items-center rounded-[4px] bg-primary px-4 font-medium text-on-primary hover:bg-primary-hover">New journal</Link>}
      </PageHead>
      {!company ? <div className="mt-4"><NoCompany>Add a company in Settings first.</NoCompany></div> : (
        <>
          <div className="mt-4 grid gap-3 sm:grid-cols-2 lg:grid-cols-4">
            <Select label="Status" value={filter.status} onChange={(e) => set({ status: e.target.value })}>
              <option value="">All</option>
              <option value="draft">Drafts</option>
              <option value="posted">Posted</option>
            </Select>
            <Field label="From date" error={unread(filter.from)} value={filter.from} onChange={(from) => set({ from })} />
            <Field label="To date" error={unread(filter.to)} value={filter.to} onChange={(to) => set({ to })} />
            <Field label="Search" type="search" value={filter.q} onChange={(q) => set({ q })} />
          </div>
          <div className="mt-4">
            {list.failed && <Loading failed what="journals" retry={list.reload} />}
            {!list.data ? !list.failed && <Loading failed={false} what="journals" retry={list.reload} />
              : total === 0 ? <p role="status">{Object.values(filter).some((v) => typeof v === 'string' && v) ? 'No journal matches.' : 'No journals yet.'}</p>
                : (
                  <>
                    <Table label="Journals" figures={[3]} head={['Date', 'Number', 'Description', `Amount (${company.functionalCurrency})`, 'Status']}>
                      {list.data.journals.map((j) => (
                        <tr key={j.id}>
                          <td className="whitespace-nowrap">{showDate(j.accountingDate)}</td>
                          <td className="whitespace-nowrap">{j.journalNumber ? `GJ-${j.journalNumber}` : ''}</td>
                          <td><Link to={`/journals/${j.id}`} className="underline">{j.description || 'No description'}</Link></td>
                          <td className="text-right">{money(j.amount)}</td>
                          <td className="whitespace-nowrap">{j.status === 'draft' ? 'Draft' : j.reversed ? 'Posted, reversed' : 'Posted'}</td>
                        </tr>
                      ))}
                    </Table>
                    {pages > 1 && (
                      <div className="mt-3 flex items-center gap-3">
                        <Button variant="quiet" isDisabled={filter.page === 1} onPress={() => set({ page: filter.page - 1 })}>Previous</Button>
                        <p role="status">Page {filter.page} of {pages}</p>
                        <Button variant="quiet" isDisabled={filter.page >= pages} onPress={() => set({ page: filter.page + 1 })}>Next</Button>
                      </div>
                    )}
                  </>
                )}
          </div>
        </>
      )}
    </>
  )
}
