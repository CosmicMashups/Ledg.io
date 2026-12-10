import { Warning } from '@phosphor-icons/react'
import { useEffect, useState } from 'react'
import { Link } from 'react-router'
import { toast } from 'sonner'
import type { components } from '@/api/schema'
import { useSession } from '@/auth/session'
import { useCompany } from '@/frame/company'
import { showDate } from '@/lib/dates'
import { saveFile } from '@/lib/money'
import { problemText } from '@/lib/problem'
import { Confirm } from '@/ui/confirm'
import { Button, Field, Problem } from '@/ui/controls'

type Period = components['schemas']['Period']
export type Ask = { what: 'close' | 'reopen'; period: Period }

/** Closing and reopening a period, and what comes of it. */
export function Closing({ ask, done, changed }: { ask?: Ask; done: () => void; changed: () => void }) {
  const { api } = useSession()
  const { company } = useCompany()
  const entityId = company!.id
  const [drafts, setDrafts] = useState<components['schemas']['JournalList']['journals']>()
  const [problem, setProblem] = useState('')
  const [digest, setDigest] = useState<{ end: string; text: string }>()
  const [reason, setReason] = useState('')
  const [key, setKey] = useState('')
  const period = ask?.period
  const name = period ? `${showDate(period.startDate)} to ${showDate(period.endDate)}` : ''

  // drafts in the period would be refused, so they are shown before anything is asked
  useEffect(() => {
    setDrafts(undefined)
    setProblem('')
    setReason('')
    setKey(crypto.randomUUID())
    if (ask?.what !== 'close') return
    let stale = false
    const failed = () => { if (!stale) { setProblem('The drafts of this period could not be read. Press Close again.'); done() } }
    api.GET('/api/entities/{entityId}/journals', {
      params: { path: { entityId }, query: { status: 'draft', from: ask.period.startDate, to: ask.period.endDate, pageSize: 50 } },
    }).then(({ data }) => { if (!stale) data ? setDrafts(data.journals) : failed() }, failed)
    return () => { stale = true }
    // eslint-disable-next-line
  }, [ask])

  const close = async () => {
    const { data, error, response } = await api.POST('/api/entities/{entityId}/periods/{id}/close', { params: { path: { entityId, id: period!.id } } })
    if (!data) return problemText(error, response.status)
    setDigest({ end: period!.endDate, text: JSON.stringify(data.digest, null, 2) })
    done()
    changed()
    toast.success('Period closed')
  }
  const reopen = async () => {
    if (!reason.trim()) return 'Give the reason for reopening.'
    const { error, response } = await api.POST('/api/entities/{entityId}/periods/{id}/reopen', {
      params: { path: { entityId, id: period!.id } }, body: { reason: reason.trim() }, headers: { 'Idempotency-Key': key },
    })
    if (!response.ok) return problemText(error, response.status)
    setDigest(undefined)
    done()
    changed()
    toast.success('Period reopened')
  }

  return (
    <>
      <Problem>{problem}</Problem>
      {digest && (
        <div className="mt-4 flex flex-wrap items-center gap-3 border border-line bg-panel p-3">
          <p>Keep the digest of the period ending {showDate(digest.end)} outside this system. Verify books can check against it later.</p>
          <Button onPress={() => saveFile(new Blob([digest.text], { type: 'application/json' }), `digest-${digest.end}.json`)}>Download digest</Button>
        </div>
      )}
      {ask?.what === 'close' && !!drafts?.length && (
        <div role="alert" className="mt-4 border border-warn p-3">
          <p><Warning size={18} aria-hidden className="mr-1 inline align-text-bottom text-warn" /><strong>Post or discard these drafts before closing {name}.</strong></p>
          <ul className="list-disc pl-5">
            {drafts.map((j) => <li key={j.id}><Link className="underline" to={`/journals/${j.id}`}>{j.description || 'No description'}</Link>, {showDate(j.accountingDate)}</li>)}
          </ul>
          <Button variant="quiet" className="mt-2" onPress={done}>Dismiss</Button>
        </div>
      )}
      {ask?.what === 'close' && drafts?.length === 0 && (
        <Confirm title="Close this period?" action="Close period" onConfirm={close} onClose={done}>
          <p>{company!.legalName}, {name}. Nothing more can be posted in it unless it is reopened.</p>
        </Confirm>
      )}
      {ask?.what === 'reopen' && (
        <Confirm title="Reopen this period?" action="Reopen period" onConfirm={reopen} onClose={done}>
          <p>{company!.legalName}, {name}. The reason is kept in the audit trail.</p>
          <Field label="Reason" value={reason} onChange={setReason} input={{ maxLength: 500 }} />
        </Confirm>
      )}
    </>
  )
}
