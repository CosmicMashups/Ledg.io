import type { SupabaseClient } from '@supabase/supabase-js'
import createClient from 'openapi-fetch'
import type { paths } from './schema'

export type Api = ReturnType<typeof createApi>

/** Asks the person for a fresh authenticator code. True once the session is renewed. */
let ask: ((action: string) => Promise<boolean>) | undefined
let asking: Promise<boolean> | undefined
export const onCodeNeeded = (handler: typeof ask) => { ask = handler }

const actions: [RegExp, string][] = [
  [/\/post$/, 'post this journal'], [/\/reverse$/, 'reverse this journal'], [/\/correct$/, 'correct this journal'],
  [/\/close$/, 'close the period'], [/\/reopen$/, 'reopen the period'],
]
const actionOf = (path: string) => actions.find(([url]) => url.test(path))?.[1] ?? 'continue'

export function createApi(supabase: SupabaseClient) {
  const send = async (request: Request): Promise<Response> => {
    const again = request.clone()
    const response = await fetch(request)
    if (response.status !== 403 || !ask) return response
    const problem = await response.clone().json().catch(() => null)
    if (problem?.title !== 'mfa_required') return response
    asking ??= ask(actionOf(new URL(request.url).pathname)).finally(() => { asking = undefined })   // several requests, one question
    if (!(await asking)) return response
    again.headers.set('Authorization', `Bearer ${(await supabase.auth.getSession()).data.session?.access_token}`)
    return fetch(again)
  }
  const api = createClient<paths>({ baseUrl: window.location.origin, fetch: send })
  api.use({
    async onRequest({ request }) {
      const token = (await supabase.auth.getSession()).data.session?.access_token
      if (token) request.headers.set('Authorization', `Bearer ${token}`)
      return request
    },
  })
  return api
}
