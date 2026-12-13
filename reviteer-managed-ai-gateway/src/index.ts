import { type Context, Hono } from 'hono'
import { bodyLimit } from 'hono/body-limit'
import type { Pool } from 'pg'
import { type AuthKv, createGatewayAuth, isDevelopmentLedgerBypassEnabled } from './auth'
import { BudgetError, Ledger } from './ledger'
import { attemptCeiling, cost, estimateInputTokens, MAX_GLOBAL_MICRO_USD, MAX_JOB_MICRO_USD,
  MANAGED_JOB_POLICY, readRate, type Rate } from './pricing'
import { completeDeepSeek, ProviderError, providerPayload } from './provider'
import { recognizePage, decodePage } from './ocr'
import { openRequestPool } from './db'
import { parseDeviceProof } from './device'
import { isPlausibleBearer, rateLimitGuard, type RateLimiter } from './guards'
import { isSuperAdminEmail, resolveLiveDeepSeekKey } from './super-admin'

type Bindings = {
  DATABASE_URL?: string
  HYPERDRIVE?: { connectionString: string }
  API_RATE_LIMITER?: RateLimiter
  AUTH_RATE_LIMITER?: RateLimiter
  AUTH_KV?: AuthKv
  MANAGED_AI_REQUIRE_DEVICE_PROOF?: string
  BETTER_AUTH_URL?: string
  BETTER_AUTH_SECRET?: string
  MANAGED_AI_RATE?: string
  MANAGED_AI_MODEL?: string
  MANAGED_AI_JOB_CAP?: string
  MANAGED_AI_GLOBAL_CAP?: string
  MANAGED_AI_ALLOW_SIGNUP?: string
  MANAGED_AI_LIVE_ENABLED?: string
  MANAGED_AI_ENVIRONMENT?: string
  MANAGED_AI_ALLOW_LEDGER_BYPASS?: string
  DEEPSEEK_API_KEY?: string
  MANAGED_AI_SUPER_ADMIN_EMAILS?: string
}

const app = new Hono<{ Bindings: Bindings }>()
app.get('/health', (c) => c.json({ status: 'ok' }))
type AppEnv = { Bindings: Bindings }
app.use('/api/auth/*', rateLimitGuard<AppEnv>((env) => env.AUTH_RATE_LIMITER, 'auth'))
app.use('/v1/ai/*', rateLimitGuard<AppEnv>((env) => env.API_RATE_LIMITER, 'ai'))
app.use('/api/auth/*', bodyLimit({ maxSize: 16_384 }))
const standardBody = bodyLimit({ maxSize: 131_072 })
const ocrBody = bodyLimit({ maxSize: 5_600_000 })
app.use('/v1/ai/*', (c, next) => (c.req.path === '/v1/ai/ocr' ? ocrBody : standardBody)(c, next))

function connection(env: Bindings) {
  return env.HYPERDRIVE?.connectionString ?? env.DATABASE_URL
}

function authFor(env: Bindings, pool: Pool) {
  const allowSignUp = env.MANAGED_AI_ALLOW_SIGNUP === '1'
    || new URL(env.BETTER_AUTH_URL ?? 'https://invalid.invalid').hostname === '127.0.0.1'
  return createGatewayAuth(pool, env.BETTER_AUTH_URL!, env.BETTER_AUTH_SECRET!, allowSignUp, env.AUTH_KV)
}

function authConfigured(env: Bindings) {
  return !!connection(env) && !!env.BETTER_AUTH_URL && !!env.BETTER_AUTH_SECRET && env.BETTER_AUTH_SECRET.length >= 32
}

app.all('/api/auth/*', async (c) => {
  if (!authConfigured(c.env)) throw new BudgetError('authentication_unavailable', 403)
  const pool = openRequestPool(connection(c.env)!)
  try {
    return await authFor(c.env, pool).handler(c.req.raw)
  } finally {
    await pool.end()
  }
})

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

function requestedBudget(body: Record<string, unknown>, jobId: string) {
  if (body.policy !== undefined && body.policy !== MANAGED_JOB_POLICY) {
    throw new BudgetError('invalid_budget_request', 400)
  }
  return {
    jobId,
    maxInput: bounded(body.maxInputTokens, 1, 128_000),
    maxOutput: bounded(body.maxOutputTokens, 1, 16_384),
    maxAttempts: bounded(body.maxAttempts, 1, 24),
    ocrPages: bounded(body.ocrPages ?? 0, 0, 100),
    policy: body.policy as string | undefined,
    rateVersion: body.rateVersion === undefined ? undefined : id(body.rateVersion),
  }
}

budgetApi.post('/:operation', async (c) => {
  const operation = c.req.param('operation')
  if (!['status', 'quote', 'reserve', 'close', 'chat', 'ocr', 'enroll'].includes(operation)) return c.notFound()
  const env = c.env
  const url = connection(env)
  let rate: ReturnType<typeof readRate>
  try {
    rate = readRate(env.MANAGED_AI_RATE, env.MANAGED_AI_MODEL)
  } catch {
    if (operation !== 'status') return c.json({ reason: 'rate_policy_unavailable' }, 503)
    rate = undefined
  }
  const configuredJobCap = Number(env.MANAGED_AI_JOB_CAP)
  const configuredGlobalCap = Number(env.MANAGED_AI_GLOBAL_CAP)
  const capsAvailable = Number.isSafeInteger(configuredJobCap) && Number.isSafeInteger(configuredGlobalCap)
    && configuredJobCap > 0 && configuredGlobalCap > 0
  if (!url || (operation !== 'status' && (!rate || !capsAvailable))) {
    return c.json({ reason: 'managed_ai_unavailable' }, 503)
  }
  rate ??= { version: 'status-only', model: 'status-only', input: 1, output: 1, ocr: 225 }
  const jobCap = capsAvailable ? Math.min(configuredJobCap, MAX_JOB_MICRO_USD) : MAX_JOB_MICRO_USD
  const globalCap = capsAvailable ? Math.min(configuredGlobalCap, MAX_GLOBAL_MICRO_USD) : MAX_GLOBAL_MICRO_USD
  const authorization = c.req.header('Authorization')
  const deviceHash = c.req.header('X-Reviteer-Device-Hash')
  // Cheap rejection before any database connection is opened.
  if (!isPlausibleBearer(authorization) || !deviceHash || !/^[a-f0-9]{64}$/.test(deviceHash)) {
    return c.json({ reason: 'session_required' }, 401)
  }
  if (!authConfigured(env)) throw new BudgetError('authentication_unavailable', 403)
  // A single Hyperdrive-backed connection serves auth first, then the ledger.
  const pool = openRequestPool(url)
  try {
    return await handleAuthenticated(c, pool, { operation, authorization, deviceHash, rate, jobCap, globalCap })
  } finally {
    await pool.end()
  }
})

type RequestContext = Context<AppEnv, '/:operation'>
type Admission = {
  operation: string; authorization: string; deviceHash: string
  rate: Rate; jobCap: number; globalCap: number
}

async function handleAuthenticated(c: RequestContext, pool: Pool, admission: Admission) {
  const { operation, authorization, deviceHash, rate, jobCap, globalCap } = admission
  const env = c.env
  const session = await authFor(env, pool).api.getSession({ headers: new Headers({ authorization }) })
  if (!session) return c.json({ reason: 'session_required' }, 401)

  const superAdmin = isDevelopmentLedgerBypassEnabled(env.MANAGED_AI_ENVIRONMENT,
    env.MANAGED_AI_ALLOW_LEDGER_BYPASS, env.BETTER_AUTH_URL)
    && isSuperAdminEmail(env.MANAGED_AI_SUPER_ADMIN_EMAILS, session.user.email)
  if (superAdmin) {
    if (operation === 'status') return c.json({ entitled: true, remainingJobs: 999_999, monthlyJobs: 999_999 })
    if (operation === 'close') return c.body(null, 204)
    if (operation === 'quote' || operation === 'reserve') {
      const payload: unknown = await c.req.json().catch(() => null)
      if (payload === null || typeof payload !== 'object' || Array.isArray(payload)) {
        throw new BudgetError('invalid_budget_request', 400)
      }
      const body = payload as Record<string, unknown>
      id(body.jobId)
      if (body.policy === MANAGED_JOB_POLICY) {
        requestedBudget(body, id(body.jobId))
        return c.json({ estimatedMicroUsd: jobCap, remainingJobs: 999_999,
          remainingMicroUsd: jobCap, rateVersion: rate.version, model: rate.model, policy: MANAGED_JOB_POLICY })
      }
      if (operation === 'quote' && body.attemptId !== undefined) {
        const output = bounded(body.maxOutputTokens, 1, 16_384)
        const outbound = providerPayload(body, rate.model, output)
        const input = estimateInputTokens(new TextEncoder().encode(JSON.stringify(outbound)).length)
        // Admin bypass: nothing is charged, so the spend caps never apply. Clamp the quote so the desktop's own
        // policy ceiling (which mirrors the cap) still accepts it.
        const estimatedMicroUsd = Math.min(attemptCeiling(rate, input, output), jobCap)
        id(body.attemptId)
        id(body.rateVersion)
        return c.json({ estimatedMicroUsd, remainingMicroUsd: jobCap, rateVersion: rate.version, model: rate.model })
      }
      const budget = requestedBudget(body, id(body.jobId))
      const estimate = Math.min(budget.policy === MANAGED_JOB_POLICY ? jobCap
        : cost(rate, budget.maxInput, budget.maxOutput) * budget.maxAttempts + cost(rate, 0, 0, budget.ocrPages), jobCap)
      return c.json({ estimatedMicroUsd: estimate, remainingJobs: 999_999,
        remainingMicroUsd: estimate, rateVersion: rate.version, model: rate.model })
    }
  }

  const identity = {
    accountId: session.user.id, deviceHash,
    proof: parseDeviceProof(c.req.header('X-Reviteer-Device-Proof'), deviceHash, operation),
    requireProof: env.MANAGED_AI_REQUIRE_DEVICE_PROOF === '1',
  }
  const client = superAdmin ? null : await pool.connect()
  try {
    const ledger = client ? new Ledger(client, rate, jobCap, globalCap) : null
    if (operation === 'enroll') {
      if (!ledger) return c.json({ reason: 'enrollment_unavailable' }, 409)
      return c.json(await ledger.enrollDevice(identity))
    }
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
    if (operation === 'quote') {
      if (body.policy === MANAGED_JOB_POLICY) {
        return c.json(await ledger!.quote(identity, requestedBudget(body, jobId)))
      }
      const attemptId = id(body.attemptId)
      const rateVersion = id(body.rateVersion)
      const output = bounded(body.maxOutputTokens, 1, 16_384)
      const outbound = providerPayload(body, rate.model, output)
      const input = estimateInputTokens(new TextEncoder().encode(JSON.stringify(outbound)).length)
      return c.json(await ledger!.quoteDispatch(identity, jobId, attemptId, rateVersion, rate.model, input, output))
    }
    if (operation === 'reserve') {
      if (body.rateVersion === undefined) throw new BudgetError('rate_revision_required', 409)
      const summary = await ledger!.reserve(identity, requestedBudget(body, jobId))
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
      const ceiling = await ledger.claim(identity, jobId, attemptId, rate.version, rate.model, 0, 0, true)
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
    const rateVersion = id(body.rateVersion)
    const input = estimateInputTokens(new TextEncoder().encode(JSON.stringify(outbound)).length)
    if (!ledger) {
      try {
        const completion = await completeDeepSeek(liveKey, outbound)
        return c.json({ ...completion, configuredModel: rate.model, rateVersion: rate.version,
          settlement: { status: 'bypassed', microUsd: 0 } })
      } catch (error) {
        console.error('managed_gateway_provider_failed', { operation, type: error instanceof Error ? error.name : 'unknown' })
        return c.json({ reason: 'provider_request_failed' }, 502)
      }
    }
    const ceiling = await ledger.claim(identity, jobId, attemptId, rateVersion, rate.model, input, output)
    let settled = false
    try {
      let completion
      try {
        completion = await completeDeepSeek(liveKey, outbound)
      } catch (error) {
        // Usage is unknown after dispatch. Retain the entire attempt ceiling.
        settled = true
        await ledger.settle(identity, jobId, attemptId, ceiling)
        const failure = error instanceof ProviderError ? error : new ProviderError('provider_usage_unconfirmed', false)
        return c.json({ reason: failure.reason, retryable: failure.retryable,
          settlement: { status: 'estimated', microUsd: ceiling } }, 502)
      }
      const usage = completion.usage
      const actual = cost(rate, usage.promptTokens, usage.completionTokens, 0, usage.cachedPromptTokens)
      settled = true
      const settlement = await ledger.settle(identity, jobId, attemptId, actual)
      if (settlement.status !== 'settled') {
        return c.json({ reason: 'provider_usage_unconfirmed', retryable: false,
          settlement: { status: 'estimated', microUsd: ceiling } }, 502)
      }
      return c.json({ ...completion, configuredModel: rate.model, rateVersion: rate.version,
        settlement: { status: 'settled', microUsd: settlement.microUsd } })
    } finally {
      // Any unexpected throw between claim and settle still closes the attempt at its ceiling; a hard crash is
      // covered by the ledger expiring unsettled claims.
      if (!settled) await ledger.settle(identity, jobId, attemptId, ceiling).catch(() => undefined)
    }
  } finally {
    client?.release()
  }
}

app.route('/v1/ai', budgetApi)
app.onError((error, c) => {
  if (error instanceof BudgetError) return c.json({ reason: error.reason, ...error.details }, error.status)
  console.error('managed_gateway_request_failed', { type: error.name })
  return c.json({ reason: 'gateway_error' }, 500)
})

export default app
