import { ArrowUUpLeft, CaretRight, Check, PencilSimple } from '@phosphor-icons/react'
import { Fragment, useRef, useState } from 'react'
import { Link, useSearchParams } from 'react-router'
import { useSession } from '@/auth/session'
import { NoCompany, useCompany } from '@/frame/company'
import { showDate, today } from '@/lib/dates'
import { groupJournals } from '@/lib/figures'
import { parseDate } from '@/lib/journal'
import { money } from '@/lib/money'
import { Button, Field } from '@/ui/controls'
import { Badge, Card, Loading, PageHead, Table, useLoad, useSort } from '@/ui/layout'
import { useEnterOnChange } from '@/ui/motion'
import { useTitle } from '../pages'

const tabs = [['', 'All'], ['draft', 'Drafts'], ['posted', 'Posted']] as const

export function JournalList() {
  const [search] = useSearchParams()
  // a search from the top bar or a link from elsewhere starts the list afresh
  return <Journals key={search.toString()} status={search.get('status') ?? ''} find={search.get('q') ?? ''} />
}

function Journals({ status, find }: { status: string; find: string }) {
  useTitle('Journals')
  const { api } = useSession()
  const { company } = useCompany()
  const entityId = company?.id ?? ''
  const [filter, setFilter] = useState({ status, from: '', to: '', q: find, page: 1 })
  const set = (change: Partial<typeof filter>) => setFilter((f) => ({ ...f, page: 1, ...change }))
  // a date that cannot be read filters nothing, and says so
  const unread = (typed: string) => (typed && !parseDate(typed, today()) ? 'Give the date like 10 Dec 2026.' : undefined)
  const range = { from: parseDate(filter.from, today()), to: parseDate(filter.to, today()), q: filter.q || undefined }
  const query = { status: filter.status || undefined, ...range, page: filter.page }
  const read = (q: typeof query & { pageSize?: number }) => api.GET('/api/entities/{entityId}/journals', { params: { path: { entityId }, query: q } })
  const list = useLoad(async () => (entityId ? read(query) : { data: undefined }), `${entityId} ${JSON.stringify(query)}`)
  // how many each tab holds, under the same dates and search
  const counts = useLoad(async () => {
    if (!entityId) return { data: undefined }
    const answers = await Promise.all(tabs.map(([id]) => read({ ...range, status: id || undefined, page: 1, pageSize: 1 })))
    return { data: answers.every((a) => a.data) ? answers.map((a) => Number(a.data!.total)) : undefined }
  }, `${entityId} ${JSON.stringify(range)}`)
  const rows = useRef<HTMLDivElement>(null)
  useEnterOnChange(rows, filter.status, {})

  type Row = NonNullable<typeof list.data>['journals'][number]
  const order = useSort<Row>([(j) => j.accountingDate, (j) => Number(j.journalNumber ?? '') || '', (j) => j.description || '', (j) => Number(j.amount),
    (j) => (j.status === 'draft' ? 'Draft' : j.reversed ? 'Reversed' : 'Posted')])

  const total = Number(list.data?.total ?? 0), pages = Math.max(1, Math.ceil(total / Number(list.data?.pageSize ?? 100)))
  const filtered = !!(filter.status || filter.from || filter.to || filter.q)

  const line = (j: Row) => (
    <tr key={j.id} className="hover:bg-panel">
      <td className="whitespace-nowrap">{showDate(j.accountingDate)}</td>
      <td className="whitespace-nowrap">{j.journalNumber ? `GJ-${j.journalNumber}` : ''}</td>
      <td className="w-full">
        <Link to={`/journals/${j.id}`} className="underline">{j.description || 'No description'}</Link>
        {j.createdByEmail && <p className="text-muted text-sm">{j.createdByEmail}</p>}
      </td>
      <td className="text-right">{money(j.amount)}</td>
      <td>
        {j.status === 'draft' ? <Badge tone="warn" icon={<PencilSimple size={12} aria-hidden />}>Draft</Badge>
          : j.reversed ? <Badge icon={<ArrowUUpLeft size={12} aria-hidden />}>Reversed</Badge>
            : <Badge tone="info" icon={<Check size={12} weight="bold" aria-hidden />}>Posted</Badge>}
      </td>
      <td aria-hidden className="text-muted"><CaretRight size={14} /></td>
    </tr>
  )

  return (
    <>
      <PageHead title="Journals" note="Drafts first, then posted entries" />
      {!company ? <div className="mt-4"><NoCompany>Add a company in Settings first.</NoCompany></div> : (
        <Card className="mt-4">
          <div role="group" aria-label="Status" className="flex flex-wrap gap-1 border-b border-line px-3">
            {tabs.map(([id, text], i) => (
              <button key={id} type="button" aria-pressed={filter.status === id} onClick={() => set({ status: id })}
                className="-mb-px flex min-h-11 cursor-pointer items-center gap-2 border-b-2 border-transparent px-3 text-muted hover:text-ink aria-pressed:border-brass aria-pressed:font-semibold aria-pressed:text-ink">
                {text}
                {counts.data && <span className="rounded-full bg-panel px-2 text-xs font-medium">{counts.data[i]}</span>}
              </button>
            ))}
          </div>
          <div className="grid items-start gap-3 border-b border-line p-4 sm:grid-cols-2 lg:grid-cols-[minmax(0,2fr)_minmax(0,1fr)_minmax(0,1fr)_auto]">
            <Field label="Search" type="search" value={filter.q} onChange={(q) => set({ q })} />
            <Field label="From date" error={unread(filter.from)} value={filter.from} onChange={(from) => set({ from })} />
            <Field label="To date" error={unread(filter.to)} value={filter.to} onChange={(to) => set({ to })} />
            <Button variant="quiet" className="self-end border-transparent" isDisabled={!filtered} onPress={() => set({ status: '', from: '', to: '', q: '' })}>Clear</Button>
          </div>
          <div ref={rows}>
            {list.failed && <div className="p-4"><Loading failed what="journals" retry={list.reload} /></div>}
            {!list.data ? !list.failed && <div className="p-4"><Loading failed={false} what="journals" retry={list.reload} /></div>
              : total === 0 ? <p role="status" className="p-4">{filtered ? 'No journal matches.' : 'No journals yet.'}</p>
                : (
                  <Table order={order} flush label="Journals" figures={[3]} head={['Date', 'Number', 'Description', `Amount (${company.functionalCurrency})`, 'Status', '']}>
                    {/* sorted, the rows run together; normal brings the groups back */}
                    {order.sort ? order.apply(list.data.journals).map(line) : groupJournals(list.data.journals, today()).map((group) => (
                      <Fragment key={group.title}>
                        <tr className="bg-panel/50 font-semibold">
                          <th scope="rowgroup" colSpan={3} className="border-b border-line px-4 py-1.5 text-sm">{group.title}</th>
                          {/* a total only when it covers the whole result, not one page of it */}
                          <td className="text-right text-sm">{pages === 1 ? money(group.total) : ''}</td>
                          <td colSpan={2} />
                        </tr>
                        {group.rows.map(line)}
                      </Fragment>
                    ))}
                  </Table>
                )}
          </div>
          {!!total && (
            <div className="flex flex-wrap items-center justify-between gap-3 border-t border-line px-4 py-2">
              <p role="status" className="text-muted text-sm">{pages > 1 ? `Page ${filter.page} of ${pages}, ${total} journals${order.sort ? '. Sorting covers this page only.' : ''}` : `${total} ${total === 1 ? 'journal' : 'journals'}`}</p>
              {pages > 1 && (
                <div className="flex gap-2">
                  <Button variant="quiet" isDisabled={filter.page === 1} onPress={() => set({ page: filter.page - 1 })}>Previous</Button>
                  <Button variant="quiet" isDisabled={filter.page >= pages} onPress={() => set({ page: filter.page + 1 })}>Next</Button>
                </div>
              )}
            </div>
          )}
        </Card>
      )}
    </>
  )
}
