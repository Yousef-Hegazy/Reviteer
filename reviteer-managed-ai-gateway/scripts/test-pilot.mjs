import assert from 'node:assert/strict'
import { randomUUID } from 'node:crypto'
import { Client } from 'pg'
import { createGatewayAuthClient } from '../src/auth-client.ts'

const baseURL = process.env.BETTER_AUTH_URL ?? 'http://127.0.0.1:8787'
const databaseURL = process.env.DATABASE_URL
if (new URL(baseURL).hostname !== '127.0.0.1' || !databaseURL
  || new URL(databaseURL).hostname !== '127.0.0.1') throw new Error('Use the loopback dev environment')

const nonce = randomUUID()
const device = 'a'.repeat(64)
let token
const auth = createGatewayAuthClient(baseURL, async (input, init) => {
  const headers = new Headers(init?.headers)
  headers.set("Origin", baseURL)
  const response = await fetch(input, { ...init, headers })
  token = response.headers.get('set-auth-token') ?? token
  return response
})
const account = await auth.signUp.email({
  name: 'Gateway integration test', email: `${nonce}@example.com`, password: randomUUID(),
})
assert.ok(account.data?.user.id, JSON.stringify(account.error))
assert.ok(token)
const accountId = account.data.user.id
const db = new Client({ connectionString: databaseURL })
await db.connect()
const request = async (route, body) => fetch(`${baseURL}/v1/ai/${route}`, {
  method: 'POST',
  headers: {
    Authorization: `Bearer ${token}`,
    'Content-Type': 'application/json',
    'X-Reviteer-Device-Hash': device,
  },
  body: JSON.stringify(body),
})
const budget = (jobId) => ({ jobId, maxInputTokens: 256, maxOutputTokens: 10, maxAttempts: 2 })
const completion = (jobId) => ({
  jobId, attemptId: '1', model: 'deepseek-chat', maxOutputTokens: 10, messages: [{ role: 'user', content: 'ping' }],
})
try {
  await db.query('insert into managed_entitlements values ($1, $2, true, 1)', [accountId, device])
  const statusResponse = await request('status', {})
  assert.equal(statusResponse.status, 200)
  const statusBody = await statusResponse.json()
  assert.equal(statusBody.entitled, true)
  assert.equal(statusBody.remainingJobs, 1)
  const contenders = ['one', 'two']
  const decisions = await Promise.all(contenders.map((jobId) => request('reserve', budget(jobId))))
  assert.deepEqual(decisions.map((response) => response.status).sort(), [200, 402])
  const winner = contenders[decisions.findIndex((response) => response.ok)]
  const denied = contenders.find((jobId) => jobId !== winner)
  assert.equal((await request('chat', completion(denied))).status, 409)
  assert.equal((await request('reserve', budget(winner))).status, 200)
  assert.equal((await request('close', { jobId: winner })).status, 204)

  assert.equal((await request('reserve', budget('expired'))).status, 200)
  await db.query(`update managed_jobs set "expiresAt" = now() - interval '1 second' where "accountId" = $1 and "jobId" = 'expired'`, [accountId])
  assert.equal((await request('chat', completion('expired'))).status, 409)
  assert.equal((await request('reserve', budget('dispatch'))).status, 200)
  const result = await request('chat', completion('dispatch'))
  assert.equal(result.status, 200, await result.clone().text())
  assert.equal((await result.json()).usage.completionTokens, 1)
  assert.equal((await request('chat', completion('dispatch'))).status, 409)
  assert.equal((await request('close', { jobId: 'dispatch' })).status, 204)
  assert.equal((await request('reserve', budget('same-month'))).status, 402)
  const attempts = await db.query('select "jobId", ceiling, spent from managed_attempts where "accountId" = $1', [accountId])
  assert.equal(attempts.rowCount, 1)
  assert.equal(attempts.rows[0].jobId, 'dispatch')
  assert.ok(attempts.rows[0].spent < attempts.rows[0].ceiling)
  await db.query(`update managed_jobs set month = '2000-01' where "accountId" = $1`, [accountId])
  assert.equal((await request('reserve', budget('new-month'))).status, 200)
  await db.query('update managed_entitlements set "monthlyJobs" = 10 where "accountId" = $1', [accountId])
  const overJob = await request('reserve', { ...budget('over-job'), maxInputTokens: 128_000 })
  assert.equal((await overJob.json()).reason, 'job_budget_exceeded')
  const highBudget = (jobId) => ({ ...budget(jobId), maxInputTokens: 24_000 })
  assert.equal((await request('reserve', highBudget('global-first'))).status, 200)
  assert.equal((await request('reserve', highBudget('global-second'))).status, 200)
  const overGlobal = await request('reserve', highBudget('over-global'))
  assert.equal((await overGlobal.json()).reason, 'global_budget_exceeded')
  await db.query(`update managed_jobs set month = '2000-01' where "accountId" = $1`, [accountId])
  const pageImage = 'iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+h9tcAAAAASUVORK5CYII='
  const ocr = { jobId: 'ocr-review', attemptId: 'page-1', pageCount: 2, pageImage, cloudConsent: true }
  assert.equal((await request('ocr', { ...ocr, cloudConsent: false })).status, 400)
  const pageOne = await request('ocr', ocr)
  assert.equal(pageOne.status, 200, await pageOne.clone().text())
  const firstOcr = await pageOne.json()
  assert.equal(firstOcr.text, 'Local mock OCR result')
  assert.equal((await request('ocr', ocr)).status, 409)
  const pageTwo = await request('ocr', { ...ocr, attemptId: 'page-2' })
  assert.equal(pageTwo.status, 200)
  assert.equal((await pageTwo.json()).remainingJobs, firstOcr.remainingJobs)
  assert.equal((await request('ocr', { ...ocr, attemptId: 'page-3' })).status, 402)
  assert.equal((await request('close', { jobId: ocr.jobId })).status, 204)
  console.log('Passed managed AI and OCR consent, replay, settlement, caps, and allowance checks.')
} finally {
  await db.query('delete from managed_attempts where "accountId" = $1', [accountId])
  await db.query('delete from managed_jobs where "accountId" = $1', [accountId])
  await db.query('delete from managed_entitlements where "accountId" = $1', [accountId])
  await db.query('delete from "user" where id = $1', [accountId])
  await db.end()
}
