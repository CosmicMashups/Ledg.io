import { Navigate, Route, Routes, useLocation, useSearchParams } from 'react-router'
import { CheckCircle, WarningCircle } from '@phosphor-icons/react'
import { Toaster } from 'sonner'
import { useSession } from '@/auth/session'
import { CodeDialog } from '@/auth/CodeDialog'
import { SignIn } from '@/auth/SignIn'
import { CompanyProvider } from '@/frame/company'
import { Frame } from '@/frame/Frame'
import { returnPath } from '@/lib/returnPath'
import { Splash } from '@/ui/Splash'
import { Accounts } from '@/pages/Accounts'
import { JournalPage } from '@/pages/journals/Journal'
import { JournalList } from '@/pages/journals/List'
import { ChangePassword, NotBuilt } from '@/pages/pages'
import { Overview } from '@/pages/Overview'
import { Periods } from '@/pages/Periods'
import { Reports } from '@/pages/reports/Reports'
import { Settings } from '@/pages/settings/Settings'

export function App() {
  const { session } = useSession()
  const { pathname, search, hash } = useLocation()
  const [params] = useSearchParams()

  if (session.at === 'loading') return <Splash step="Checking your sign-in." />
  // the code and authenticator steps stay on /sign-in, so the return address survives them
  if (pathname === '/sign-in') return session.at === 'ready' ? <Navigate to={returnPath(params.get('next'))} replace /> : <SignIn />
  if (session.at !== 'ready') return <Navigate to={`/sign-in?next=${encodeURIComponent(pathname + search + hash)}`} replace />

  const { me, email } = session
  return (
    <CompanyProvider key={me.id} userId={me.id}>
      <Toaster position="bottom-right"
        icons={{ success: <CheckCircle size={20} className="text-ok" aria-hidden />, error: <WarningCircle size={20} className="text-error" aria-hidden /> }}
        toastOptions={{ style: { background: 'var(--panel)', color: 'var(--ink)', border: '1px solid var(--line)' } }} />
      <CodeDialog />
      <Routes>
        <Route element={<Frame email={email} />}>
          <Route index element={<Overview />} />
          <Route path="journals" element={<JournalList />} />
          <Route path="journals/new" element={<JournalPage key="new" />} />
          <Route path="journals/:id" element={<JournalPage />} />
          <Route path="accounts" element={<Accounts isAdmin={me.isAdmin} />} />
          <Route path="reports/:tab?" element={<Reports />} />
          <Route path="periods" element={<Periods isAdmin={me.isAdmin} />} />
          <Route path="settings/:tab?/:section?" element={<Settings selfId={me.id} isAdmin={me.isAdmin} />} />
          <Route path="password" element={<ChangePassword />} />
          <Route path="*" element={<NotBuilt title="Page not found" />} />
        </Route>
      </Routes>
    </CompanyProvider>
  )
}
