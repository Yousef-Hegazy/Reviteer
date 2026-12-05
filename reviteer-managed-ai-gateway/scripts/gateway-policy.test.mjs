import assert from 'node:assert/strict'
import test from 'node:test'
import { randomUUID } from 'node:crypto'
import { Client } from 'pg'
import app from '../src/index.ts'
import { createGatewayAuthClient } from '../src/auth-client.ts'

const baseURL = process.env.BETTER_AUTH_URL ?? 'http://127.0.0.1:8787'
const env = {
  DATABASE_URL: process.env.DATABASE_URL,
  BETTER_AUTH_URL: baseURL,
  BETTER_AUTH_SECRET: process.env.BETTER_AUTH_SECRET,
  MANAGED_AI_RATE: process.env.MANAGED_AI_RATE,
  MANAGED_AI_JOB_CAP: process.env.MANAGED_AI_JOB_CAP,
  MANAGED_AI_GLOBAL_CAP: process.env.MANAGED_AI_GLOBAL_CAP,
  MANAGED_AI_LIVE_ENABLED: '1',
  DEEPSEEK_API_KEY: 'test-only-key',
  MANAGED_AI_SUPER_ADMIN_EMAILS: '',
  MANAGED_AI_ENVIRONMENT: 'development',
  MANAGED_AI_ALLOW_LEDGER_BYPASS: '0',
}

test('guided quote admits the supported job cap and reserve uses the same rate revision', async () => {
  assert.ok(env.DATABASE_URL, 'DATABASE_URL must point to isolated local Postgres')

  const nonce = randomUUID()
  const device = 'b'.repeat(64)
  let token
  const auth = createGatewayAuthClient(baseURL, async (input, init) => {
    const headers = new Headers(init?.headers)
    headers.set('Origin', baseURL)
    const response = await app.request(new Request(new URL(input, baseURL), { ...init, headers }), undefined, env)
    token = response.headers.get('set-auth-token') ?? token
    return response
  })
  const account = await auth.signUp.email({
    name: 'Phase A policy test', email: `${nonce}@example.com`, password: randomUUID(),
  })
  assert.ok(account.data?.user.id, JSON.stringify(account.error))
  assert.ok(token)

  const accountId = account.data.user.id
  const db = new Client({ connectionString: env.DATABASE_URL })
  await db.connect()
  const request = async (operation, body, requestDevice = device) => app.request(`http://127.0.0.1:8787/v1/ai/${operation}`, {
    method: 'POST',
    headers: {
      Authorization: `Bearer ${token}`,
      'Content-Type': 'application/json',
      'X-Reviteer-Device-Hash': requestDevice,
    },
    body: JSON.stringify(body),
  }, env)

  const jobId = `guided-${nonce}`
  const policy = {
    jobId,
    policy: 'managed-job-v1',
    maxInputTokens: 128_000,
    maxOutputTokens: 16_384,
    maxAttempts: 24,
  }

  try {
    await db.query('insert into managed_entitlements values ($1, $2, true, 10)', [accountId, device])
    const configuredRate = env.MANAGED_AI_RATE
    try {
      env.MANAGED_AI_RATE = 'invalid-rate-policy'
      const statusWithoutRate = await request('status', {})
      assert.equal(statusWithoutRate.status, 200)
      assert.equal((await statusWithoutRate.json()).entitled, true)
    } finally {
      env.MANAGED_AI_RATE = configuredRate
    }

    const wrongDevice = 'e'.repeat(64)
    const wrongStatus = await request('status', {}, wrongDevice)
    assert.equal(wrongStatus.status, 200)
    assert.equal((await wrongStatus.json()).entitled, false)
    const wrongQuote = await request('quote', policy, wrongDevice)
    assert.equal(wrongQuote.status, 403)
    assert.equal((await wrongQuote.json()).reason, 'entitlement_required')

    const quoteResponse = await request('quote', policy)
    assert.equal(quoteResponse.status, 200, await quoteResponse.clone().text())
    const quote = await quoteResponse.json()
    assert.equal(quote.estimatedMicroUsd, 50_000)
    assert.equal(typeof quote.rateVersion, 'string')
    assert.equal((await (await request('status', {})).json()).remainingJobs, 10)

    const staleReserve = await request('reserve', { ...policy, rateVersion: `${quote.rateVersion}-stale` })
    assert.equal(staleReserve.status, 409)
    assert.equal((await staleReserve.json()).reason, 'rate_revision_changed')
    const unversionedReserve = await request('reserve', policy)
    assert.equal(unversionedReserve.status, 409)
    assert.equal((await unversionedReserve.json()).reason, 'rate_revision_required')

    const reserveResponse = await request('reserve', { ...policy, rateVersion: quote.rateVersion })
    assert.equal(reserveResponse.status, 200, await reserveResponse.clone().text())
    const reserve = await reserveResponse.json()
    assert.equal(reserve.estimatedMicroUsd, quote.estimatedMicroUsd)
    assert.equal(reserve.rateVersion, quote.rateVersion)

    let upstreamCalls = 0
    const originalFetch = globalThis.fetch
    globalThis.fetch = async (input, init) => {
      if (!String(input).startsWith('https://api.deepseek.com/')) return originalFetch(input, init)
      upstreamCalls++
      const requestBody = JSON.parse(init.body)
      assert.equal(requestBody.model, 'deepseek-chat')
      assert.ok(Array.isArray(requestBody.tools))
      assert.ok(requestBody.messages.some((message) => message.role === 'tool'))
      return new Response(JSON.stringify({
        model: 'deepseek-flash',
        choices: [{
          message: { content: null, tool_calls: [{ id: 'call-1', type: 'function', function: { name: 'read_only_probe', arguments: '{}' } }] },
          finish_reason: 'tool_calls',
        }],
        usage: { prompt_tokens: 120, completion_tokens: 24, prompt_cache_hit_tokens: 12 },
      }), { status: 200, headers: { 'Content-Type': 'application/json' } })
    }

    try {
      const messages = [
        { role: 'user', content: 'Use the read-only probe, then summarize.' },
        { role: 'assistant', content: null, tool_calls: [{ id: 'call-1', type: 'function', function: { name: 'read_only_probe', arguments: '{}' } }] },
        { role: 'tool', tool_call_id: 'call-1', content: 'synthetic result' },
      ]
      const tools = [{ type: 'function', function: { name: 'read_only_probe', description: 'Read-only test.', parameters: { type: 'object', properties: {} } } }]
      const deniedQuote = await request('quote', {
        jobId, attemptId: 'over-policy', rateVersion: quote.rateVersion, model: 'deepseek-chat',
        maxOutputTokens: 16_384, messages: [{ role: 'user', content: 'x'.repeat(100_000) }], tools: [],
      })
      assert.equal(deniedQuote.status, 402)
      assert.equal((await deniedQuote.json()).reason, 'attempt_budget_exceeded')
      assert.equal(upstreamCalls, 0)

      const dispatch = {
        jobId, attemptId: 'tool-turn-1', rateVersion: quote.rateVersion, model: 'deepseek-chat',
        maxOutputTokens: 128, messages, tools,
      }
      const dispatchQuoteResponse = await request('quote', dispatch)
      assert.equal(dispatchQuoteResponse.status, 200, await dispatchQuoteResponse.clone().text())
      const dispatchQuote = await dispatchQuoteResponse.json()
      assert.ok(dispatchQuote.estimatedMicroUsd > 0)

      const chatResponse = await request('chat', {
        jobId, attemptId: 'tool-turn-1', rateVersion: quote.rateVersion,
        model: 'deepseek-chat', maxOutputTokens: 128, messages, tools,
      })
      assert.equal(chatResponse.status, 200, await chatResponse.clone().text())
      const chat = await chatResponse.json()
      assert.equal(chat.model, 'deepseek-flash')
      assert.equal(chat.configuredModel, 'deepseek-chat')
      assert.equal(chat.rateVersion, quote.rateVersion)
      assert.equal(chat.settlement.status, 'settled')
      assert.equal(upstreamCalls, 1)

      const duplicate = await request('chat', {
        jobId, attemptId: 'tool-turn-1', rateVersion: quote.rateVersion,
        model: 'deepseek-chat', maxOutputTokens: 128, messages, tools,
      })
      assert.equal(duplicate.status, 409)
      assert.equal((await duplicate.json()).reason, 'attempt_already_claimed')
      assert.equal(upstreamCalls, 1)
    } finally {
      globalThis.fetch = originalFetch
    }

    const close = { jobId }
    assert.equal((await request('close', close)).status, 204)
    assert.equal((await request('close', close)).status, 204)

    const recoveryJobId = `recovery-${nonce}`
    const recoveryPolicy = { ...policy, jobId: recoveryJobId }
    const recoveryQuote = await request('quote', recoveryPolicy)
    assert.equal(recoveryQuote.status, 200)
    const recoveryRate = (await recoveryQuote.json()).rateVersion
    const recoveryBudget = { ...recoveryPolicy, rateVersion: recoveryRate }
    assert.equal((await request('reserve', recoveryBudget)).status, 200)
    assert.equal((await request('reserve', recoveryBudget)).status, 200)
    const beforeExpiry = (await (await request('status', {})).json()).remainingJobs
    await db.query(`update managed_jobs set "expiresAt" = now() - interval '1 second' where "accountId" = $1 and "jobId" = $2`,
      [accountId, recoveryJobId])
    const resumeQuote = await request('quote', recoveryPolicy)
    assert.equal(resumeQuote.status, 200)
    assert.equal((await resumeQuote.json()).rateVersion, recoveryRate)
    assert.equal((await request('reserve', recoveryBudget)).status, 200)
    assert.equal((await (await request('status', {})).json()).remainingJobs, beforeExpiry)
    assert.equal((await request('close', { jobId: recoveryJobId })).status, 204)
    assert.equal((await request('close', { jobId: recoveryJobId })).status, 204)

    const failedJobId = `failure-${nonce}`
    const failedPolicy = {
      jobId: failedJobId, maxInputTokens: 128, maxOutputTokens: 32, maxAttempts: 1,
    }
    const failedRate = JSON.parse(env.MANAGED_AI_RATE).version
    const failedReserve = await request('reserve', { ...failedPolicy, rateVersion: failedRate })
    assert.equal(failedReserve.status, 200)
    const failedDispatch = {
      jobId: failedJobId, attemptId: 'ambiguous-attempt', rateVersion: failedRate,
      model: 'deepseek-chat', maxOutputTokens: 32, messages: [{ role: 'user', content: 'short' }],
    }
    assert.equal((await request('quote', failedDispatch)).status, 200)
    let failedUpstreamCalls = 0
    const previousFetch = globalThis.fetch
    globalThis.fetch = async (input, init) => {
      if (!String(input).startsWith('https://api.deepseek.com/')) return previousFetch(input, init)
      failedUpstreamCalls++
      throw new TypeError('simulated provider connection loss')
    }
    try {
      const failedResponse = await request('chat', failedDispatch)
      assert.equal(failedResponse.status, 502)
      assert.equal((await failedResponse.json()).reason, 'provider_usage_unconfirmed')
      const [failedAttempt] = (await db.query(
        'select ceiling, spent from managed_attempts where "accountId" = $1 and "jobId" = $2',
        [accountId, failedJobId],
      )).rows
      assert.ok(failedAttempt)
      assert.equal(failedAttempt.spent, failedAttempt.ceiling)
      const replay = await request('chat', failedDispatch)
      assert.equal(replay.status, 409)
      assert.equal((await replay.json()).reason, 'attempt_already_claimed')
      assert.equal(failedUpstreamCalls, 1)
    } finally {
      globalThis.fetch = previousFetch
    }
    assert.equal((await request('close', { jobId: failedJobId })).status, 204)

    const concurrentJobId = `race-${nonce}`
    const concurrentPolicy = { ...policy, jobId: concurrentJobId }
    const concurrentQuote = await request('quote', concurrentPolicy)
    assert.equal(concurrentQuote.status, 200)
    const concurrentRate = (await concurrentQuote.json()).rateVersion
    assert.equal((await request('reserve', { ...concurrentPolicy, rateVersion: concurrentRate })).status, 200)
    const concurrentDispatch = {
      jobId: concurrentJobId, attemptId: 'close-race-attempt', rateVersion: concurrentRate,
      model: 'deepseek-chat', maxOutputTokens: 32, messages: [{ role: 'user', content: 'short' }],
    }
    let concurrentUpstreamCalls = 0
    const raceFetch = globalThis.fetch
    globalThis.fetch = async (input, init) => {
      if (!String(input).startsWith('https://api.deepseek.com/')) return raceFetch(input, init)
      concurrentUpstreamCalls++
      return new Response(JSON.stringify({
        model: 'deepseek-flash',
        choices: [{ message: { content: 'ok' }, finish_reason: 'stop' }],
        usage: { prompt_tokens: 5, completion_tokens: 1 },
      }), { status: 200, headers: { 'Content-Type': 'application/json' } })
    }
    try {
      const [racedChat, racedClose] = await Promise.all([
        request('chat', concurrentDispatch), request('close', { jobId: concurrentJobId }),
      ])
      assert.ok([200, 409].includes(racedChat.status))
      assert.equal(racedClose.status, 204)
      assert.ok(concurrentUpstreamCalls <= 1)
      if (racedChat.status === 409) assert.equal(concurrentUpstreamCalls, 0)
      if (racedChat.status === 200) assert.equal(concurrentUpstreamCalls, 1)
    } finally {
      globalThis.fetch = raceFetch
    }

  } finally {
    await db.query('delete from managed_attempts where "accountId" = $1', [accountId])
    await db.query('delete from managed_jobs where "accountId" = $1', [accountId])
    await db.query('delete from managed_entitlements where "accountId" = $1', [accountId])
    await db.query('delete from "user" where id = $1', [accountId])
    await db.end()
  }
})

test('global cap admits two max-size reservations and releases closed unused budget', async () => {
  assert.ok(env.DATABASE_URL, 'DATABASE_URL must point to isolated local Postgres')
  const nonce = randomUUID()
  const devices = ['f', '1', '2'].map((character) => character.repeat(64))
  const accounts = []
  const db = new Client({ connectionString: env.DATABASE_URL })
  await db.connect()

  try {
    for (let index = 0; index < 3; index++) {
      let token
      const auth = createGatewayAuthClient(baseURL, async (input, init) => {
        const headers = new Headers(init?.headers)
        headers.set('Origin', baseURL)
        const response = await app.request(new Request(new URL(input, baseURL), { ...init, headers }), undefined, env)
        token = response.headers.get('set-auth-token') ?? token
        return response
      })
      const account = await auth.signUp.email({
        name: 'Phase A global cap test', email: `${nonce}-${index}@example.com`, password: randomUUID(),
      })
      assert.ok(account.data?.user.id, JSON.stringify(account.error))
      assert.ok(token)
      accounts.push({ id: account.data.user.id, token, device: devices[index] })
      await db.query('insert into managed_entitlements values ($1, $2, true, 1)',
        [account.data.user.id, devices[index]])
    }

    const requestAs = (account, operation, body) => app.request(`http://127.0.0.1:8787/v1/ai/${operation}`, {
      method: 'POST',
      headers: {
        Authorization: `Bearer ${account.token}`,
        'Content-Type': 'application/json',
        'X-Reviteer-Device-Hash': account.device,
      },
      body: JSON.stringify(body),
    }, env)
    const budgets = accounts.map((account, index) => ({
      account,
      body: {
        jobId: `global-${nonce}-${index}`, policy: 'managed-job-v1',
        maxInputTokens: 128_000, maxOutputTokens: 1_024, maxAttempts: 1,
      },
    }))

    const quotes = await Promise.all(budgets.map(async ({ account, body }) => {
      const response = await requestAs(account, 'quote', body)
      assert.equal(response.status, 200, await response.clone().text())
      return { account, body, quote: await response.json() }
    }))
    assert.ok(quotes.every(({ quote }) => quote.estimatedMicroUsd === 50_000))

    const firstTwo = await Promise.all(quotes.slice(0, 2).map(async ({ account, body, quote }) => {
      const response = await requestAs(account, 'reserve', { ...body, rateVersion: quote.rateVersion })
      assert.equal(response.status, 200, await response.clone().text())
      return { account, body, result: await response.json() }
    }))
    assert.ok(firstTwo.every(({ result }) => result.estimatedMicroUsd === 50_000))

    const blocked = await requestAs(quotes[2].account, 'reserve', {
      ...quotes[2].body, rateVersion: quotes[2].quote.rateVersion,
    })
    assert.equal(blocked.status, 402)
    assert.equal((await blocked.json()).reason, 'global_budget_exceeded')

    assert.equal((await requestAs(firstTwo[0].account, 'close', { jobId: firstTwo[0].body.jobId })).status, 204)
    const released = await requestAs(quotes[2].account, 'quote', quotes[2].body)
    assert.equal(released.status, 200, await released.clone().text())
    assert.equal((await requestAs(quotes[2].account, 'reserve', {
      ...quotes[2].body, rateVersion: (await released.json()).rateVersion,
    })).status, 200)
    for (const { account, body } of firstTwo.slice(1))
      assert.equal((await requestAs(account, 'close', { jobId: body.jobId })).status, 204)
    assert.equal((await requestAs(quotes[2].account, 'close', { jobId: quotes[2].body.jobId })).status, 204)
  } finally {
    for (const account of accounts) {
      await db.query('delete from managed_attempts where "accountId" = $1', [account.id])
      await db.query('delete from managed_jobs where "accountId" = $1', [account.id])
      await db.query('delete from managed_entitlements where "accountId" = $1', [account.id])
      await db.query('delete from "user" where id = $1', [account.id])
    }
    await db.end()
  }
})

test('a configured super-admin cannot bypass the ledger in production', async () => {
  assert.ok(env.DATABASE_URL, 'DATABASE_URL must point to isolated local Postgres')
  const email = `phase-a-admin-${randomUUID()}@example.com`
  const device = 'c'.repeat(64)
  let token
  const auth = createGatewayAuthClient(baseURL, async (input, init) => {
    const headers = new Headers(init?.headers)
    headers.set('Origin', baseURL)
    const response = await app.request(new Request(new URL(input, baseURL), { ...init, headers }), undefined, env)
    token = response.headers.get('set-auth-token') ?? token
    return response
  })
  const account = await auth.signUp.email({ name: 'Phase A admin guard', email, password: randomUUID() })
  assert.ok(account.data?.user.id, JSON.stringify(account.error))
  assert.ok(token)

  const accountId = account.data.user.id
  const db = new Client({ connectionString: env.DATABASE_URL })
  await db.connect()
  env.MANAGED_AI_SUPER_ADMIN_EMAILS = email
  env.MANAGED_AI_ENVIRONMENT = 'production'
  env.MANAGED_AI_ALLOW_LEDGER_BYPASS = '1'
  try {
    const response = await app.request('http://127.0.0.1:8787/v1/ai/status', {
      method: 'POST',
      headers: {
        Authorization: `Bearer ${token}`,
        'Content-Type': 'application/json',
        'X-Reviteer-Device-Hash': device,
      },
      body: '{}',
    }, env)
    assert.equal(response.status, 200)
    assert.equal((await response.json()).entitled, false)
  } finally {
    env.MANAGED_AI_SUPER_ADMIN_EMAILS = ''
    env.MANAGED_AI_ENVIRONMENT = 'development'
    env.MANAGED_AI_ALLOW_LEDGER_BYPASS = '0'
    await db.query('delete from "user" where id = $1', [accountId])
    await db.end()
  }
})
