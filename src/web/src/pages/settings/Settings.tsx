import { useRef } from 'react'
import { Navigate, NavLink, useParams } from 'react-router'
import { useEnterOnChange } from '@/ui/motion'
import { useTitle } from '../pages'
import { Companies } from './Companies'
import { Preferences } from './Preferences'
import { Roles } from './Roles'
import { Users } from './Users'

const adminTabs = [['company', 'Company'], ['users', 'Users'], ['roles', 'Roles']]

export function Settings({ selfId, isAdmin }: { selfId: string; isAdmin: boolean }) {
  const tabs = [...(isAdmin ? adminTabs : []), ['preferences', 'Preferences']]
  const { tab } = useParams()
  useTitle('Settings')
  const content = useRef<HTMLDivElement>(null)
  useEnterOnChange(content, tab, { x: 12 })
  if (!tabs.some(([id]) => id === tab)) return <Navigate to={`/settings/${tabs[0][0]}`} replace />
  return (
    <>
      <h1>Settings</h1>
      <nav aria-label="Settings" className="mt-3 flex gap-1 border-b border-line">
        {tabs.map(([id, label]) => (
          <NavLink key={id} to={`/settings/${id}`} className={({ isActive }) =>
            `flex min-h-9 pointer-coarse:min-h-11 items-center border-b-2 px-3 ${isActive ? 'border-brass font-semibold' : 'border-transparent text-muted hover:text-ink'}`}>
            {label}
          </NavLink>
        ))}
      </nav>
      <div ref={content} className="mt-4">
        {tab === 'company' && <Companies />}
        {tab === 'users' && <Users selfId={selfId} />}
        {tab === 'roles' && <Roles />}
        {tab === 'preferences' && <Preferences />}
      </div>
    </>
  )
}
