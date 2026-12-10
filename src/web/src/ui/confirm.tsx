import { type ReactNode, useState } from 'react'
import { Dialog, Heading, Modal, ModalOverlay } from 'react-aria-components'
import { Button, Problem } from './controls'

/** One question before something that is hard to take back. `onConfirm` returns a problem to show, or nothing. */
export function Confirm({ title, action, onConfirm, onClose, children }: {
  title: string; action: string; onConfirm: () => Promise<string | void>; onClose: () => void; children: ReactNode
}) {
  const [problem, setProblem] = useState('')
  const [busy, setBusy] = useState(false)
  return (
    <ModalOverlay isOpen onOpenChange={(open) => !open && !busy && onClose()} className="fixed inset-0 z-10 grid place-items-center bg-black/50 p-4">
      <Modal className="w-full max-w-96">
        <Dialog className="flex flex-col gap-4 rounded-[6px] border border-line bg-page p-5 text-ink outline-none">
          <Heading slot="title" className="text-lg font-semibold">{title}</Heading>
          {children}
          <Problem>{problem}</Problem>
          <div className="flex flex-wrap gap-2">
            <Button isPending={busy} onPress={async () => {
              setBusy(true)
              setProblem('')
              const wrong = await onConfirm().catch(() => 'That did not go through. Check your connection and try again.')
              setBusy(false)
              if (wrong) setProblem(wrong)
            }}>{action}</Button>
            <Button variant="quiet" isDisabled={busy} onPress={onClose}>Cancel</Button>
          </div>
        </Dialog>
      </Modal>
    </ModalOverlay>
  )
}
