// What the company is, with the date each answer took effect. Nothing here is edited or deleted:
// a wrong entry is withdrawn with a reason.
import { type ReactNode, useState } from 'react'
import { Navigate, useParams } from 'react-router'
import { ArrowCounterClockwise, PencilSimple, Plus, WarningCircle } from '@phosphor-icons/react'
import { toast } from 'sonner'
import type { components } from '@/api/schema'
import { useSession } from '@/auth/session'
import { NoCompany, useCompany } from '@/frame/company'
import { showDate } from '@/lib/dates'
import { money } from '@/lib/money'
import { problemText } from '@/lib/problem'
import { Confirm } from '@/ui/confirm'
import { Button, Field, IconButton } from '@/ui/controls'
import { Card, Check, Loading, Panel, Select, Split, Table, Tabs, useLoad, useSort } from '@/ui/layout'

type Data = components['schemas']['CompanyProfile']
type Setting = Data['definitions'][number]
type Entry = components['schemas']['ProfileEntry']
type Figures = components['schemas']['FigureEntry']
type Place = components['schemas']['Location']

// section in the address, tab text, and the server's group name for the settings tabs
const sections: [string, string, string?][] = [
  ['business', 'Business', 'Business'], ['tax', 'Tax', 'Tax'], ['employer', 'Employer', 'Employer'],
  ['books', 'Books and reporting', 'Books and reporting'], ['incentives', 'Incentives and activities', 'Incentives and activities'],
  ['figures', 'Yearly figures'], ['locations', 'Locations'], ['dates', 'Dates'],
]

const amounts = [['grossSales', 'Gross sales'], ['totalAssets', 'Total assets'], ['totalLiabilities', 'Total liabilities'],
  ['landAmount', 'Land'], ['netTaxableIncome', 'Net taxable income']] as const

const shown = (value: number | string | null | undefined) => (value == null ? '' : money(value))
const date = (value: string | null | undefined) => (value ? showDate(value) : 'Not set')
const label = (setting: Setting, value: string) => setting.options.find((o) => o.value === value)?.label ?? value
const current = (data: Data, key: string) => data.entries.find((e) => e.setting === key && e.inForce)

type Open =
  | { what: 'setting'; setting: Setting }
  | { what: 'figures' }
  | { what: 'place'; place?: Place }
  | { what: 'dates' }
type Withdraw = { kind: 'entries' | 'figures'; id: string; name: string }

/** The same details sent twice save once. */
function useKey() {
  const [sent] = useState(() => new Map<string, string>())
  return (body: unknown) => {
    const details = JSON.stringify(body)
    const key = sent.get(details) ?? crypto.randomUUID()
    sent.set(details, key)
    return { 'Idempotency-Key': key }
  }
}

export function Profile() {
  const { company } = useCompany()
  if (!company) return <NoCompany>Add a company on the Company tab first.</NoCompany>
  return <ProfileOf key={company.id} entityId={company.id} name={company.legalName} />
}

function ProfileOf({ entityId, name }: { entityId: string; name: string }) {
  const { api } = useSession()
  const path = { entityId }
  const profile = useLoad<Data>(() => api.GET('/api/entities/{entityId}/profile', { params: { path } }), entityId)
  const { section } = useParams()
  const [open, setOpen] = useState<Open>()
  const [withdraw, setWithdraw] = useState<Withdraw>()
  const headers = useKey()

  const here = sections.find(([id]) => id === section)
  if (!here) return <Navigate to="/settings/profile/business" replace />
  const data = profile.data
  if (!data) return <Loading failed={profile.failed} what="company profile" retry={profile.reload} />

  const close = () => setOpen(undefined)
  const done = (message: string) => {
    close()
    profile.reload()
    toast(message)
  }
  const unset = (group?: string) => (group ? data.definitions.filter((d) => d.group === group && !current(data, d.key)).length : 0)
  const tabs = sections.map(([id, text, group]): [string, ReactNode] => [id, unset(group)
    ? <>{text}<span className="ml-1.5 text-warn">{unset(group)}<span className="sr-only"> not set</span></span></> : text])

  const pane = open?.what === 'setting'
    ? <SettingPane key={open.setting.key} data={data} setting={open.setting} entityId={entityId} headers={headers} onClose={close} onDone={done} onWithdraw={setWithdraw} />
    : open?.what === 'figures' ? <FiguresPane entityId={entityId} headers={headers} onClose={close} onDone={done} />
      : open?.what === 'place' ? <PlacePane key={open.place?.id ?? 'new'} entityId={entityId} place={open.place} headers={headers} onClose={close} onDone={done} />
        : open?.what === 'dates' ? <DatesPane data={data} entityId={entityId} onClose={close} onDone={done} /> : null

  return (
    <>
      <p className="text-muted">{name}. Values in force on {showDate(data.on)}.</p>
      {data.warnings.map((w) => (
        <p key={w} role="status" className="mt-3 rounded-lg border border-warn bg-page px-4 py-2 text-warn">
          <WarningCircle size={18} aria-hidden className="mr-1 inline align-text-bottom" />{w}
        </p>
      ))}
      <Tabs label="Company profile" base="/settings/profile" tabs={tabs} />
      <Split panel={pane}>
        {here[2] ? <Settings data={data} group={here[2]} edit={(setting) => setOpen({ what: 'setting', setting })} />
          : section === 'figures' ? <YearlyFigures figures={data.figures} add={() => setOpen({ what: 'figures' })} onWithdraw={setWithdraw} />
            : section === 'locations' ? <Locations places={data.locations} edit={(place) => setOpen({ what: 'place', place })} />
              : (
                <Card title="Dates" actions={<Button variant="quiet" onPress={() => setOpen({ what: 'dates' })}>Edit dates</Button>}>
                  <dl className="grid grid-cols-[max-content_1fr] gap-x-8 gap-y-2 p-4">
                    <dt className="text-muted">Registered</dt><dd>{date(data.registeredOn)}</dd>
                    <dt className="text-muted">Operations began</dt><dd>{date(data.operationsBeganOn)}</dd>
                    <dt className="text-muted">Closed</dt><dd>{date(data.closedOn)}</dd>
                  </dl>
                </Card>
              )}
      </Split>
      {withdraw && <WithdrawDialog entityId={entityId} item={withdraw} headers={headers} onClose={() => setWithdraw(undefined)}
        onDone={() => { setWithdraw(undefined); profile.reload(); toast('Entry withdrawn') }} />}
    </>
  )
}

function Settings({ data, group, edit }: { data: Data; group: string; edit: (setting: Setting) => void }) {
  const value = (d: Setting) => { const e = current(data, d.key); return e ? label(d, e.value) : '' }
  const order = useSort<Setting>([(d) => d.label, value, (d) => current(data, d.key)?.effectiveFrom ?? ''])
  return (
    <Table order={order} label={`${group} settings`} head={['Setting', 'In force', 'Since', 'Action']}>
      {order.apply(data.definitions.filter((d) => d.group === group)).map((d) => {
        const entry = current(data, d.key)
        return (
          <tr key={d.key}>
            <td>{d.label}</td>
            <td className="break-words">{entry ? value(d) : <span className="font-medium text-warn">Not set</span>}</td>
            <td className="whitespace-nowrap">{entry && showDate(entry.effectiveFrom)}</td>
            <td><IconButton label={`${entry ? 'Change' : 'Set'} ${d.label}`} tip={entry ? 'Change' : 'Set'}
              icon={entry ? <PencilSimple size={18} aria-hidden /> : <Plus size={18} aria-hidden />} onPress={() => edit(d)} /></td>
          </tr>
        )
      })}
    </Table>
  )
}

type PaneProps = { entityId: string; headers: (body: unknown) => Record<string, string>; onClose: () => void; onDone: (message: string) => void }
const text = (v: FormData, name: string) => String(v.get(name) ?? '').trim()

function SettingPane({ data, setting, entityId, headers, onClose, onDone, onWithdraw }: PaneProps & { data: Data; setting: Setting; onWithdraw: (item: Withdraw) => void }) {
  const { api } = useSession()
  const now = current(data, setting.key)
  const history = data.entries.filter((e) => e.setting === setting.key)
  const state = (e: Entry) => (e.withdrawnAt ? `Withdrawn: ${e.withdrawReason}` : e.inForce ? 'In force' : e.effectiveFrom > data.on ? 'Starts later' : 'Replaced')
  return (
    <Panel title={setting.label} action="Save" onClose={onClose} onSave={async (v) => {
      const body = { setting: setting.key, value: text(v, 'value'), effectiveFrom: text(v, 'from'), note: text(v, 'note') || null }
      const { error, response } = await api.POST('/api/entities/{entityId}/profile/entries', { params: { path: { entityId } }, body, headers: headers(body) })
      if (!response.ok) return problemText(error, response.status)
      onDone(`${setting.label} saved`)
    }}>
      {setting.kind === 'choice' ? (
        <Select label="Value" name="value" required defaultValue={now?.value ?? ''}>
          <option value="" disabled>Choose</option>
          {setting.options.map((o) => <option key={o.value} value={o.value}>{o.label}</option>)}
        </Select>
      ) : <Field label="Value" name="value" isRequired defaultValue={now?.value ?? ''}
        input={setting.kind === 'count' ? { inputMode: 'numeric', pattern: '[0-9]*' } : { maxLength: 200 }} />}
      <Field label="Took effect on" name="from" type="date" isRequired hint="The date it became true, not today unless it changed today." />
      <Field label="Note (optional)" name="note" input={{ maxLength: 500 }} />
      {history.length > 0 && (
        <section aria-label="History">
          <h3 className="font-semibold">History</h3>
          <ul>
            {history.map((e) => (
              <li key={e.id} className="flex items-start gap-2 border-b border-line py-2">
                <div className="min-w-0 break-words">
                  <p>{label(setting, e.value)}, from {showDate(e.effectiveFrom)}</p>
                  <p className="text-muted text-sm">{state(e)}. Saved {showDate(e.savedAt.slice(0, 10))}{e.savedBy ? ` by ${e.savedBy}` : ''}.{e.note ? ` ${e.note}` : ''}</p>
                </div>
                {!e.withdrawnAt && <span className="ml-auto"><IconButton label={`Withdraw ${label(setting, e.value)} from ${showDate(e.effectiveFrom)}`} tip="Withdraw"
                  icon={<ArrowCounterClockwise size={18} aria-hidden />} onPress={() => onWithdraw({ kind: 'entries', id: e.id, name: `${setting.label}: ${label(setting, e.value)}` })} /></span>}
              </li>
            ))}
          </ul>
        </section>
      )}
    </Panel>
  )
}

function WithdrawDialog({ entityId, item, headers, onClose, onDone }: { entityId: string; item: Withdraw; headers: PaneProps['headers']; onClose: () => void; onDone: () => void }) {
  const { api } = useSession()
  const [reason, setReason] = useState('')
  return (
    <Confirm title="Withdraw this entry?" action="Withdraw" onClose={onClose} onConfirm={async () => {
      if (!reason.trim()) return 'Give the reason.'
      const body = { reason: reason.trim() }
      const options = { params: { path: { entityId, id: item.id } }, body, headers: headers([item.id, body]) }
      const { error, response } = item.kind === 'entries'
        ? await api.POST('/api/entities/{entityId}/profile/entries/{id}/withdraw', options)
        : await api.POST('/api/entities/{entityId}/profile/figures/{id}/withdraw', options)
      if (!response.ok) return problemText(error, response.status)
      onDone()
    }}>
      <p>{item.name}. It stays in the history, marked as withdrawn.</p>
      <Field label="Reason" value={reason} onChange={setReason} isRequired input={{ maxLength: 500 }} />
    </Confirm>
  )
}

function YearlyFigures({ figures, add, onWithdraw }: { figures: Figures[]; add: () => void; onWithdraw: (item: Withdraw) => void }) {
  const state = (f: Figures) => (f.withdrawnAt ? 'Withdrawn' : !f.inForce ? 'Replaced' : f.isFinal ? 'Final' : 'Not final')
  const order = useSort<Figures>([(f) => Number(f.fiscalYear), state, ...amounts.map(([key]) => (f: Figures) => Number(f[key] ?? 0))])
  return (
    <>
      <Button variant="quiet" onPress={add}>Add figures</Button>
      <div className="mt-3">
        {!figures.length ? <p>No yearly figures yet. Company size and several filing rules depend on them.</p> : (
          <Table order={order} label="Yearly figures" head={['Year', 'Status', ...amounts.map(([, name]) => name), 'Action']} figures={[2, 3, 4, 5, 6]}>
            {order.apply(figures).map((f) => (
              <tr key={f.id}>
                <td>{f.fiscalYear}</td>
                <td title={f.withdrawReason ?? undefined}>{state(f)}</td>
                {amounts.map(([key]) => <td key={key} className="text-right">{shown(f[key])}</td>)}
                <td>{!f.withdrawnAt && <IconButton label={`Withdraw figures for ${f.fiscalYear}`} tip="Withdraw" icon={<ArrowCounterClockwise size={18} aria-hidden />}
                  onPress={() => onWithdraw({ kind: 'figures', id: f.id, name: `Figures for ${f.fiscalYear}` })} />}</td>
              </tr>
            ))}
          </Table>
        )}
      </div>
    </>
  )
}

function FiguresPane({ entityId, headers, onClose, onDone }: PaneProps) {
  const { api } = useSession()
  return (
    <Panel title="Add figures" action="Save figures" onClose={onClose} onSave={async (v) => {
      const amount = (name: string) => text(v, name).replaceAll(',', '') || null
      if (amounts.some(([key]) => amount(key) && !/^-?\d+(\.\d{1,2})?$/.test(amount(key)!))) return 'Write amounts as numbers, such as 45000.00.'
      const body = {
        fiscalYear: Number(text(v, 'year')), isFinal: v.has('final'), note: text(v, 'note') || null,
        ...Object.fromEntries(amounts.map(([key]) => [key, amount(key) === null ? null : Number(amount(key))])),
      } as components['schemas']['NewFigures']
      const { error, response } = await api.POST('/api/entities/{entityId}/profile/figures', { params: { path: { entityId } }, body, headers: headers(body) })
      if (!response.ok) return problemText(error, response.status)
      onDone('Figures saved')
    }}>
      <Field label="Fiscal year" name="year" isRequired input={{ inputMode: 'numeric', pattern: '[0-9]{4}', maxLength: 4 }} />
      {amounts.map(([key, name]) => <Field key={key} label={`${name} (optional)`} name={key} input={{ inputMode: 'decimal' }} />)}
      <Check label="These figures are final" name="final" />
      <Field label="Note (optional)" name="note" input={{ maxLength: 500 }} />
    </Panel>
  )
}

function Locations({ places, edit }: { places: Place[]; edit: (place?: Place) => void }) {
  const order = useSort<Place>([(p) => p.name, (p) => p.city, (p) => (p.isHeadOffice ? 'Yes' : 'No'), (p) => p.openedOn ?? '', (p) => p.closedOn ?? ''])
  return (
    <>
      <Button variant="quiet" onPress={() => edit()}>Add location</Button>
      <div className="mt-3">
        {!places.length ? <p>No locations yet. Add the head office and each branch.</p> : (
          <Table order={order} label="Locations" head={['Name', 'City or municipality', 'Head office', 'Opened', 'Closed', 'Action']}>
            {order.apply(places).map((p) => (
              <tr key={p.id}>
                <td className="break-words">{p.name}</td><td className="break-words">{p.city}</td><td>{p.isHeadOffice ? 'Yes' : 'No'}</td>
                <td className="whitespace-nowrap">{p.openedOn && showDate(p.openedOn)}</td><td className="whitespace-nowrap">{p.closedOn && showDate(p.closedOn)}</td>
                <td><IconButton label={`Edit ${p.name}`} tip="Edit" icon={<PencilSimple size={18} aria-hidden />} onPress={() => edit(p)} /></td>
              </tr>
            ))}
          </Table>
        )}
      </div>
    </>
  )
}

function PlacePane({ entityId, place, headers, onClose, onDone }: PaneProps & { place?: Place }) {
  const { api } = useSession()
  return (
    <Panel title={place ? `Edit ${place.name}` : 'Add location'} action="Save location" onClose={onClose} onSave={async (v) => {
      const body = { name: text(v, 'name'), city: text(v, 'city'), isHeadOffice: v.has('head'), openedOn: text(v, 'opened') || null, closedOn: text(v, 'closed') || null }
      const { error, response } = place
        ? await api.PUT('/api/entities/{entityId}/profile/locations/{id}', { params: { path: { entityId, id: place.id } }, body, headers: headers([place.id, body]) })
        : await api.POST('/api/entities/{entityId}/profile/locations', { params: { path: { entityId } }, body, headers: headers(body) })
      if (!response.ok) return problemText(error, response.status)
      onDone('Location saved')
    }}>
      <Field label="Name" name="name" isRequired defaultValue={place?.name} input={{ maxLength: 200 }} />
      <Field label="City or municipality" name="city" isRequired defaultValue={place?.city} input={{ maxLength: 200 }} hint="Local permits and taxes depend on it." />
      <Check label="This is the head office" name="head" defaultChecked={place?.isHeadOffice} />
      <Field label="Opened on (optional)" name="opened" type="date" defaultValue={place?.openedOn ?? ''} />
      <Field label="Closed on (optional)" name="closed" type="date" defaultValue={place?.closedOn ?? ''} />
    </Panel>
  )
}

function DatesPane({ data, entityId, onClose, onDone }: { data: Data; entityId: string; onClose: () => void; onDone: (message: string) => void }) {
  const { api } = useSession()
  return (
    <Panel title="Edit dates" action="Save dates" onClose={onClose} onSave={async (v) => {
      const body = { registeredOn: text(v, 'registered') || null, operationsBeganOn: text(v, 'began') || null, closedOn: text(v, 'closed') || null }
      const { error, response } = await api.PUT('/api/entities/{entityId}/profile/dates', { params: { path: { entityId } }, body })
      if (!response.ok) return problemText(error, response.status)
      onDone('Dates saved')
    }}>
      <Field label="Registered on" name="registered" type="date" defaultValue={data.registeredOn ?? ''} />
      <Field label="Operations began on" name="began" type="date" defaultValue={data.operationsBeganOn ?? ''} />
      <Field label="Closed on" name="closed" type="date" defaultValue={data.closedOn ?? ''} />
    </Panel>
  )
}
