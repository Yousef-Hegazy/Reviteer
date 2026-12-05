import { Hono } from 'hono'
import { bodyLimit } from 'hono/body-limit'
import { Client, Pool } from 'pg'
import { createGatewayAuth } from './auth'
import { BudgetError, Ledger } from './ledger'
import { cost, readRate } from './pricing'
import { completeDeepSeek, providerPayload } from './provider'
import { recognizePage, decodePage } from './ocr'
import { isSuperAdminEmail, resolveLiveDeepSeekKey } from './super-admin'

type Bindings = {
  DATABASE_URL?: string
  HYPERDRIVE?: { connectionString: string }
  BETTER_AUTH_URL?: string
  BETTER_AUTH_SECRET?: string
  MANAGED_AI_RATE?: string
  MANAGED_AI_JOB_CAP?: string
  MANAGED_AI_GLOBAL_CAP?: string
  MANAGED_AI_ALLOW_SIGNUP?: string
  MANAGED_AI_LIVE_ENABLED?: string
  DEEPSEEK_API_KEY?: string
  MANAGED_AI_SUPER_ADMIN_EMAILS?: string
}

const app = new Hono<{ Bindings: Bindings }>()
app.get('/health', (c) => c.json({ status: 'ok' }))
app.use('/api/auth/*', bodyLimit({ maxSize: 16_384 }))
const standardBody = bodyLimit({ maxSize: 131_072 })
const ocrBody = bodyLimit({ maxSize: 5_600_000 })
app.use('/v1/ai/*', (c, next) => (c.req.path === '/v1/ai/ocr' ? ocrBody : standardBody)(c, next))

function connection(env: Bindings) {
  return env.HYPERDRIVE?.connectionString ?? env.DATABASE_URL
}

async function withAuth<T>(env: Bindings, action: (auth: ReturnType<typeof createGatewayAuth>) => Promise<T>) {
  const url = connection(env)
  if (!url || !env.BETTER_AUTH_URL || !env.BETTER_AUTH_SECRET || env.BETTER_AUTH_SECRET.length < 32) {
    throw new BudgetError('authentication_unavailable', 403)
  }
  const allowSignUp = env.MANAGED_AI_ALLOW_SIGNUP === '1'
    || new URL(env.BETTER_AUTH_URL ?? 'https://invalid.invalid').hostname === '127.0.0.1'
  const pool = new Pool({ connectionString: url, max: 1, connectionTimeoutMillis: 5000 })
  try {
    return await action(createGatewayAuth(pool, env.BETTER_AUTH_URL, env.BETTER_AUTH_SECRET, allowSignUp))
  } finally {
    await pool.end()
  }
}

app.all('/api/auth/*', (c) => withAuth(c.env, (auth) => auth.handler(c.req.raw)))

const budgetApi = new Hono<{ Bindings: Bindings }>()
const identifier = /^[a-zA-Z0-9_.:-]{1,128}$/

function bounded(value: unknown, min: number, max: number) {
  if (typeof value !== 'number' || !Number.isInteger(value) || value < min || value > max) {
    throw new BudgetError('invalid_budget_request', 400)
  }
  return value
}

function id(value: unknown) {
  if (typeof value !== 'string' || !identifier.test(value)) throw new BudgetError('invalid_identifier', 400)
  return value
}

budgetApi.post('/:operation', async (c) => {
  const operation = c.req.param('operation')
  if (!['status', 'reserve', 'close', 'chat', 'ocr'].includes(operation)) return c.notFound()
  const env = c.env
  const url = connection(env)
  const rate = readRate(env.MANAGED_AI_RATE)
  const jobCap = Number(env.MANAGED_AI_JOB_CAP)
  const globalCap = Number(env.MANAGED_AI_GLOBAL_CAP)
  if (!url || !rate || !Number.isSafeInteger(jobCap) || !Number.isSafeInteger(globalCap)
    || jobCap <= 0 || globalCap <= 0 || globalCap > 2_000_000_000) {
    return c.json({ reason: 'managed_ai_unavailable' }, 503)
  }
  const authorization = c.req.header('Authorization')
  const deviceHash = c.req.header('X-Reviteer-Device-Hash')
  if (!authorization?.startsWith('Bearer ') || !deviceHash || !/^[a-f0-9]{64}$/.test(deviceHash)) {
    return c.json({ reason: 'session_required' }, 401)
  }
  const session = await withAuth(env, (auth) => auth.api.getSession({
    headers: new Headers({ authorization }),
  }))
  if (!session) return c.json({ reason: 'session_required' }, 401)

  const superAdmin = isSuperAdminEmail(env.MANAGED_AI_SUPER_ADMIN_EMAILS, session.user.email)
  if (superAdmin) {
    if (operation === 'status') return c.json({ entitled: true, remainingJobs: 999_999, monthlyJobs: 999_999 })
    if (operation === 'close') return c.body(null, 204)
    if (operation === 'reserve') {
      const payload: unknown = await c.req.json().catch(() => null)
      if (payload === null || typeof payload !== 'object' || Array.isArray(payload)) {
        throw new BudgetError('invalid_budget_request', 400)
      }
      const body = payload as Record<string, unknown>
      id(body.jobId)
      const estimate = cost(rate, bounded(body.maxInputTokens, 1, 128_000), bounded(body.maxOutputTokens, 1, 16_384))
        * bounded(body.maxAttempts, 1, 24) + cost(rate, 0, 0, bounded(body.ocrPages ?? 0, 0, 100))
      return c.json({ estimatedMicroUsd: estimate, remainingJobs: 999_999 })
    }
  }

  const identity = { accountId: session.user.id, deviceHash }
  const client = superAdmin ? null : new Client({ connectionString: url, connectionTimeoutMillis: 5000 })
  try {
    if (client) await client.connect()
    const ledger = client ? new Ledger(client, rate, jobCap, globalCap) : null
    if (operation === 'status') {
      const statusSummary = await ledger!.status(identity)
      return c.json(statusSummary)
    }

    const payload: unknown = await c.req.json().catch(() => null)
    if (payload === null || typeof payload !== 'object' || Array.isArray(payload)) {
      throw new BudgetError('invalid_budget_request', 400)
    }

    const body = payload as Record<string, unknown>
    const jobId = id(body.jobId)
    if (operation === 'reserve') {
      const summary = await ledger!.reserve(identity, {
        jobId,
        maxInput: bounded(body.maxInputTokens, 1, 128_000),
        maxOutput: bounded(body.maxOutputTokens, 1, 16_384),
        maxAttempts: bounded(body.maxAttempts, 1, 24),
        ocrPages: bounded(body.ocrPages ?? 0, 0, 100),
      })
      return c.json(summary)
    }
    if (operation === 'close') {
      await ledger!.close(identity, jobId)
      return c.body(null, 204)
    }

    const liveKey = resolveLiveDeepSeekKey(env)
    if (!liveKey) {
      const reason = env.MANAGED_AI_LIVE_ENABLED === '1' ? 'provider_key_missing' : 'provider_disabled'
      return c.json({ reason }, 503)
    }
    const attemptId = id(body.attemptId)
    if (operation === 'ocr') {
      // DeepSeek bills this endpoint per recognized image. Refuse a live rate table below its published unit price.
      if (rate.ocr < 225) return c.json({ reason: 'ocr_rate_unavailable' }, 503)
      const image = decodePage(body)
      const pageCount = bounded(body.pageCount, 1, 20)
      if (!ledger) {
        try {
          const result = await recognizePage(liveKey, image)
          return c.json({ ...result, remainingJobs: 999_999 })
        } catch (error) {
          console.error('managed_gateway_provider_failed', { operation, type: error instanceof Error ? error.name : 'unknown' })
          return c.json({ reason: 'provider_request_failed' }, 502)
        }
      }
      const reservation = await ledger.reserve(identity, { jobId, maxInput: 0, maxOutput: 0, maxAttempts: pageCount, ocrPages: pageCount })
      const ceiling = await ledger.claim(identity, jobId, attemptId, rate.model, 0, 0, true)
      try {
        const result = await recognizePage(liveKey, image)
        await ledger.settle(identity, jobId, attemptId, ceiling)
        return c.json({ ...result, remainingJobs: reservation.remainingJobs })
      } catch {
        // A timed-out upload can still be billed upstream. Keep the reserved page charged.
        await ledger.settle(identity, jobId, attemptId, ceiling)
        return c.json({ reason: 'provider_usage_unconfirmed' }, 502)
      }
    }

    const output = bounded(body.maxOutputTokens, 1, 16_384)
    const outbound = providerPayload(body, rate.model, output)
    const input = new TextEncoder().encode(JSON.stringify(outbound)).length
    if (!ledger) {
      try {
        const completion = await completeDeepSeek(liveKey, outbound)
        return c.json(completion)
      } catch (error) {
        console.error('managed_gateway_provider_failed', { operation, type: error instanceof Error ? error.name : 'unknown' })
        return c.json({ reason: 'provider_request_failed' }, 502)
      }
    }
    const ceiling = await ledger.claim(identity, jobId, attemptId, rate.model, input, output)
    let completion
    try {
      completion = await completeDeepSeek(liveKey, outbound)
    } catch {
      // Usage is unknown after dispatch. Retain the entire attempt ceiling.
      await ledger.settle(identity, jobId, attemptId, ceiling)
      return c.json({ reason: 'provider_usage_unconfirmed' }, 502)
    }
    const usage = completion.usage
    await ledger.settle(identity, jobId, attemptId,
      cost(rate, usage.promptTokens, usage.completionTokens, 0, usage.cachedPromptTokens))
    return c.json(completion)
  } finally {
    if (client) await client.end()
  }
})

app.route('/v1/ai', budgetApi)
app.onError((error, c) => {
  if (error instanceof BudgetError) return c.json({ reason: error.reason, ...error.details }, error.status)
  console.error('managed_gateway_request_failed', { type: error.name })
  return c.json({ reason: 'gateway_error' }, 500)
})

export default app
