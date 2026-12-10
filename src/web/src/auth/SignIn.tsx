import { type FormEvent, useEffect, useState } from 'react'
import { Form } from 'react-aria-components'
import { Button, Field, Problem } from '@/ui/controls'
import { useSession } from './session'
import { SignInLayout } from './SignInLayout'

const values = (e: FormEvent<HTMLFormElement>) => {
  e.preventDefault()
  return Object.fromEntries(new FormData(e.currentTarget)) as Record<string, string>
}

function Password() {
  const { supabase, refresh } = useSession()
  const [problem, setProblem] = useState('')
  const [busy, setBusy] = useState(false)
  return (
    <Form className="flex flex-col gap-4" onSubmit={async (e) => {
      const { email, password } = values(e)
      setBusy(true)
      setProblem('')
      const { error } = await supabase.auth.signInWithPassword({ email, password })
      // never says which of the two was wrong
      if (error) setProblem(error.status === 400 ? 'The email or password is wrong.' : 'Sign-in cannot be reached. Try again.')
      else await refresh()
      setBusy(false)
    }}>
      <h1>Sign in</h1>
      <Problem>{problem}</Problem>
      <Field label="Email" name="email" type="email" isRequired autoComplete="username" />
      <Field label="Password" name="password" type="password" isRequired autoComplete="current-password" />
      <Button type="submit" isPending={busy}>Sign in</Button>
      <p className="text-muted text-sm text-pretty">Forgot your password? Your administrator can reset it.</p>
    </Form>
  )
}

function CodeForm({ factorId, title, action, children }: { factorId: string; title: string; action: string; children?: React.ReactNode }) {
  const { supabase, refresh, signOut } = useSession()
  const [problem, setProblem] = useState('')
  const [busy, setBusy] = useState(false)
  return (
    <Form className="flex flex-col gap-4" onSubmit={async (e) => {
      const { code } = values(e)
      setBusy(true)
      setProblem('')
      const { error } = await supabase.auth.mfa.challengeAndVerify({ factorId, code: code.replace(/\s/g, '') })
      if (error) setProblem('That code did not work. Enter the newest one from your app.')
      else await refresh()
      setBusy(false)
    }}>
      <h1>{title}</h1>
      {children}
      <Problem>{problem}</Problem>
      <Field label="6-digit code" name="code" isRequired autoFocus input={{ inputMode: 'numeric', autoComplete: 'one-time-code', maxLength: 7 }} />
      <Button type="submit" isPending={busy}>{action}</Button>
      <Button variant="quiet" onPress={signOut}>Sign out</Button>
    </Form>
  )
}

function Setup() {
  const { supabase, signOut } = useSession()
  const [factor, setFactor] = useState<{ id: string; qr: string; secret: string }>()
  const [problem, setProblem] = useState('')
  useEffect(() => {
    let gone = false
    void (async () => {
      // an abandoned earlier setup would block a new one
      const { data } = await supabase.auth.mfa.listFactors()
      for (const f of data?.all ?? []) if (f.status === 'unverified') await supabase.auth.mfa.unenroll({ factorId: f.id })
      if (gone) return
      const added = await supabase.auth.mfa.enroll({ factorType: 'totp' })
      if (added.error) setProblem('An authenticator cannot be set up just now. Sign out and try again.')
      else setFactor({ id: added.data.id, qr: added.data.totp.qr_code, secret: added.data.totp.secret })
    })()
    return () => { gone = true }
  }, [supabase])

  if (!factor)
    return (
      <>
        <h1>Set up your authenticator</h1>
        {problem ? <Problem>{problem}</Problem> : <p role="status">Preparing your code.</p>}
        <Button variant="quiet" onPress={signOut}>Sign out</Button>
      </>
    )
  return (
    <CodeForm factorId={factor.id} title="Set up your authenticator" action="Finish setup">
      <p>You can post entries, so a second step protects your login. Scan this with an authenticator app, then enter the code it shows.</p>
      <img src={factor.qr} alt="QR code for your authenticator app" className="size-44 self-start rounded-[4px] bg-white p-2" />
      <p className="text-muted text-sm">Cannot scan? Enter this key in the app: <code className="break-all text-ink">{factor.secret}</code></p>
    </CodeForm>
  )
}

export function SignIn() {
  const { session, refresh, signOut } = useSession()
  return (
    // the first form simply appears; later steps slide in
    <SignInLayout step={session.at === 'loading' || session.at === 'signedOut' ? 'start' : session.at}>
      {session.at === 'signedOut' && <Password />}
      {session.at === 'code' && <CodeForm factorId={session.factorId} title="Enter your code" action="Verify" />}
      {session.at === 'setup' && <Setup />}
      {session.at === 'noAccess' && (
        <>
          <h1>Your login is not set up in Ledg.io</h1>
          <p>Give your administrator this user ID so they can add you.</p>
          <code className="break-all select-all">{session.userId}</code>
          <Button onPress={refresh}>Check again</Button>
          <Button variant="quiet" onPress={signOut}>Sign out</Button>
        </>
      )}
      {session.at === 'unreachable' && (
        <>
          <h1>Ledg.io cannot be reached</h1>
          <p>Check your connection, then try again.</p>
          <Button onPress={refresh}>Try again</Button>
        </>
      )}
      {(session.at === 'loading' || session.at === 'ready') && <p role="status">Signing you in.</p>}
    </SignInLayout>
  )
}
