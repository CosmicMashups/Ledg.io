import { createContext, type ReactNode, use, useEffect, useState } from 'react'
import type { components } from '@/api/schema'
import { useSession } from '@/auth/session'
import { openPeriod } from '@/lib/access'
import { today } from '@/lib/dates'
import { Loading } from '@/ui/layout'

type Company = components['schemas']['Entity']
type Period = components['schemas']['Period']
type Value = {
  state: 'loading' | 'failed' | 'ready'
  companies: Company[]
  company?: Company
  period?: Period
  choose: (id: string) => void
  /** Read companies and periods again after a change. */
  reload: () => void
}
const Context = createContext<Value | null>(null)
export const useCompany = () => use(Context)!

/** For a screen that needs a company and has none: still loading, failed, or really none. */
export function NoCompany({ children }: { children: string }) {
  const { state, reload } = useCompany()
  return state === 'ready' ? <p>{children}</p> : <Loading failed={state === 'failed'} what="companies" retry={reload} />
}

/** The company being worked in and its open period, kept the same on every screen. */
export function CompanyProvider({ userId, children }: { userId: string; children: ReactNode }) {
  const { api } = useSession()
  const key = `ledg.company.${userId}`
  const [companies, setCompanies] = useState<Company[]>()
  const [failed, setFailed] = useState(false)
  const [chosen, setChosen] = useState(() => localStorage.getItem(key))
  const [period, setPeriod] = useState<{ of: string; period?: Period }>()
  const [round, setRound] = useState(0)
  const company = companies?.find((c) => c.id === chosen) ?? companies?.[0]

  useEffect(() => {
    api.GET('/api/entities').then(({ data }) => (data ? setCompanies(data) : setFailed(true)), () => setFailed(true))
  }, [api, round])

  const companyId = company?.id
  useEffect(() => {
    if (!companyId) return
    let stale = false
    api.GET('/api/entities/{entityId}/periods', { params: { path: { entityId: companyId } } }).then(
      ({ data }) => { if (!stale) data ? setPeriod({ of: companyId, period: openPeriod(data, today()) }) : setFailed(true) },
      () => !stale && setFailed(true))
    return () => { stale = true }
  }, [api, companyId, round])

  const choose = (id: string) => {
    localStorage.setItem(key, id)
    setChosen(id)
  }
  const reload = () => {
    setFailed(false)
    setRound((r) => r + 1)
  }
  const current = company && period?.of === company.id ? period : undefined
  const state = failed ? 'failed' : companies && (!company || current) ? 'ready' : 'loading'
  return <Context value={{ state, companies: companies ?? [], company, period: current?.period, choose, reload }}>{children}</Context>
}
