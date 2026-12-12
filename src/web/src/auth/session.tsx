import type { SupabaseClient } from '@supabase/supabase-js'
import { createContext, type ReactNode, use, useCallback, useEffect, useState } from 'react'
import type { Api } from '@/api/client'
import { type Me, nextStep } from '@/lib/access'

export type Session =
  | { at: 'loading'; stage: number }
  | { at: 'signedOut' }
  | { at: 'unreachable' }
  | { at: 'noAccess'; userId: string }
  | { at: 'code'; factorId: string }
  | { at: 'setup' }
  | { at: 'ready'; me: Me; email: string }

type Value = { session: Session; supabase: SupabaseClient; api: Api; refresh: () => Promise<void>; signOut: () => Promise<void> }
const Context = createContext<Value | null>(null)
export const useSession = () => use(Context)!

/** `reached` hears each stage of loading as it starts; the numbers are the loading screen's steps. */
async function read(supabase: SupabaseClient, api: Api, reached: (stage: number) => void): Promise<Session> {
  const user = (await supabase.auth.getSession()).data.session?.user
  if (!user) return { at: 'signedOut' }
  reached(2)
  const { data: me, response } = await api.GET('/api/me')
  if (response.status === 401) {
    await supabase.auth.signOut({ scope: 'local' })
    return { at: 'signedOut' }
  }
  if (response.status === 403) return { at: 'noAccess', userId: user.id }
  if (!me) return { at: 'unreachable' }
  reached(3)
  const level = await supabase.auth.mfa.getAuthenticatorAssuranceLevel()
  const factors = await supabase.auth.mfa.listFactors()
  if (level.error || factors.error) return { at: 'unreachable' }
  const factor = factors.data.totp[0]   // verified ones only
  const step = nextStep(me, level.data.currentLevel === 'aal2' ? 'aal2' : 'aal1', !!factor)
  if (step === 'code') return { at: 'code', factorId: factor.id }
  if (step === 'setup') return { at: 'setup' }
  return { at: 'ready', me, email: user.email ?? '' }
}

export function SessionProvider({ supabase, api, children }: { supabase: SupabaseClient; api: Api; children: ReactNode }) {
  const [session, setSession] = useState<Session>({ at: 'loading', stage: 1 })
  const refresh = useCallback(async () => {
    // only the first load shows its stages; reading again later must not bring the loading screen back
    const reached = (stage: number) => setSession((s) => (s.at === 'loading' ? { at: 'loading', stage } : s))
    setSession(await read(supabase, api, reached).catch((): Session => ({ at: 'unreachable' })))
  }, [supabase, api])
  const signOut = useCallback(async () => {
    await supabase.auth.signOut({ scope: 'local' })
    setSession({ at: 'signedOut' })
  }, [supabase])

  useEffect(() => {
    void refresh()
    // signed out in another tab, or the session could not be renewed
    // or another login took the browser over: tabs share one token, so read again who this is
    let who: string | undefined
    const { data } = supabase.auth.onAuthStateChange((event, auth) => {
      const now = auth?.user.id
      // not from inside the callback: supabase-js holds its lock while calling it
      if (who && now && now !== who) setTimeout(refresh)
      who = now
      if (event === 'SIGNED_OUT') setSession({ at: 'signedOut' })
    })
    return () => data.subscription.unsubscribe()
  }, [supabase, refresh])

  return <Context value={{ session, supabase, api, refresh, signOut }}>{children}</Context>
}
