import { PencilSimple } from '@phosphor-icons/react'
import { useState } from 'react'
import { toast } from 'sonner'
import type { components } from '@/api/schema'
import { useSession } from '@/auth/session'
import { NoCompany, useCompany } from '@/frame/company'
import { accountTypes, capital, findAccounts, parentChoices, tree } from '@/lib/accounts'
import { problemText } from '@/lib/problem'
import { Button, Field, IconButton } from '@/ui/controls'
import { Check, Loading, PageHead, Panel, Badge, Select, Split, Table, useChips, useLoad, useSort } from '@/ui/layout'
import { useTitle } from './pages'

type Account = components['schemas']['Account']
type ImportError = components['schemas']['ImportError']
type Open = { form: 'new' } | { form: 'import' } | { form: 'edit'; account: Account }

export function Accounts({ isAdmin }: { isAdmin: boolean }) {
  useTitle('Accounts')
  const { api } = useSession()
  const { company } = useCompany()
  const entityId = company?.id ?? ''
  const accounts = useLoad(async () => (entityId ? api.GET('/api/entities/{entityId}/accounts', { params: { path: { entityId } } }) : { data: [] }), entityId)
  const [open, setOpen] = useState<Open>()
  const [search, setSearch] = useState('')
  const all = accounts.data ?? []
  const order = useSort<Account & { depth: number }>([(a) => a.code, (a) => a.name, (a) => a.accountType, (a) => a.normalBalance, (a) => (a.isActive ? 'Active' : 'Inactive')])
  const found = findAccounts(tree(all), search)
  const type = useChips('Type', found, accountTypes.map((t) => [capital(t), (a: Account) => a.accountType === t] as const), 'All types')
  const status = useChips<Account>('Status', found, [['Active', (a) => a.isActive], ['Inactive', (a) => !a.isActive]], 'All statuses')
  const rows = order.apply(found.filter((a) => type.keep(a) && status.keep(a)))
  const close = () => setOpen(undefined)
  const done = (message: string) => {
    close()
    accounts.reload()
    toast(message)
  }

  return (
    <>
      <PageHead title="Accounts">
        {isAdmin && company && accounts.data && (
          <div className="flex gap-2">
            <Button variant="quiet" onPress={() => setOpen({ form: 'import' })}>Import CSV</Button>
            <Button onPress={() => setOpen({ form: 'new' })}>New account</Button>
          </div>
        )}
      </PageHead>
      <Split panel={open && company && (open.form === 'import'
        ? <Import key="import" entityId={entityId} onClose={close} onDone={(n) => done(`Imported ${n} accounts`)} />
        : <AccountForm key={open.form === 'edit' ? open.account.id : 'new'} entityId={entityId} all={all}
            account={open.form === 'edit' ? open.account : undefined} onClose={close} onDone={done} />)}>
        {!company ? <NoCompany>Add a company in Settings first.</NoCompany>
          : !accounts.data ? <Loading failed={accounts.failed} what="accounts" retry={accounts.reload} />
            : all.length === 0 ? <p>No accounts yet.{isAdmin && ' Add one, or import your chart of accounts from a CSV file.'}</p>
              : (
                <>
                  {accounts.failed && <Loading failed what="accounts" retry={accounts.reload} />}
                  <Field label="Find by code or name" type="search" value={search} onChange={setSearch} />
                  <div className="mt-3 flex flex-wrap gap-x-6 gap-y-2">{type.chips}{status.chips}</div>
                  <div className="mt-3">
                    <Table order={order} label="Chart of accounts" head={['Code', 'Name', 'Type', 'Normal balance', 'Status', ...(isAdmin ? ['Action'] : [])]}>
                      {rows.map((a) => (
                        <tr key={a.id} className={a.isActive ? '' : 'text-muted'}>
                          <td className="whitespace-nowrap" style={{ paddingLeft: `${0.5 + (order.sort || type.on || status.on ? 0 : a.depth) * 1.25}rem` }}>{a.code}</td>
                          <td>{a.name}</td>
                          <td className="whitespace-nowrap">{capital(a.accountType)}{a.isContra && ' (contra)'}</td>
                          <td>{capital(a.normalBalance)}</td>
                          <td><Badge tone={a.isActive ? 'ok' : 'plain'}>{a.isActive ? 'Active' : 'Inactive'}</Badge></td>
                          {isAdmin && <td><IconButton label={`Edit ${a.code} ${a.name}`} tip="Edit" icon={<PencilSimple size={18} aria-hidden />} onPress={() => setOpen({ form: 'edit', account: a })} /></td>}
                        </tr>
                      ))}
                    </Table>
                    {rows.length === 0 && <p role="status" className="mt-3">No account matches.</p>}
                  </div>
                </>
              )}
      </Split>
    </>
  )
}

function AccountForm({ entityId, all, account, onClose, onDone }: {
  entityId: string; all: Account[]; account?: Account; onClose: () => void; onDone: (message: string) => void
}) {
  const { api } = useSession()
  const [type, setType] = useState(account?.accountType ?? 'asset')
  return (
    <Panel title={account ? `Edit account ${account.code}` : 'New account'} action={account ? 'Save changes' : 'Add account'} onClose={onClose} onSave={async (v) => {
      const text = (name: string) => String(v.get(name) ?? '').trim()
      const shared = { name: text('name'), parentId: text('parent') || null, description: text('description') || null }
      const { error, response } = account
        ? await api.PUT('/api/entities/{entityId}/accounts/{id}', { params: { path: { entityId, id: account.id } }, body: { ...shared, isActive: v.has('active') } })
        : await api.POST('/api/entities/{entityId}/accounts', { params: { path: { entityId } }, body: { ...shared, code: text('code'), accountType: type, isContra: v.has('contra') } })
      if (!response.ok) return problemText(error, response.status)
      onDone(account ? 'Account saved' : 'Account added')
    }}>
      {!account && <Field label="Code" name="code" isRequired />}
      <Field label="Name" name="name" isRequired defaultValue={account?.name} />
      {!account && (
        <>
          <Select label="Type" value={type} onChange={(e) => setType(e.target.value)}>
            {accountTypes.map((t) => <option key={t} value={t}>{capital(t)}</option>)}
          </Select>
          <Check label="Contra account (reduces its type)" name="contra" />
        </>
      )}
      <Select key={type} label="Parent account" name="parent" defaultValue={account?.parentId ?? ''}>
        <option value="">None</option>
        {parentChoices(all, type, account?.id).map((p) => <option key={p.id} value={p.id}>{p.code} {p.name}</option>)}
      </Select>
      <Field label="Description (optional)" name="description" defaultValue={account?.description ?? ''} />
      {account && <Check label="Active: can be used in new entries" name="active" defaultChecked={account.isActive} />}
    </Panel>
  )
}

const template = 'data:text/csv;charset=utf-8,' + encodeURIComponent('code,name,type,parent_code,contra\n1000,Cash,asset,,\n1010,Petty cash,asset,1000,\n')

function Import({ entityId, onClose, onDone }: { entityId: string; onClose: () => void; onDone: (count: number) => void }) {
  const { api } = useSession()
  const [checked, setChecked] = useState<{ text: string; count: number }>()
  const [errors, setErrors] = useState<ImportError[]>([])

  const send = (text: string, dryRun: boolean) => api.POST('/api/entities/{entityId}/accounts/import', {
    params: { path: { entityId }, query: { dryRun } },
    // the server reads the file itself, not JSON
    body: text as never, bodySerializer: (body: unknown) => body as string, headers: { 'Content-Type': 'text/csv' },
  })

  return (
    <Panel title="Import accounts" action={checked ? `Import ${checked.count} accounts` : 'Check the file'} onClose={onClose} onSave={async (v) => {
      let text = checked?.text
      if (text === undefined) {
        try {
          // refuses other encodings rather than saving damaged names
          text = new TextDecoder('utf-8', { fatal: true }).decode(await (v.get('file') as File).arrayBuffer())
        } catch {
          return 'That file is not UTF-8 text. In Excel, save it as "CSV UTF-8" and choose it again.'
        }
      }
      setErrors([])
      const { data, error, response } = await send(text, !checked)
      const problems = (error as { errors?: ImportError[] } | undefined)?.errors
      if (problems) {
        setErrors(problems)
        setChecked(undefined)
        return 'Nothing was imported. Correct these lines and choose the file again.'
      }
      if (!response.ok || !data) return problemText(error, response.status)
      if (checked) onDone(Number(data.accounts))
      else setChecked({ text, count: Number(data.accounts) })
    }}>
      <p className="text-muted text-sm">A CSV file with the columns code, name, type, parent_code, contra. <a className="underline text-ink" href={template} download="chart-of-accounts-template.csv">Download a template</a></p>
      <label className="flex flex-col gap-1 font-medium">
        CSV file
        <input type="file" name="file" accept=".csv,text/csv" required={!checked} className="min-w-0 font-normal" onChange={() => { setChecked(undefined); setErrors([]) }} />
      </label>
      {checked && <p role="status">The file is fine: {checked.count} accounts. Nothing is saved yet.</p>}
      {errors.length > 0 && (
        <ul className="max-h-60 overflow-y-auto text-sm" tabIndex={0}>
          {errors.map((e, i) => <li key={i}>Line {e.line}: {e.message}</li>)}
        </ul>
      )}
    </Panel>
  )
}
