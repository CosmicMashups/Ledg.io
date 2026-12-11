// The web client on Cloudflare. Files are served from the build; the API calls go to Render, so the browser sees one
// origin and the API needs no CORS. API_ORIGIN and SUPABASE_URL are set when deploying (release.yml).
export default {
  async fetch(request, env) {
    const url = new URL(request.url)
    if (url.pathname === '/config.json' || /^\/(api|health)(\/|$)/.test(url.pathname))
      return fetch(new Request(env.API_ORIGIN + url.pathname + url.search, request), { redirect: 'manual' })

    const file = await env.ASSETS.fetch(request)
    const response = new Response(file.body, file)
    // the same headers the API sends when it serves these files itself (WebApp.cs)
    response.headers.set('Content-Security-Policy', `default-src 'self'; connect-src 'self' ${env.SUPABASE_URL}; img-src 'self' data:; font-src 'self' data:; style-src 'self' 'unsafe-inline'; object-src 'none'; base-uri 'self'; frame-ancestors 'none'`)
    response.headers.set('X-Content-Type-Options', 'nosniff')
    if (response.headers.get('Content-Type')?.startsWith('text/html')) response.headers.set('Cache-Control', 'no-cache')
    return response
  },
}
