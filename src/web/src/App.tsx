import { Navigate, Route, Routes, useLocation, useSearchParams } from 'react-router'
import { Toaster } from 'sonner'
import { useSession } from '@/auth/session'
import { SignIn } from '@/auth/SignIn'
import { CompanyProvider } from '@/frame/company'
import { Frame } from '@/frame/Frame'
import { returnPath } from '@/lib/returnPath'
import { ChangePassword, NotBuilt } from '@/pages/pages'

export function App() {
  const { session } = useSession()
  const { pathname, search, hash } = useLocation()
  const [params] = useSearchParams()

  // the code and authenticator steps stay on /sign-in, so the return address survives them
  if (pathname === '/sign-in') return session.at === 'ready' ? <Navigate to={returnPath(params.get('next'))} replace /> : <SignIn />
  if (session.at === 'loading') return <p role="status" className="p-6">Loading.</p>
  if (session.at !== 'ready') return <Navigate to={`/sign-in?next=${encodeURIComponent(pathname + search + hash)}`} replace />

  const { me, email } = session
  return (
    <CompanyProvider userId={me.id}>
      <Toaster position="bottom-right" />
      <Routes>
        <Route element={<Frame isAdmin={me.isAdmin} email={email} />}>
          <Route index element={<NotBuilt title="Overview" />} />
          <Route path="journals" element={<NotBuilt title="Journals" />} />
          <Route path="accounts" element={<NotBuilt title="Accounts" />} />
          <Route path="reports" element={<NotBuilt title="Reports" />} />
          <Route path="periods" element={<NotBuilt title="Periods" />} />
          {me.isAdmin && <Route path="settings" element={<NotBuilt title="Settings" />} />}
          <Route path="password" element={<ChangePassword />} />
          <Route path="*" element={<NotBuilt title="Page not found" />} />
        </Route>
      </Routes>
    </CompanyProvider>
  )
}
