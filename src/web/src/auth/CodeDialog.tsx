import { useEffect, useRef, useState } from 'react'
import { Dialog, Form, Heading, Modal, ModalOverlay } from 'react-aria-components'
import { onCodeNeeded } from '@/api/client'
import { useCompany } from '@/frame/company'
import { Button, Field, Problem } from '@/ui/controls'
import { enter } from '@/ui/motion'
import { useSession } from './session'

const arrive = (el: HTMLElement | null) => { if (el) enter(el, { y: 8, scale: 0.97 }) }

/** The one dialog in the app: a protected action waits here for a fresh code, then carries on where it was. */
export function CodeDialog() {
  const { supabase } = useSession()
  const { company } = useCompany()
  const [action, setAction] = useState('')
  const [open, setOpen] = useState(false)
  const [problem, setProblem] = useState('')
  const [busy, setBusy] = useState(false)
  const answer = useRef<(ok: boolean) => void>(undefined)

  useEffect(() => {
    onCodeNeeded((what) => new Promise((resolve) => {
      setAction(what)
      answer.current = resolve
      setProblem('')
      setOpen(true)
    }))
    // gone while open: answer, or later actions would wait on it for ever
    return () => {
      onCodeNeeded(undefined)
      answer.current?.(false)
    }
  }, [])

  const close = (ok: boolean) => {
    setOpen(false)
    setBusy(false)
    answer.current?.(ok)
  }

  return (
    <ModalOverlay isOpen={open} onOpenChange={(next) => !next && close(false)} className="fixed inset-0 z-20 grid place-items-center bg-black/50 p-4">
      <Modal ref={arrive} className="w-full max-w-88">
        <Dialog className="rounded-[6px] border border-line bg-page p-5 text-ink outline-none">
          <Form className="flex flex-col gap-4" onSubmit={async (e) => {
            e.preventDefault()
            const code = String(new FormData(e.currentTarget).get('code')).replace(/\s/g, '')
            setBusy(true)
            setProblem('')
            const factor = (await supabase.auth.mfa.listFactors()).data?.totp[0]
            const failed = factor ? (await supabase.auth.mfa.challengeAndVerify({ factorId: factor.id, code })).error : true
            if (!failed) return close(true)
            setProblem('That code did not work. Enter the newest one from your app.')
            setBusy(false)
          }}>
            <Heading slot="title" className="text-lg font-semibold">Enter your code again</Heading>
            <p className="text-muted">To {action}{company ? ` in ${company.legalName}` : ''}, enter a recent code from your authenticator app. What you typed is kept.</p>
            <Problem>{problem}</Problem>
            <Field label="6-digit code" name="code" isRequired autoFocus input={{ inputMode: 'numeric', autoComplete: 'one-time-code', maxLength: 7 }} />
            <div className="flex gap-2">
              <Button type="submit" isPending={busy}>Confirm</Button>
              <Button variant="quiet" onPress={() => close(false)}>Cancel</Button>
            </div>
          </Form>
        </Dialog>
      </Modal>
    </ModalOverlay>
  )
}
