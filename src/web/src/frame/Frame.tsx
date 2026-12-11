import { BookOpenText, CalendarBlank, CalendarCheck, ChartBar, Gear, House, List, ListNumbers, MagnifyingGlass, Plus, SidebarSimple, SignOut } from '@phosphor-icons/react'
import { Fragment, useEffect, useRef, useState } from 'react'
import { Button } from 'react-aria-components'
import { Link, NavLink, Outlet, useLocation, useNavigate } from 'react-router'
import { useSession } from '@/auth/session'
import { rolesIn } from '@/lib/access'
import { showDate } from '@/lib/dates'
import { journalsChanged, unsaved } from '@/lib/preferences'
import { savedTheme, saveTheme, type Theme } from '@/theme'
import { Badge, useLoad } from '@/ui/layout'
import { Alarms } from './Alarms'
import { enter, gsap, reduced, useEnterOnChange, useGSAP } from '@/ui/motion'
import { useCompany } from './company'

const groups = [
  { title: '', items: [{ to: '/', label: 'Overview', icon: House }] },
  { title: 'Books', items: [{ to: '/journals', label: 'Journals', icon: BookOpenText }, { to: '/accounts', label: 'Accounts', icon: ListNumbers }] },
  { title: 'Month end', items: [{ to: '/reports', label: 'Reports', icon: ChartBar }, { to: '/periods', label: 'Periods', icon: CalendarBlank }] },
  { title: 'Administration', items: [{ to: '/settings', label: 'Settings', icon: Gear }] },
]

/** Who is signed in and what they may do in the company being worked in. */
function useStanding() {
  const { api } = useSession()
  const entityId = useCompany().company?.id ?? ''
  const me = useLoad(() => api.GET('/api/me'), 'me')
  const roles = me.data ? rolesIn(me.data, entityId) : []
  const role = me.data?.isAdmin ? 'Administrator' : roles.includes('approver') ? 'Approver' : roles.includes('preparer') ? 'Preparer' : roles.length ? 'Viewer' : ''
  return { entityId, role, admin: !!me.data?.isAdmin, writes: roles.includes('approver') || roles.includes('preparer') }
}

const row = 'flex min-h-9 pointer-coarse:min-h-11 items-center gap-3 rounded-[4px] px-3 cursor-pointer hover:bg-side-hover focus-visible:outline-focus-side'

export function Frame({ email }: { email: string }) {
  const { signOut } = useSession()
  const { company } = useCompany()
  const [narrow, setNarrow] = useState(() => localStorage.getItem('ledg.sidebar') === 'icons')
  const [menu, setMenu] = useState(false)
  const [theme, setTheme] = useState(savedTheme)
  const main = useRef<HTMLElement>(null)
  const { pathname } = useLocation()
  const first = useRef(pathname)
  const text = narrow ? 'lg:sr-only' : ''
  const side = useRef<HTMLDivElement>(null)
  const drawer = useRef<HTMLDivElement>(null)
  const width = useRef<number>(undefined)
  const { api } = useSession()
  const { entityId, role, writes, admin } = useStanding()
  // read again on each new screen, so a posting or a new draft shows
  const waiting = useLoad(async () => (entityId
    ? api.GET('/api/entities/{entityId}/journals', { params: { path: { entityId }, query: { status: 'draft', pageSize: 1 } } })
    : { data: undefined }), `${entityId} ${pathname}`)
  const drafts = Number(waiting.data?.total ?? 0)
  useEffect(() => {
    addEventListener(journalsChanged, waiting.reload)
    return () => removeEventListener(journalsChanged, waiting.reload)
  }, [waiting.reload])

  // a new screen arrives; the frame around it stays still
  useEnterOnChange(main, pathname)
  useGSAP(() => {
    // the sidebar glides from the width it had to the one its classes give it now
    if (width.current && !reduced()) gsap.from(side.current, { width: width.current, duration: 0.24, ease: 'power3.out', clearProps: 'width' })
    width.current = undefined
  }, { dependencies: [narrow] })
  useGSAP(() => { if (menu) enter(drawer.current, { y: -8 }) }, { dependencies: [menu] })

  useEffect(() => {
    setMenu(false)
    if (first.current !== pathname) main.current?.focus()
    first.current = ''
  }, [pathname])

  return (
    <div className="min-h-dvh lg:flex">
      <a href="#content" className="sr-only focus:not-sr-only focus:absolute focus:z-10 focus:bg-page focus:p-3">Skip to content</a>
      <div ref={side} className={`overflow-x-hidden bg-side text-on-side lg:sticky lg:top-0 lg:flex lg:h-dvh lg:shrink-0 lg:flex-col lg:overflow-y-auto ${narrow ? 'lg:w-16' : 'lg:w-56'}`}>
        <div className={`flex items-center justify-between gap-2 p-3 ${narrow ? 'lg:flex-col' : ''}`}>
          <div className="flex items-center gap-2">
            {/* the tile is the sidebar's own green, so only the mark shows */}
            <img src="/icon.svg" alt="" className="size-9 shrink-0" />
            <p className={`font-logo text-2xl font-semibold ${text}`}>Ledg.io</p>
          </div>
          <Button className={`${row} lg:hidden`} aria-expanded={menu} onPress={() => setMenu(!menu)}><List size={20} aria-hidden />Menu</Button>
          <Button className={`${row} max-lg:hidden`} aria-label={narrow ? 'Expand sidebar' : 'Collapse sidebar'} onPress={() => {
            localStorage.setItem('ledg.sidebar', narrow ? 'full' : 'icons')
            width.current = side.current?.offsetWidth
            setNarrow(!narrow)
          }}><SidebarSimple size={20} aria-hidden /></Button>
        </div>
        <div ref={drawer} className={`flex-1 flex-col justify-between gap-6 px-2 pb-3 lg:flex ${menu ? 'flex' : 'max-lg:hidden'}`}>
          <nav aria-label="Main" className="flex flex-col gap-1">
            {groups.map((group) => (
              <div key={group.title} className="flex flex-col gap-1">
                {group.title && <p className={`px-3 pt-3 text-xs opacity-75 ${text}`}>{group.title}</p>}
                {group.items.map(({ to, label, icon: Icon }) => (
                  <NavLink key={to} to={to} end={to === '/'} title={narrow ? label : undefined}
                    aria-describedby={to === '/journals' && drafts ? 'drafts-waiting' : undefined}
                    className={({ isActive }) => `${row} ${isActive ? 'bg-side-hover text-here font-semibold' : ''}`}>
                    <Icon size={20} aria-hidden /><span className={text}>{label}</span>
                    {to === '/journals' && !!drafts && <span aria-hidden className={`ml-auto rounded-full bg-here px-2 text-xs font-semibold text-side ${text}`}>{drafts}</span>}
                  </NavLink>
                ))}
              </div>
            ))}
            {!!drafts && <span id="drafts-waiting" hidden>{drafts} {drafts === 1 ? 'draft' : 'drafts'} waiting</span>}
          </nav>
          <div className="flex flex-col gap-1 text-sm">
            <div className="flex items-center gap-2 border-t border-side-hover px-2 pt-3 pb-1">
              <span aria-hidden className="grid size-8 shrink-0 place-items-center rounded-full bg-here text-xs font-semibold text-side uppercase">{email.slice(0, 2)}</span>
              <div className={`min-w-0 ${text}`}>
                <p className="truncate" title={email}>{email}</p>
                {role && <p className="text-xs opacity-75">{role}</p>}
              </div>
            </div>
            <label className={`flex items-center justify-between gap-2 px-3 ${narrow ? 'lg:hidden' : ''}`}>
              Theme
              <select value={theme} onChange={(e) => { setTheme(e.target.value as Theme); saveTheme(e.target.value as Theme) }}
                className="min-h-8 pointer-coarse:min-h-11 rounded-[4px] border border-on-side/50 bg-side px-2 focus-visible:outline-focus-side">
                <option value="system">System</option>
                <option value="light">Light</option>
                <option value="dark">Dark</option>
              </select>
            </label>
            <NavLink to="/password" className={`${row} ${narrow ? 'lg:hidden' : ''}`}>Change password</NavLink>
            <Button className={row} onPress={signOut}><SignOut size={20} aria-hidden /><span className={text}>Sign out</span></Button>
          </div>
        </div>
      </div>
      <div className="min-w-0 flex-1">
        <CompanyBar writes={writes} admin={admin} />
        <main id="content" ref={main} tabIndex={-1} className="px-4 py-5 outline-none lg:px-6"><Fragment key={company?.id}><Outlet /></Fragment></main>
      </div>
    </div>
  )
}

function CompanyBar({ writes, admin }: { writes: boolean; admin: boolean }) {
  const { state, companies, company, period, choose } = useCompany()
  const navigate = useNavigate()
  const { pathname } = useLocation()
  const [find, setFind] = useState('')
  const swap = (id: string) => {
    if (unsaved.journal && !confirm('This journal has changes that are not saved to the server. Switch company anyway?')) return
    // a journal belongs to its company
    if (pathname.startsWith('/journals/')) navigate('/journals')
    choose(id)
  }
  return (
    <header className="flex min-h-15 flex-wrap items-center gap-x-4 gap-y-2 border-b border-line bg-page px-4 py-2 lg:px-6">
      {state === 'failed' && <p role="alert" className="text-error">Company details could not be loaded. Reload the page.</p>}
      {state === 'loading' && <p role="status" className="text-muted">Loading company.</p>}
      {state === 'ready' && !company && <p>No company yet.</p>}
      {state === 'ready' && company && (
        <>
          {companies.length > 1
            ? <select aria-label="Company" value={company.id} onChange={(e) => swap(e.target.value)}
                className="min-h-9 pointer-coarse:min-h-11 max-w-full rounded-[4px] border border-field bg-page px-2 font-semibold">
                {companies.map((c) => <option key={c.id} value={c.id}>{c.legalName}</option>)}
              </select>
            : <p className="font-semibold">{company.legalName}</p>}
          {period
            ? <Badge tone="info" icon={<CalendarCheck size={14} aria-hidden />}>Open period: {showDate(period.startDate)} to {showDate(period.endDate)}</Badge>
            : <Badge>No open period</Badge>}
          <div className="ml-auto flex flex-wrap items-center gap-3">
            {/* the journals screen has its own search */}
            {pathname !== '/journals' && (
              <form role="search" onSubmit={(e) => { e.preventDefault(); navigate(`/journals?q=${encodeURIComponent(find.trim())}`); setFind('') }}
                className="relative max-md:hidden">
                <MagnifyingGlass size={16} aria-hidden className="pointer-events-none absolute top-1/2 left-3 -translate-y-1/2 text-muted" />
                <input type="search" aria-label="Find a journal" placeholder="Find a journal" value={find} onChange={(e) => setFind(e.target.value)}
                  className="min-h-9 pointer-coarse:min-h-11 w-64 rounded-[6px] border border-field bg-page pr-2 pl-9 placeholder:text-muted" />
              </form>
            )}
            {writes && pathname !== '/journals/new' && (
              <Link to="/journals/new" className="flex min-h-9 pointer-coarse:min-h-11 items-center gap-2 rounded-[6px] bg-primary px-4 font-medium text-on-primary hover:bg-primary-hover">
                <Plus size={16} weight="bold" aria-hidden />New journal
              </Link>
            )}
          </div>
        </>
      )}
      {admin && <div className={company ? '' : 'ml-auto'}><Alarms /></div>}
    </header>
  )
}
