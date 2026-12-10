import type { SupabaseClient } from '@supabase/supabase-js'
import createClient from 'openapi-fetch'
import type { paths } from './schema'

export type Api = ReturnType<typeof createApi>

export function createApi(supabase: SupabaseClient) {
  const api = createClient<paths>({ baseUrl: window.location.origin })
  api.use({
    async onRequest({ request }) {
      const token = (await supabase.auth.getSession()).data.session?.access_token
      if (token) request.headers.set('Authorization', `Bearer ${token}`)
      return request
    },
  })
  return api
}
