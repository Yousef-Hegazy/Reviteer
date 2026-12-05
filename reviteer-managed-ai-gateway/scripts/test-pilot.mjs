import assert from 'node:assert/strict'
import { randomUUID } from 'node:crypto'
import { Client } from 'pg'
import { createGatewayAuthClient } from '../src/auth-client.ts'

const baseURL = process.env.BETTER_AUTH_URL ?? 'http://127.0.0.1:8787'
const databaseURL = process.env.DATABASE_URL
if (new URL(baseURL).hostname !== '127.0.0.1' || !databaseURL
  || new URL(databaseURL).hostname !== '127.0.0.1') throw new Error('Use the isolated loopback Worker and database')
if (process.env.MANAGED_AI_LIVE_ENABLED !== '1' || !process.env.DEEPSEEK_API_KEY) {
  throw new Error('Set live inference and the provider key in ignored .dev.vars to run the paid smoke')
}

const nonce = randomUUID()
const device = 'd'.repeat(64)
let token
const auth = createGatewayAuthClient(baseURL, async (input, init) => {
  const headers = new Headers(init?.headers)
  headers.set('Origin', baseURL)
  const response = await fetch(input, { ...init, headers })
  token = response.headers.get('set-auth-token') ?? token
  return response
})
const account = await auth.signUp.email({
  name: 'Local managed AI smoke', email: `${nonce}@example.com`, password: randomUUID(),
})
assert.ok(account.data?.user.id, JSON.stringify(account.error))
assert.ok(token)
const accountId = account.data.user.id
const db = new Client({ connectionString: databaseURL })
await db.connect()
const request = (route, body) => fetch(`${baseURL}/v1/ai/${route}`, {
  method: 'POST',
  headers: {
    Authorization: `Bearer ${token}`,
    'Content-Type': 'application/json',
    'X-Reviteer-Device-Hash': device,
  },
  body: JSON.stringify(body),
})

try {
  await db.query('insert into managed_entitlements values ($1, $2, true, 1)', [accountId, device])
  const statusResponse = await request('status', {})
  assert.equal(statusResponse.status, 200)
  const status = await statusResponse.json()
  assert.equal(status.entitled, true)
  assert.equal(status.remainingJobs, 1)

  const jobId = `live-${nonce}`
  const job = {
    jobId, policy: 'managed-job-v1', maxInputTokens: 128_000,
    maxOutputTokens: 1_024, maxAttempts: 2,
  }
  const jobQuoteResponse = await request('quote', job)
  assert.equal(jobQuoteResponse.status, 200, await jobQuoteResponse.clone().text())
  const jobQuote = await jobQuoteResponse.json()
  assert.equal(jobQuote.estimatedMicroUsd, 50_000)
  assert.ok(jobQuote.rateVersion)
  assert.ok(jobQuote.estimatedMicroUsd <= 50_000)

  const reserveResponse = await request('reserve', { ...job, rateVersion: jobQuote.rateVersion })
  assert.equal(reserveResponse.status, 200, await reserveResponse.clone().text())
  const reservation = await reserveResponse.json()
  assert.equal(reservation.estimatedMicroUsd, jobQuote.estimatedMicroUsd)
  assert.equal(reservation.rateVersion, jobQuote.rateVersion)

  const oversized = await request('quote', {
    jobId, attemptId: 'free-over-cap-check', rateVersion: jobQuote.rateVersion,
    model: jobQuote.model, maxOutputTokens: 16_384,
    messages: [{ role: 'user', content: 'x'.repeat(100_000) }],
  })
  assert.equal(oversized.status, 402)
  assert.equal((await oversized.json()).reason, 'attempt_budget_exceeded')

  const tool = {
    type: 'function',
    function: {
      name: 'read_only_probe', description: 'Return the synthetic read-only test result.',
      parameters: { type: 'object', properties: {}, required: [] },
    },
  }
  const firstDispatch = {
    jobId, attemptId: 'live-attempt-1', rateVersion: jobQuote.rateVersion,
    model: jobQuote.model, maxOutputTokens: 64, toolChoice: 'required',
    messages: [{ role: 'user', content: 'Call the read_only_probe tool once, then wait for its result.' }],
    tools: [tool],
  }
  const firstQuoteResponse = await request('quote', firstDispatch)
  assert.equal(firstQuoteResponse.status, 200, await firstQuoteResponse.clone().text())
  const firstQuote = await firstQuoteResponse.json()
  assert.ok(firstQuote.estimatedMicroUsd > 0 && firstQuote.estimatedMicroUsd <= 50_000)

  const firstResponse = await request('chat', firstDispatch)
  assert.equal(firstResponse.status, 200, await firstResponse.clone().text())
  const first = await firstResponse.json()
  assert.ok(first.model)
  assert.equal(first.configuredModel, jobQuote.model)
  assert.equal(first.rateVersion, jobQuote.rateVersion)
  assert.equal(first.settlement.status, 'settled')
  assert.ok(first.toolCalls?.length === 1)
  assert.ok(first.settlement.microUsd <= firstQuote.estimatedMicroUsd)

  const call = first.toolCalls[0]
  const secondDispatch = {
    jobId, attemptId: 'live-attempt-2', rateVersion: jobQuote.rateVersion,
    model: jobQuote.model, maxOutputTokens: 64, tools: [tool],
    messages: [
      firstDispatch.messages[0],
      { role: 'assistant', content: null, tool_calls: [call] },
      { role: 'tool', tool_call_id: call.id, content: 'Synthetic result: managed policy checks passed.' },
    ],
  }
  const secondQuoteResponse = await request('quote', secondDispatch)
  assert.equal(secondQuoteResponse.status, 200, await secondQuoteResponse.clone().text())
  const secondQuote = await secondQuoteResponse.json()
  assert.ok(secondQuote.estimatedMicroUsd > 0 && secondQuote.estimatedMicroUsd <= 50_000)

  const secondResponse = await request('chat', secondDispatch)
  assert.equal(secondResponse.status, 200, await secondResponse.clone().text())
  const second = await secondResponse.json()
  assert.ok(second.model)
  assert.equal(second.configuredModel, jobQuote.model)
  assert.equal(second.rateVersion, jobQuote.rateVersion)
  assert.equal(second.settlement.status, 'settled')
  assert.ok(second.settlement.microUsd <= secondQuote.estimatedMicroUsd)
  assert.ok(Number.isSafeInteger(first.usage.promptTokens) && first.usage.promptTokens > 0)
  assert.ok(Number.isSafeInteger(second.usage.promptTokens) && second.usage.promptTokens > 0)

  const duplicate = await request('chat', firstDispatch)
  assert.equal(duplicate.status, 409)
  assert.equal((await duplicate.json()).reason, 'attempt_already_claimed')
  assert.equal((await request('close', { jobId })).status, 204)

  const ledger = await db.query(
    'select ceiling, spent from managed_attempts where "accountId" = $1 and "jobId" = $2 order by "attemptId"',
    [accountId, jobId],
  )
  assert.equal(ledger.rowCount, 2)
  assert.equal(ledger.rows[0].spent, first.settlement.microUsd)
  assert.equal(ledger.rows[1].spent, second.settlement.microUsd)
  assert.ok(ledger.rows.every((attempt) => attempt.spent <= attempt.ceiling && attempt.ceiling <= 50_000))

  console.log(JSON.stringify({
    result: 'PASS', check: 'local-live-managed-ai', models: [first.model, second.model],
    promptTokens: first.usage.promptTokens + second.usage.promptTokens,
    completionTokens: first.usage.completionTokens + second.usage.completionTokens,
    settlementMicroUsd: first.settlement.microUsd + second.settlement.microUsd,
  }))
} finally {
  await db.query('delete from managed_attempts where "accountId" = $1', [accountId])
  await db.query('delete from managed_jobs where "accountId" = $1', [accountId])
  await db.query('delete from managed_entitlements where "accountId" = $1', [accountId])
  await db.query('delete from "user" where id = $1', [accountId])
  await db.end()
}
