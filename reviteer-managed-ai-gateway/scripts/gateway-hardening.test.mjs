import assert from 'node:assert/strict'
import test from 'node:test'
import app from '../src/index.ts'
import { kvRateLimitStorage } from '../src/auth.ts'
import { openRequestPool } from '../src/db.ts'
import { deviceProofAccepted, issueDeviceKey, parseDeviceProof, signDeviceProof } from '../src/device.ts'
import { isPlausibleBearer } from '../src/guards.ts'
import { decodePage } from '../src/ocr.ts'
import { providerPayload } from '../src/provider.ts'

// Unreachable database: any test that opens a connection would fail, which proves the rejection is pre-DB.
const env = {
  DATABASE_URL: 'postgres://nobody:nobody@127.0.0.1:1/none',
  BETTER_AUTH_URL: 'https://gateway.example.com',
  BETTER_AUTH_SECRET: 'x'.repeat(40),
  MANAGED_AI_RATE: '{"version":"v1","model":"deepseek-chat","input":1000000,"output":2000000,"ocr":225}',
  MANAGED_AI_JOB_CAP: '50000',
  MANAGED_AI_GLOBAL_CAP: '100000',
}
const device = 'a'.repeat(64)
const post = (path, headers = {}, e = env) => app.request(path, { method: 'POST', headers, body: '{}' }, e)

test('per-IP rate limiter rejects before auth or database work', async () => {
  const keys = []
  const limited = { limit: async ({ key }) => { keys.push(key); return { success: false } } }
  const response = await post('/v1/ai/status', { 'CF-Connecting-IP': '203.0.113.9' }, { ...env, API_RATE_LIMITER: limited })
  assert.equal(response.status, 429)
  assert.equal((await response.json()).reason, 'rate_limited')
  assert.deepEqual(keys, ['ai:203.0.113.9'])
  const auth = await post('/api/auth/sign-in/email', {}, { ...env, AUTH_RATE_LIMITER: limited })
  assert.equal(auth.status, 429)
})

test('a malformed bearer token is refused without opening a database connection', async () => {
  for (const authorization of [undefined, 'Bearer short', 'Bearer ' + 'a'.repeat(40), 'Basic abc.def']) {
    const headers = { 'X-Reviteer-Device-Hash': device, ...(authorization ? { Authorization: authorization } : {}) }
    const response = await post('/v1/ai/status', headers)
    assert.equal(response.status, 401, String(authorization))
  }
  assert.equal(isPlausibleBearer('Bearer abcdefghijklmnop.qrstuv%3D'), true)
})

test('requests share one pooled connection', () => {
  assert.equal(openRequestPool(env.DATABASE_URL).options.max, 1)
})

test('auth rate-limit counters block after the rule maximum and reset after the window', async () => {
  const store = new Map()
  const kv = { get: async (k) => store.get(k) ?? null, put: async (k, v) => void store.set(k, v), delete: async (k) => void store.delete(k) }
  let now = 1_000_000
  const storage = kvRateLimitStorage(kv, () => now)
  const rule = { window: 60, max: 5 }
  for (let attempt = 0; attempt < 5; attempt++) assert.equal((await storage.consume('1.2.3.4/sign-in/email', rule)).allowed, true)
  const blocked = await storage.consume('1.2.3.4/sign-in/email', rule)
  assert.equal(blocked.allowed, false)
  assert.ok(blocked.retryAfter > 0)
  now += 61_000
  assert.equal((await storage.consume('1.2.3.4/sign-in/email', rule)).allowed, true)
})

const png = (bytes) => Buffer.concat([Buffer.from([137, 80, 78, 71, 13, 10, 26, 10]), bytes]).toString('base64')

test('OCR validates size and signature from the string before decoding', () => {
  const valid = decodePage({ cloudConsent: true, pageImage: png(Buffer.alloc(64, 1)) })
  assert.equal(valid.length, 72)
  assert.throws(() => decodePage({ cloudConsent: true, pageImage: png(Buffer.alloc(4_194_305 - 8)) }), /invalid_ocr_image/)
  assert.throws(() => decodePage({ cloudConsent: true, pageImage: 'A'.repeat(5_600_000) }), /invalid_ocr_request/)
  assert.throws(() => decodePage({ cloudConsent: true, pageImage: Buffer.alloc(64, 7).toString('base64') }), /invalid_ocr_image/)
  assert.throws(() => decodePage({ cloudConsent: false, pageImage: png(Buffer.alloc(64)) }), /invalid_ocr_request/)
})

test('chat payload validation rejects malformed roles, content and tools', () => {
  const ok = [
    { role: 'system', content: 'be brief' },
    { role: 'user', content: 'hi' },
    { role: 'assistant', content: null, tool_calls: [{ id: 'c1', type: 'function', function: { name: 'probe', arguments: '{}' } }] },
    { role: 'tool', tool_call_id: 'c1', content: 'result', extra: 'dropped' },
  ]
  const payload = providerPayload({ model: 'm', messages: ok }, 'm', 10)
  assert.equal('extra' in payload.messages[3], false)
  const bad = (messages, tools) => assert.throws(() => providerPayload({ model: 'm', messages, tools }, 'm', 10), /invalid_chat_request/)
  bad([{ role: 'admin', content: 'x' }])
  bad([{ role: 'user', content: { nested: true } }])
  bad([{ role: 'user', content: null }])
  bad([{ role: 'tool', content: 'x' }])
  bad([{ role: 'user', content: 'x', tool_calls: [] }])
  bad(['text'])
  bad(Array.from({ length: 300 }, () => ({ role: 'user', content: 'x' })))
  bad([{ role: 'user', content: 'x' }], [{ type: 'function', function: { name: 'bad name!' } }])
  bad([{ role: 'user', content: 'x' }], [{ type: 'function', function: { name: 'big', description: 'd'.repeat(70_000) } }])
})

test('device proof is required once enrolled and bound to hash and operation', () => {
  const key = issueDeviceKey()
  const now = new Date()
  const ts = Math.floor(now.getTime() / 1000)
  const proof = (operation, hash = device) => parseDeviceProof(signDeviceProof(key, device, 'quote', ts), hash, operation)
  assert.equal(deviceProofAccepted(key, proof('quote'), false, now), true)
  assert.equal(deviceProofAccepted(key, proof('reserve'), false, now), false)
  assert.equal(deviceProofAccepted(key, proof('quote', 'b'.repeat(64)), false, now), false)
  assert.equal(deviceProofAccepted(key, undefined, false, now), false)
  assert.equal(deviceProofAccepted(issueDeviceKey(), proof('quote'), false, now), false)
  assert.equal(deviceProofAccepted(key, proof('quote'), false, new Date(now.getTime() + 600_000)), false)
  assert.equal(deviceProofAccepted(null, undefined, false, now), true)
  assert.equal(deviceProofAccepted(null, undefined, true, now), false)
})
