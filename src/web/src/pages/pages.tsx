import { useEffect, useState } from 'react'
import { Form } from 'react-aria-components'
import { toast } from 'sonner'
import { useSession } from '@/auth/session'
import { Button, Field, Problem } from '@/ui/controls'

export function useTitle(title: string) {
  useEffect(() => { document.title = `${title} - Ledg.io` }, [title])
}

/** A screen of a later stage: says so plainly and shows no made-up content. */
export function NotBuilt({ title }: { title: string }) {
  useTitle(title)
  return (
    <>
      <h1>{title}</h1>
      <p className="mt-2 text-muted">This screen is not built yet.</p>
    </>
  )
}

export function ChangePassword() {
  useTitle('Change password')
  const { supabase } = useSession()
  const [password, setPassword] = useState('')
  const [again, setAgain] = useState('')
  const [problem, setProblem] = useState('')
  const [busy, setBusy] = useState(false)
  return (
    <Form className="flex max-w-88 flex-col gap-4" onSubmit={async (e) => {
      e.preventDefault()
      setProblem('')
      if (password !== again) return setProblem('The two passwords are not the same.')
      setBusy(true)
      const { error } = await supabase.auth.updateUser({ password })
      setBusy(false)
      if (!error) {
        setPassword('')
        setAgain('')
        toast.success('Password changed')
      } else if (error.code === 'reauthentication_needed') setProblem('Sign out, sign in again, then change your password.')
      else setProblem(error.code === 'weak_password' || error.code === 'same_password' ? error.message : 'The password was not changed. Try again.')
    }}>
      <h1>Change password</h1>
      <Problem>{problem}</Problem>
      <Field label="New password" type="password" isRequired value={password} onChange={setPassword} input={{ autoComplete: 'new-password' }} />
      <Field label="New password again" type="password" isRequired value={again} onChange={setAgain} input={{ autoComplete: 'new-password' }} />
      <Button type="submit" isPending={busy} className="self-start">Change password</Button>
    </Form>
  )
}
