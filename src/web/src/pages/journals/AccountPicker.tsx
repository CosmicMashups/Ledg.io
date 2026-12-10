import { useEffect, useId, useRef, useState } from 'react'
import { findAccounts } from '@/lib/accounts'

type Account = { id: string; code: string; name: string }
const label = (a: Account) => `${a.code} ${a.name}`

/** Type part of a code or name; Enter or Tab takes the highlighted account. */
export function AccountPicker({ accounts, value, onChange, onEnter, ...input }: {
  accounts: Account[]; value: string; onChange: (id: string) => void; onEnter: () => void
  'aria-label': string; 'aria-invalid'?: boolean; className?: string
}) {
  const list = useId()
  const [text, setText] = useState<string>()   // undefined while nothing is being typed
  const [at, setAt] = useState(0)
  const box = useRef<HTMLUListElement>(null)
  const field = useRef<HTMLInputElement>(null)
  const [, moved] = useState(0)
  const chosen = accounts.find((a) => a.id === value)
  const open = text !== undefined
  const matches = open ? findAccounts(accounts, text).slice(0, 50) : []

  useEffect(() => { box.current?.children[at]?.scrollIntoView({ block: 'nearest' }) }, [at])

  // fixed to the field, so a table that scrolls sideways cannot cut the list off
  useEffect(() => {
    if (!open) return
    const follow = () => moved((n) => n + 1)
    addEventListener('scroll', follow, true)
    addEventListener('resize', follow)
    return () => { removeEventListener('scroll', follow, true); removeEventListener('resize', follow) }
  }, [open])
  const rect = open ? field.current?.getBoundingClientRect() : undefined

  const take = (a?: Account) => {
    if (a) onChange(a.id)
    else if (text === '') onChange('')
    setText(undefined)
  }

  return (
    <div>
      <input {...input} ref={field} role="combobox" aria-expanded={open} aria-controls={list} aria-autocomplete="list" autoComplete="off"
        aria-activedescendant={open && matches[at] ? `${list}-${at}` : undefined}
        value={text ?? (chosen ? label(chosen) : '')}
        onChange={(e) => { setText(e.target.value); setAt(0) }}
        onFocus={(e) => e.target.select()}
        onBlur={() => take(text ? matches[at] : undefined)}
        onKeyDown={(e) => {
          if (e.key === 'ArrowDown' || e.key === 'ArrowUp') {
            e.preventDefault()
            if (!open) { setText(''); setAt(0) }
            else setAt(Math.max(0, Math.min(matches.length - 1, at + (e.key === 'ArrowDown' ? 1 : -1))))
          } else if (e.key === 'Enter') {
            e.preventDefault()
            if (open) take(matches[at])
            else onEnter()
          } else if (e.key === 'Escape') setText(undefined)
        }} />
      {open && (
        <ul ref={box} id={list} role="listbox" aria-label="Accounts" style={rect && { top: rect.bottom, left: Math.max(0, Math.min(rect.left, innerWidth - 288)) }} className="fixed z-10 max-h-60 w-72 max-w-[80vw] overflow-y-auto border border-field bg-page shadow-lg">
          {matches.map((a, i) => (
            <li key={a.id} id={`${list}-${i}`} role="option" aria-selected={i === at}
              onPointerDown={(e) => { e.preventDefault(); take(a) }}
              className={`cursor-pointer px-2 py-2 ${i === at ? 'bg-primary text-on-primary' : ''}`}>
              {label(a)}
            </li>
          ))}
          {!matches.length && <li className="px-2 py-2 text-muted">No account matches.</li>}
        </ul>
      )}
    </div>
  )
}
