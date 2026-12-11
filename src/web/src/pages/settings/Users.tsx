import { CheckCircle, Prohibit } from '@phosphor-icons/react'
import { useState } from 'react'
import { toast } from 'sonner'
import { useSession } from '@/auth/session'
import { problemText } from '@/lib/problem'
import { Button, Field, Problem, IconButton } from '@/ui/controls'
import { Loading, Panel, Badge, Split, Table, useChips, useLoad, useSort } from '@/ui/layout'

const userId = '\\s*[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}\\s*'

export function Users({ selfId }: { selfId: string }) {
  const { api } = useSession()
  const users = useLoad(() => api.GET('/api/users'), 'users')
  const [adding, setAdding] = useState(false)
  const [problem, setProblem] = useState('')
  const order = useSort<NonNullable<typeof users.data>[number]>([(u) => u.email || '', (u) => u.subject, (u) => (u.isAdmin ? 'Yes' : 'No'), (u) => (u.isDisabled ? 'Disabled' : 'Enabled')])

  const setDisabled = async (id: string, disabled: boolean) => {
    setProblem('')
    try {
      const { error, response } = await api.PUT('/api/users/{userId}/disabled', { params: { path: { userId: id } }, body: { disabled } })
      if (!response.ok) return setProblem(problemText(error, response.status))
    } catch {
      return setProblem(problemText(undefined))
    }
    users.reload()
    toast.success(disabled ? 'User disabled' : 'User enabled')
  }

  type User = NonNullable<typeof users.data>[number]
  const status = useChips<User>('Status', users.data ?? [], [['Enabled', (u) => !u.isDisabled], ['Disabled', (u) => u.isDisabled], ['Administrators', (u) => u.isAdmin]])

  return (
    <>
      <Button onPress={() => setAdding(true)}>Add user</Button>
      <Split panel={adding && (
        <Panel title="Add user" action="Save user" onClose={() => setAdding(false)} onSave={async (v) => {
          const subject = String(v.get('subject')).trim().toLowerCase()   // as sign-in gives it
          const { error, response } = await api.POST('/api/users', { body: { subject, email: String(v.get('email')).trim() } })
          if (!response.ok) return problemText(error, response.status)
          setAdding(false)
          users.reload()
          toast.success('User added. Give them a role next.')
        }}>
          <p className="text-muted text-sm">First create the login in the Supabase dashboard under Authentication, Users. Then copy its user ID here.</p>
          <Field label="User ID" name="subject" isRequired input={{ pattern: userId }} hint="Like 1b2c3d4e-0000-0000-0000-000000000000, not the email." />
          <Field label="Email" name="email" type="email" isRequired />
        </Panel>
      )}>
        <Problem>{problem}</Problem>
        {users.data && users.failed && <Loading failed what="users" retry={users.reload} />}
        {!users.data ? <Loading failed={users.failed} what="users" retry={users.reload} /> : (
          <>
          <div className="mb-3">{status.chips}</div>
          <Table order={order} label="Users" head={['Email', 'User ID', 'Administrator', 'Status', 'Action']}>
            {order.apply(users.data.filter(status.keep)).map((u) => (
              <tr key={u.id}>
                <td className="break-all">{u.email || 'No email'}</td>
                <td className="break-all text-sm">{u.subject}</td>
                <td>{u.isAdmin ? <Badge tone="info">Yes</Badge> : 'No'}</td>
                <td><Badge tone={u.isDisabled ? 'plain' : 'ok'}>{u.isDisabled ? 'Disabled' : 'Enabled'}</Badge></td>
                <td>{u.id === selfId ? 'You' : (
                  <IconButton label={`${u.isDisabled ? 'Enable' : 'Disable'} ${u.email || u.subject}`} tip={u.isDisabled ? 'Enable' : 'Disable'}
                    icon={u.isDisabled ? <CheckCircle size={18} aria-hidden /> : <Prohibit size={18} aria-hidden />} onPress={() => setDisabled(u.id, !u.isDisabled)} />
                )}</td>
              </tr>
            ))}
          </Table>
          {!users.data.some(status.keep) && <p role="status" className="mt-3">No user matches.</p>}
          </>
        )}
      </Split>
    </>
  )
}
