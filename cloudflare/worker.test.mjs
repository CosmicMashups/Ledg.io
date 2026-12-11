// node cloudflare/worker.test.mjs
import assert from 'node:assert/strict'
import worker from './worker.js'

const env = {
  API_ORIGIN: 'https://api.example', SUPABASE_URL: 'https://x.supabase.co',
  ASSETS: { fetch: async () => new Response('<html>', { headers: { 'Content-Type': 'text/html' } }) },
}
const sent = []
globalThis.fetch = async (request) => (sent.push(request), new Response('api'))

for (const path of ['/api/me?a=1', '/config.json', '/health/ready']) {
  await worker.fetch(new Request('https://web.example' + path, { headers: { Authorization: 'Bearer t' } }), env)
  assert.equal(sent.at(-1).url, 'https://api.example' + path)
  assert.equal(sent.at(-1).headers.get('Authorization'), 'Bearer t')
}
const page = await worker.fetch(new Request('https://web.example/apiary'), env)
assert.equal(sent.length, 3)
assert.match(page.headers.get('Content-Security-Policy'), /connect-src 'self' https:\/\/x\.supabase\.co;/)
assert.equal(page.headers.get('Cache-Control'), 'no-cache')
console.log('worker ok')
