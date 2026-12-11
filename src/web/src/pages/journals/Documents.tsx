import { Warning } from '@phosphor-icons/react'
import { type DragEvent, useState } from 'react'
import { toast } from 'sonner'
import type { components } from '@/api/schema'
import { useSession } from '@/auth/session'
import { useCompany } from '@/frame/company'
import { problemText } from '@/lib/problem'
import { Confirm } from '@/ui/confirm'
import { Button, Problem } from '@/ui/controls'
import { Card } from '@/ui/layout'

type File_ = components['schemas']['Attachment']

// browsers disagree on what a CSV or an Office file is, so the name decides
const types: Record<string, string> = {
  pdf: 'application/pdf', jpg: 'image/jpeg', jpeg: 'image/jpeg', png: 'image/png', webp: 'image/webp', csv: 'text/csv', txt: 'text/plain',
  xlsx: 'application/vnd.openxmlformats-officedocument.spreadsheetml.sheet',
  docx: 'application/vnd.openxmlformats-officedocument.wordprocessingml.document',
}

const size = (bytes: number) => (bytes < 1024 * 1024 ? `${Math.max(1, Math.round(bytes / 1024))} KB` : `${(bytes / 1048576).toFixed(1)} MB`)

const put = (url: string, file: File, type: string, progress: (percent: number) => void) => new Promise<boolean>((resolve) => {
  const request = new XMLHttpRequest()
  request.open('PUT', url)
  request.setRequestHeader('content-type', type)
  request.upload.onprogress = (e) => progress(Math.round((e.loaded / e.total) * 100))
  request.onload = () => resolve(request.status < 300)
  request.onerror = () => resolve(false)
  request.send(file)
})

export function Documents({ files, canAdd, canRemove, ready, done }: {
  files: File_[]; canAdd: boolean; canRemove: boolean
  /** Saves the journal if it needs it and gives its id. */
  ready: () => Promise<string | undefined>
  /** Read the journal again: its documents and version changed. */
  done: (journalId: string) => void
}) {
  const { api } = useSession()
  const { company } = useCompany()
  const entityId = company!.id
  const [sending, setSending] = useState<{ name: string; percent: number }>()
  const [problem, setProblem] = useState('')
  const [removing, setRemoving] = useState<File_>()

  const attach = async (file: File) => {
    setProblem('')
    const type = types[file.name.split('.').pop()!.toLowerCase()]
    if (!type) return setProblem('Attach a PDF, picture, CSV, text, Excel or Word file.')
    setSending({ name: file.name, percent: 0 })
    let journalId: string | undefined
    try {
      journalId = await ready()
      if (!journalId) return
      const hash = await crypto.subtle.digest('SHA-256', await file.arrayBuffer())
      const sha256 = [...new Uint8Array(hash)].map((b) => b.toString(16).padStart(2, '0')).join('')
      const declared = await api.POST('/api/entities/{entityId}/journals/{id}/attachments', {
        params: { path: { entityId, id: journalId } }, body: { fileName: file.name, contentType: type, size: file.size, sha256 },
        headers: { 'Idempotency-Key': crypto.randomUUID() },
      })
      if (!declared.data) {
        // the journal may just have been saved, so go to it either way
        toast.error(problemText(declared.error, declared.response.status))
        return done(journalId)
      }
      const params = { path: { entityId, id: declared.data.id } }
      const signed = await api.POST('/api/entities/{entityId}/attachments/{id}/upload-url', { params })
      if (!signed.data) toast.error(problemText(signed.error, signed.response.status))
      else if (!await put(signed.data.url, file, type, (percent) => setSending({ name: file.name, percent }))) toast.error(`${file.name} was not uploaded.`)
      else {
        const checked = await api.POST('/api/entities/{entityId}/attachments/{id}/complete', { params })
        if (checked.response.ok) toast.success('Document attached')
        else toast.error(problemText(checked.error, checked.response.status))
      }
      done(journalId)
    } catch {
      toast.error(`${file.name} was not uploaded. Check your connection and try again.`)
      if (journalId) done(journalId)
    } finally {
      setSending(undefined)
    }
  }

  const download = async (f: File_) => {
    setProblem('')
    try {
      const { data, error, response } = await api.GET('/api/entities/{entityId}/attachments/{id}/download', { params: { path: { entityId, id: f.id } } })
      if (!data) return setProblem(problemText(error, response.status))
      // storage names the file; the link only has to be followed
      const link = document.createElement('a')
      link.href = data.url
      link.click()
    } catch {
      setProblem('The file could not be fetched. Check your connection and try again.')
    }
  }

  const drop = (e: DragEvent) => {
    e.preventDefault()
    const file = e.dataTransfer.files[0]
    if (file && !sending) attach(file)
  }

  return (
    <Card title="Documents">
      <div className="flex flex-col gap-2 p-4">
      {!files.length && <p className="text-muted">None attached.</p>}
      <ul>
        {files.map((f) => (
          <li key={f.id} className="flex flex-wrap items-center gap-3 border-b border-line py-2">
            <span className="min-w-0 break-all">{f.fileName}</span>
            <span className="text-muted">{size(Number(f.size))}</span>
            {f.status !== 'attached' && <span className="text-warn"><Warning size={18} aria-hidden className="mr-1 inline align-text-bottom text-warn" />Not uploaded</span>}
            <span className="ml-auto flex gap-2">
              {f.status === 'attached' && <Button variant="quiet" aria-label={`Download ${f.fileName}`} onPress={() => download(f)}>Download</Button>}
              {(canRemove || (canAdd && f.status !== 'attached')) && <Button variant="quiet" aria-label={`Remove ${f.fileName}`} onPress={() => setRemoving(f)}>Remove</Button>}
            </span>
          </li>
        ))}
      </ul>
      {canAdd && (
        <div onDragOver={(e) => e.preventDefault()} onDrop={drop} className="border border-dashed border-field p-3">
          <label className="flex flex-col gap-1 font-medium">
            Add a document
            <input type="file" disabled={!!sending} accept={Object.keys(types).map((t) => `.${t}`).join(',')} className="min-h-9 pointer-coarse:min-h-11 font-normal"
              onChange={(e) => { const file = e.target.files?.[0]; e.target.value = ''; if (file) attach(file) }} />
          </label>
          <p className="text-muted text-sm">Or drop a file here.</p>
        </div>
      )}
      {sending && (
        <p role="status" className="flex items-center gap-3">
          <progress max={100} value={sending.percent} aria-label={`Uploading ${sending.name}`} className="accent-primary" />
          Uploading {sending.name}
        </p>
      )}
      <Problem>{problem}</Problem>
      {removing && (
        <Confirm title="Remove this document?" action="Remove document" onClose={() => setRemoving(undefined)} onConfirm={async () => {
          // unsaved edits go first: removing changes the draft's version
          const id = await ready()
          if (!id) return 'The journal could not be saved, so nothing was removed.'
          const { error, response } = await api.DELETE('/api/entities/{entityId}/attachments/{id}', { params: { path: { entityId, id: removing.id } } })
          if (!response.ok) return problemText(error, response.status)
          setRemoving(undefined)
          toast.success('Document removed')
          done(id)
        }}>
          <p>{removing.fileName} is removed from this journal of {company!.legalName}. This cannot be undone.</p>
        </Confirm>
      )}
      </div>
    </Card>
  )
}

