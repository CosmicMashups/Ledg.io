import { BookOpenText, CalendarBlank, ChartBar, Gear, House, List, ListNumbers, SidebarSimple, SignOut } from '@phosphor-icons/react'
import { Fragment, useEffect, useRef, useState } from 'react'
import { Button } from 'react-aria-components'
import { NavLink, Outlet, useLocation, useNavigate } from 'react-router'
import { useSession } from '@/auth/session'
import { showDate } from '@/lib/dates'
import { unsaved } from '@/lib/preferences'
import { savedTheme, saveTheme, type Theme } from '@/theme'
import { enter, gsap, reduced, useEnterOnChange, useGSAP } from '@/ui/motion'
import { useCompany } from './company'

const items = [
  { to: '/', label: 'Overview', icon: House },
  { to: '/journals', label: 'Journals', icon: BookOpenText },
  { to: '/accounts', label: 'Accounts', icon: ListNumbers },
  { to: '/reports', label: 'Reports', icon: ChartBar },
  { to: '/periods', label: 'Periods', icon: CalendarBlank },
  { to: '/settings', label: 'Settings', icon: Gear },
]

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
        <div className="flex items-center justify-between gap-2 p-3">
          <p className={`font-logo px-2 text-2xl font-semibold ${text}`}>Ledg.io</p>
          <Button className={`${row} lg:hidden`} aria-expanded={menu} onPress={() => setMenu(!menu)}><List size={20} aria-hidden />Menu</Button>
          <Button className={`${row} max-lg:hidden`} aria-label={narrow ? 'Expand sidebar' : 'Collapse sidebar'} onPress={() => {
            localStorage.setItem('ledg.sidebar', narrow ? 'full' : 'icons')
            width.current = side.current?.offsetWidth
            setNarrow(!narrow)
          }}><SidebarSimple size={20} aria-hidden /></Button>
        </div>
        <div ref={drawer} className={`flex-1 flex-col justify-between gap-6 px-2 pb-3 lg:flex ${menu ? 'flex' : 'max-lg:hidden'}`}>
          <nav aria-label="Main" className="flex flex-col gap-1">
            {items.map(({ to, label, icon: Icon }) => (
              <NavLink key={to} to={to} end={to === '/'} title={narrow ? label : undefined}
                className={({ isActive }) => `${row} ${isActive ? 'bg-side-hover text-here font-semibold' : ''}`}>
                <Icon size={20} aria-hidden /><span className={text}>{label}</span>
              </NavLink>
            ))}
          </nav>
          <div className="flex flex-col gap-1 text-sm">
            <p className={`truncate px-3 ${text}`}>{email}</p>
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
        <CompanyBar />
        <main id="content" ref={main} tabIndex={-1} className="px-4 py-6 outline-none lg:px-8"><Fragment key={company?.id}><Outlet /></Fragment></main>
      </div>
    </div>
  )
}

function CompanyBar() {
  const { state, companies, company, period, choose } = useCompany()
  const navigate = useNavigate()
  const { pathname } = useLocation()
  const swap = (id: string) => {
    if (unsaved.journal && !confirm('This journal has changes that are not saved to the server. Switch company anyway?')) return
    // a journal belongs to its company
    if (pathname.startsWith('/journals/')) navigate('/journals')
    choose(id)
  }
  return (
    <header className="flex min-h-14 flex-wrap items-center gap-x-6 gap-y-1 border-b border-line bg-panel px-4 py-2 lg:px-8">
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
          <p className="text-muted">{period ? `Open period: ${showDate(period.startDate)} to ${showDate(period.endDate)}` : 'No open period'}</p>
        </>
      )}
    </header>
  )
}
