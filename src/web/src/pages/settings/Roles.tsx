import { useState } from 'react'
import { toast } from 'sonner'
import { useSession } from '@/auth/session'
import { NoCompany, useCompany } from '@/frame/company'
import { capital } from '@/lib/accounts'
import { problemText } from '@/lib/problem'
import { Problem } from '@/ui/controls'
import { Loading, Table, useChips, useLoad, useSort } from '@/ui/layout'

const roles = ['viewer', 'preparer', 'approver']

export function Roles() {
  const { api } = useSession()
  const { company } = useCompany()
  const entityId = company?.id ?? ''
  const users = useLoad(() => api.GET('/api/users'), 'users')
  const members = useLoad(async () => (entityId ? api.GET('/api/entities/{entityId}/members', { params: { path: { entityId } } }) : { data: [] }), entityId)
  const [problem, setProblem] = useState('')
  const [busy, setBusy] = useState('')
  const holds = (userId: string, role: string) => !!members.data?.some((m) => m.userId === userId && m.role === role)
  // ascending puts those who hold the role first
  const order = useSort<NonNullable<typeof users.data>[number]>([(u) => u.email || u.subject, ...roles.map((role) => (u: { id: string }) => (holds(u.id, role) ? 0 : 1))])

  type User = NonNullable<typeof users.data>[number]
  const active = (users.data ?? []).filter((u) => !u.isDisabled)
  const held = useChips<User>('Role', active, [...roles.map((role) => [capital(role), (u: User) => holds(u.id, role)] as const),
    ['No role', (u) => !roles.some((role) => holds(u.id, role))]])

  if (!company) return <NoCompany>Add a company first.</NoCompany>
  if (!users.data || !members.data)
    return <Loading failed={users.failed || members.failed} what="roles" retry={() => { users.reload(); members.reload() }} />

  const toggle = async (userId: string, role: string, has: boolean) => {
    setProblem('')
    setBusy(userId + role)
    const params = { path: { entityId, userId, role } }
    try {
      const { error, response } = has
        ? await api.DELETE('/api/entities/{entityId}/members/{userId}/{role}', { params })
        : await api.PUT('/api/entities/{entityId}/members/{userId}/{role}', { params })
      if (response.ok) toast.success(has ? 'Role removed' : 'Role given')
      else setProblem(problemText(error, response.status))
    } catch {
      setProblem(problemText(undefined))
    }
    members.reload()
    setBusy('')
  }

  const retry = () => { users.reload(); members.reload() }
  return (
    <>
      {(users.failed || members.failed) && <Loading failed what="roles" retry={retry} />}
      <p className="text-muted mb-3">Roles in {company.legalName}. A viewer reads, a preparer writes drafts, an approver posts. A change is saved at once.</p>
      <Problem>{problem}</Problem>
      <div className="mb-3">{held.chips}</div>
      <Table order={order} label="Roles" head={['User', ...roles.map(capital)]}>
        {order.apply(active.filter(held.keep)).map((u) => (
          <tr key={u.id}>
            <td className="break-all">{u.email || u.subject}</td>
            {roles.map((role) => {
              const has = holds(u.id, role)
              return (
                <td key={role}>
                  <label className="flex min-h-6 pointer-coarse:min-h-11 pointer-coarse:min-w-11 items-center">
                    <input type="checkbox" className="size-4 accent-primary" aria-label={`${capital(role)}: ${u.email || u.subject}`}
                      checked={has} disabled={busy === u.id + role} onChange={() => toggle(u.id, role, has)} />
                  </label>
                </td>
              )
            })}
          </tr>
        ))}
      </Table>
      {!active.some(held.keep) && <p role="status" className="mt-3">No user matches.</p>}
    </>
  )
}
