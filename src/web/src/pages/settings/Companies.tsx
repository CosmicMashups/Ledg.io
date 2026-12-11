import { useState } from 'react'
import { toast } from 'sonner'
import type { components } from '@/api/schema'
import { useSession } from '@/auth/session'
import { useCompany } from '@/frame/company'
import { problemText } from '@/lib/problem'
import { Button, Field } from '@/ui/controls'
import { Check, Loading, Panel, Select, Badge, Split, Table, useChips, useSort } from '@/ui/layout'

type Company = components['schemas']['Entity']

export function Companies() {
  const { state, companies, reload } = useCompany()
  const [open, setOpen] = useState<{ company?: Company }>()
  const close = () => setOpen(undefined)
  const order = useSort<Company>([(c) => c.legalName, (c) => c.functionalCurrency, (c) => c.tin || '', (c) => (c.makerChecker ? 'Required' : 'Not required')])
  const done = (message: string) => {
    close()
    reload()
    toast(message)
  }
  const second = useChips<Company>('Second person to post', companies, [['Required', (c) => c.makerChecker], ['Not required', (c) => !c.makerChecker]])
  return (
    <>
      <Button onPress={() => setOpen({})}>New company</Button>
      <Split panel={open && (open.company
        ? <CompanySettings key={open.company.id} company={open.company} onClose={close} onDone={done} />
        : <NewCompany onClose={close} onDone={done} />)}>
        {state !== 'ready' && !companies.length ? <Loading failed={state === 'failed'} what="companies" retry={reload} />
          : companies.length === 0 ? <p>No company yet. Add the first one to start the books.</p>
            : (
              <>
              <div className="mb-3">{second.chips}</div>
              <Table order={order} label="Companies" head={['Legal name', 'Currency', 'TIN', 'Second person to post', 'Action']}>
                {order.apply(companies.filter(second.keep)).map((c) => (
                  <tr key={c.id}>
                    <td>{c.legalName}</td>
                    <td>{c.functionalCurrency}</td>
                    <td>{c.tin || <Badge tone="warn">Not set</Badge>}</td>
                    <td><Badge tone={c.makerChecker ? 'info' : 'plain'}>{c.makerChecker ? 'Required' : 'Not required'}</Badge></td>
                    <td><Button variant="quiet" aria-label={`Edit ${c.legalName}`} onPress={() => setOpen({ company: c })}>Edit</Button></td>
                  </tr>
                ))}
              </Table>
              {!companies.some(second.keep) && <p role="status" className="mt-3">No company matches.</p>}
              </>
            )}
      </Split>
    </>
  )
}

function NewCompany({ onClose, onDone }: { onClose: () => void; onDone: (message: string) => void }) {
  const { api } = useSession()
  const { choose } = useCompany()
  // the same details sent twice create one company
  const [sent] = useState(() => new Map<string, string>())
  return (
    <Panel title="New company" action="Create company" onClose={onClose} onSave={async (v) => {
      const text = (name: string) => String(v.get(name) ?? '').trim()
      const body = { legalName: text('legalName'), functionalCurrency: text('currency').toUpperCase(), tradeName: text('tradeName') || null, registrationNo: text('registrationNo') || null }
      const details = JSON.stringify(body)
      const key = sent.get(details) ?? crypto.randomUUID()
      sent.set(details, key)
      const { data, error, response } = await api.POST('/api/entities', { body, headers: { 'Idempotency-Key': key } })
      if (!data) return problemText(error, response.status)
      choose(data.id)
      onDone('Company created')
    }}>
      <Field label="Legal name" name="legalName" isRequired />
      <Field label="Currency" name="currency" isRequired defaultValue="PHP" input={{ maxLength: 3 }} hint="Three letters, such as PHP. It cannot be changed later." />
      <Field label="Trade name (optional)" name="tradeName" />
      <Field label="Registration number (optional)" name="registrationNo" />
    </Panel>
  )
}

function CompanySettings({ company, onClose, onDone }: { company: Company; onClose: () => void; onDone: (message: string) => void }) {
  const { api } = useSession()
  return (
    <Panel title={`Edit ${company.legalName}`} action="Save changes" onClose={onClose} onSave={async (v) => {
      const vat = String(v.get('vat'))
      const { error, response } = await api.PUT('/api/entities/{entityId}/settings', {
        params: { path: { entityId: company.id } },
        body: { registeredAddress: String(v.get('address')).trim(), tin: String(v.get('tin')).trim(), makerChecker: v.has('maker'), vatRegistered: vat ? vat === 'yes' : null },
      })
      if (!response.ok) return problemText(error, response.status)
      onDone('Company saved')
    }}>
      <Field label="Registered address" name="address" defaultValue={company.registeredAddress ?? ''} hint="Printed on reports." />
      <Field label="TIN" name="tin" defaultValue={company.tin ?? ''} />
      <Select label="VAT registered" name="vat" defaultValue={company.vatRegistered == null ? '' : company.vatRegistered ? 'yes' : 'no'}>
        {company.vatRegistered == null && <option value="">Not set</option>}
        <option value="yes">Yes</option>
        <option value="no">No</option>
      </Select>
      <Check label="A second person must post each entry" name="maker" defaultChecked={company.makerChecker} />
    </Panel>
  )
}
