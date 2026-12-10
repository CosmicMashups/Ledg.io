import { createContext, type ReactNode, use, useEffect, useState } from 'react'
import type { components } from '@/api/schema'
import { useSession } from '@/auth/session'
import { openPeriod } from '@/lib/access'
import { today } from '@/lib/dates'

type Company = components['schemas']['Entity']
type Period = components['schemas']['Period']
type Value = {
  state: 'loading' | 'failed' | 'ready'
  companies: Company[]
  company?: Company
  period?: Period
  choose: (id: string) => void
}
const Context = createContext<Value | null>(null)
export const useCompany = () => use(Context)!

/** The company being worked in and its open period, kept the same on every screen. */
export function CompanyProvider({ userId, children }: { userId: string; children: ReactNode }) {
  const { api } = useSession()
  const key = `ledg.company.${userId}`
  const [companies, setCompanies] = useState<Company[]>()
  const [failed, setFailed] = useState(false)
  const [chosen, setChosen] = useState(() => localStorage.getItem(key))
  const [period, setPeriod] = useState<{ of: string; period?: Period }>()
  const company = companies?.find((c) => c.id === chosen) ?? companies?.[0]

  useEffect(() => {
    api.GET('/api/entities').then(({ data }) => (data ? setCompanies(data) : setFailed(true)), () => setFailed(true))
  }, [api])

  useEffect(() => {
    if (!company) return
    let stale = false
    api.GET('/api/entities/{entityId}/periods', { params: { path: { entityId: company.id } } }).then(
      ({ data }) => { if (!stale) data ? setPeriod({ of: company.id, period: openPeriod(data, today()) }) : setFailed(true) },
      () => !stale && setFailed(true))
    return () => { stale = true }
  }, [api, company])

  const choose = (id: string) => {
    localStorage.setItem(key, id)
    setChosen(id)
  }
  const current = company && period?.of === company.id ? period : undefined
  const state = failed ? 'failed' : companies && (!company || current) ? 'ready' : 'loading'
  return <Context value={{ state, companies: companies ?? [], company, period: current?.period, choose }}>{children}</Context>
}
