import { Bell, Warning } from '@phosphor-icons/react'
import { useEffect, useState } from 'react'
import { Button as Pressable, Dialog, Heading, Modal, ModalOverlay } from 'react-aria-components'
import { useLocation } from 'react-router'
import { useSession } from '@/auth/session'
import { Button, Problem } from '@/ui/controls'
import { useLoad } from '@/ui/layout'

const seen = 'ledg.alarms.seen'

/** What each alarm is called and what to do about it. The server says what happened. */
function told(key: string) {
  if (key === 'database-size') return ['The database is nearly full', 'Raise the plan or the size limit.']
  if (key === 'no-backup') return ['No recent backup', 'Run the nightly job and read what it reports.']
  if (key === 'failed:digests') return ['The books failed a check', 'Stop and treat this as possible tampering or data loss. Keep the backups.']
  return [`The ${key.replace('failed:', '')} job failed`, 'Fix the cause, then run the nightly job again.']
}

/**
 * Problems with backups and the database, for the administrator. An alarm stays until its cause is gone:
 * closing the dialog only closes it, and the button keeps the count.
 */
export function Alarms() {
  const { api } = useSession()
  const { pathname } = useLocation()
  const [open, setOpen] = useState(false)
  const read = useLoad(() => api.GET('/api/alarms'), 'alarms')
  const alarms = Array.isArray(read.data) ? read.data : []
  const raised = alarms.map((a) => a.key).join()
  const { reload } = read

  useEffect(() => { reload() }, [pathname, reload])
  // opens by itself once for each new set of problems in this tab
  useEffect(() => {
    if (raised && sessionStorage.getItem(seen) !== raised) setOpen(true)
  }, [raised])
  const close = () => {
    sessionStorage.setItem(seen, raised)
    setOpen(false)
  }

  return (
    <>
      <Pressable onPress={() => setOpen(true)} aria-label={alarms.length ? `Alarms, ${alarms.length} to look at` : 'Alarms'}
        className="relative grid size-9 pointer-coarse:size-11 cursor-pointer place-items-center rounded-[4px] hover:bg-panel">
        <Bell size={20} aria-hidden />
        {!!alarms.length && <span aria-hidden className="absolute -top-0.5 -right-0.5 rounded-full bg-error px-1.5 text-xs font-semibold text-page">{alarms.length}</span>}
      </Pressable>
      {open && (
        <ModalOverlay isOpen onOpenChange={(now) => !now && close()} className="fixed inset-0 z-10 grid place-items-center bg-black/50 p-4">
          <Modal className="w-full max-w-lg">
            <Dialog className="flex max-h-[80dvh] flex-col gap-4 overflow-y-auto rounded-[6px] border border-line bg-page p-5 text-ink outline-none">
              <Heading slot="title" className="text-lg font-semibold">Alarms</Heading>
              {read.failed && <Problem>The alarms could not be checked. Reload the page.</Problem>}
              {!read.failed && !alarms.length && <p>Nothing needs attention.</p>}
              {!!alarms.length && (
                <ul className="flex flex-col">
                  {alarms.map((a) => {
                    const [title, todo] = told(a.key!)
                    return (
                      <li key={a.key} className="flex gap-2 border-b border-line py-3">
                        <Warning size={18} aria-hidden className="mt-0.5 shrink-0 text-warn" />
                        <div className="min-w-0 break-words">
                          <p className="font-semibold">{title}</p>
                          <p>{a.text}</p>
                          <p className="text-muted">{todo}</p>
                        </div>
                      </li>
                    )
                  })}
                </ul>
              )}
              <Button variant="quiet" className="self-start" onPress={close}>Close</Button>
            </Dialog>
          </Modal>
        </ModalOverlay>
      )}
    </>
  )
}
