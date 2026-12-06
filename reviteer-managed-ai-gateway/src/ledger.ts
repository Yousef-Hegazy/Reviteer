import { and, count, eq, not, sql } from 'drizzle-orm'
import { drizzle } from 'drizzle-orm/node-postgres'
import type { Client, PoolClient } from 'pg'
import { deviceProofAccepted, issueDeviceKey, type DeviceProof } from './device'
import { attempts, entitlements, jobs } from './schema'
import { attemptCeiling, cost, MAX_GLOBAL_MICRO_USD, MAX_JOB_MICRO_USD, MANAGED_JOB_POLICY, type Rate } from './pricing'

export type Identity = { accountId: string; deviceHash: string; proof?: DeviceProof; requireProof?: boolean }
export type Budget = {
  jobId: string
  maxInput: number
  maxOutput: number
  maxAttempts: number
  ocrPages: number
  policy?: string
  rateVersion?: string
}
type Tx = Parameters<Parameters<ReturnType<typeof drizzle>['transaction']>[0]>[0]
const GLOBAL_LOCK = 1447310593
export const STALE_CLAIM_MS = 10 * 60_000
type Job = typeof jobs.$inferSelect
type BudgetInfo = { month: string; estimate: number; remainingJobs: number; previous?: Job }
type BudgetDetails = {
  estimatedMicroUsd?: number
  remainingJobs?: number
  remainingMicroUsd?: number
  rateVersion?: string
  model?: string
}

export class BudgetError extends Error {
  constructor(readonly reason: string, readonly status: 400 | 403 | 404 | 409 | 402, readonly details?: BudgetDetails) {
    super(reason)
  }
}

export class Ledger {
  private readonly db

  constructor(client: Client | PoolClient, private readonly rate: Rate, private readonly jobCap: number,
    private readonly globalCap: number, private readonly now = () => new Date()) {
    this.db = drizzle(client)
  }

  // Account-scoped writes take a per-account advisory lock so different users never queue behind each other.
  // Operations that admit new spend against the shared monthly cap also take the global lock (always second, so
  // lock order is fixed) for the short window in which the cap is read and the reservation/claim is written.
  private locked<T>(identity: Identity, scope: 'account' | 'global',
    action: (tx: Tx, now: Date) => Promise<T>) {
    return this.db.transaction(async (tx) => {
      await tx.execute(sql`select pg_advisory_xact_lock(hashtextextended(${identity.accountId}, 0))`)
      if (scope === 'global') await tx.execute(sql`select pg_advisory_xact_lock(${GLOBAL_LOCK})`)
      const now = this.now()
      const nowIso = now.toISOString()
      await tx.update(jobs).set({ state: 'expired' }).where(sql`${jobs.accountId} = ${identity.accountId}
        and ${jobs.state} = 'reserved' and ${jobs.expiresAt} <= ${nowIso}::timestamptz`)
      // A crash between claim and settle must not wedge the job: settle abandoned attempts at their ceiling.
      const staleBefore = new Date(now.getTime() - STALE_CLAIM_MS).toISOString()
      await tx.update(attempts).set({ spent: sql`${attempts.ceiling}` }).where(sql`${attempts.accountId} = ${identity.accountId}
        and ${attempts.spent} is null and ${attempts.claimedAt} <= ${staleBefore}::timestamptz`)
      return action(tx, now)
    })
  }

  private deviceAccepted(entitlement: typeof entitlements.$inferSelect | undefined, identity: Identity) {
    return !!entitlement?.enabled && entitlement.deviceHash === identity.deviceHash
      && deviceProofAccepted(entitlement.deviceKey, identity.proof, identity.requireProof === true, this.now())
  }

  /** Issues the device key exactly once for an entitled account whose hash matches. */
  enrollDevice(identity: Identity) {
    return this.locked(identity, 'account', async (tx) => {
      const [entitlement] = await tx.select().from(entitlements).where(eq(entitlements.accountId, identity.accountId))
      if (!entitlement?.enabled || entitlement.deviceHash !== identity.deviceHash) {
        throw new BudgetError('entitlement_required', 403)
      }
      if (entitlement.deviceKey) throw new BudgetError('device_already_enrolled', 409)
      const deviceKey = issueDeviceKey()
      await tx.update(entitlements).set({ deviceKey }).where(eq(entitlements.accountId, identity.accountId))
      return { deviceKey }
    })
  }

  // Read-only: no lock, no writes. Expired reservations are filtered by time instead of being flipped.
  private snapshot<T>(action: (tx: Tx, now: Date) => Promise<T>) {
    return this.db.transaction(async (tx) => action(tx, this.now()), { accessMode: 'read only' })
  }

  status(identity: Identity) {
    return this.snapshot(async (tx, now) => {
      const [entitlement] = await tx.select().from(entitlements).where(eq(entitlements.accountId, identity.accountId))
      if (!this.deviceAccepted(entitlement, identity)) {
        return { entitled: false, remainingJobs: 0, monthlyJobs: 0 }
      }

      const month = now.toISOString().slice(0, 7)
      const [{ used }] = await tx.select({ used: count() }).from(jobs).where(and(
        eq(jobs.accountId, identity.accountId), eq(jobs.month, month),
        this.countsAgainstAllowance(now),
      ))
      const remainingJobs = Math.max(0, entitlement.monthlyJobs - used)
      return { entitled: true, remainingJobs, monthlyJobs: entitlement.monthlyJobs }
    })
  }

  quote(identity: Identity, budget: Budget) {
    return this.snapshot(async (tx, now) => {
      const info = await this.budgetInfo(tx, now, identity, budget)
      const spent = info.previous?.spent ?? 0
      return {
        estimatedMicroUsd: info.estimate,
        remainingJobs: info.remainingJobs,
        remainingMicroUsd: Math.max(0, info.estimate - spent),
        rateVersion: this.rate.version,
        model: this.rate.model,
      }
    })
  }

  reserve(identity: Identity, budget: Budget) {
    return this.locked(identity, 'global', async (tx, now) => {
      const info = await this.budgetInfo(tx, now, identity, budget)
      if (info.previous?.state === 'reserved') {
        return this.reservationSummary(info, info.remainingJobs)
      }
      if (info.previous?.state === 'expired') {
        await tx.update(jobs).set({ state: 'reserved', expiresAt: new Date(now.getTime() + 30 * 60_000) })
          .where(this.jobFilter(identity, budget.jobId))
        const remainingJobs = info.previous.dispatched ? info.remainingJobs : Math.max(0, info.remainingJobs - 1)
        return this.reservationSummary(info, remainingJobs)
      }

      await tx.insert(jobs).values({
        accountId: identity.accountId, jobId: budget.jobId, month: info.month, estimate: info.estimate,
        state: 'reserved', rateVersion: this.rate.version, model: this.rate.model,
        maxAttempts: budget.maxAttempts, maxInput: budget.maxInput, maxOutput: budget.maxOutput,
        expiresAt: new Date(now.getTime() + 30 * 60_000),
      })
      return this.reservationSummary(info, Math.max(0, info.remainingJobs - 1))
    })
  }

  quoteDispatch(identity: Identity, jobId: string, attemptId: string, rateVersion: string,
    model: string, input: number, output: number) {
    return this.snapshot(async (tx, now) => {
      const dispatch = await this.dispatchInfo(tx, now, identity, jobId, attemptId, rateVersion, model, input, output)
      return {
        estimatedMicroUsd: dispatch.ceiling,
        remainingMicroUsd: Math.max(0, dispatch.job.estimate - dispatch.job.spent),
        remainingJobs: undefined,
        rateVersion: this.rate.version,
        model: this.rate.model,
      }
    })
  }

  claim(identity: Identity, jobId: string, attemptId: string, rateVersion: string,
    model: string, input: number, output: number, ocr = false) {
    return this.locked(identity, 'global', async (tx, now) => {
      const dispatch = await this.dispatchInfo(tx, now, identity, jobId, attemptId, rateVersion, model, input, output, ocr)
      await tx.insert(attempts).values({ accountId: identity.accountId, jobId, attemptId, ceiling: dispatch.ceiling })
      await tx.update(jobs).set({ dispatched: true, spent: dispatch.job.spent + dispatch.ceiling })
        .where(this.jobFilter(identity, jobId))
      return dispatch.ceiling
    })
  }

  settle(identity: Identity, jobId: string, attemptId: string, actual: number) {
    return this.locked(identity, 'account', async (tx) => {
      if (!Number.isSafeInteger(actual) || actual < 0) throw new BudgetError('invalid_settlement', 400)
      const filter = and(eq(attempts.accountId, identity.accountId), eq(attempts.jobId, jobId),
        eq(attempts.attemptId, attemptId))
      const [attempt] = await tx.select().from(attempts).where(filter)
      if (!attempt) return { status: 'missing', microUsd: 0, replayed: false }
      if (attempt.spent !== null) return { status: 'settled', microUsd: attempt.spent, replayed: true }
      if (actual > attempt.ceiling) {
        return { status: 'unconfirmed', microUsd: attempt.ceiling, replayed: false }
      }
      await tx.update(attempts).set({ spent: actual }).where(filter)
      await tx.update(jobs).set({ spent: sql`${jobs.spent} - ${attempt.ceiling} + ${actual}` })
        .where(this.jobFilter(identity, jobId))
      return { status: 'settled', microUsd: actual, replayed: false }
    })
  }

  close(identity: Identity, jobId: string) {
    return this.locked(identity, 'account', async (tx) => {
      const [entitlement] = await tx.select().from(entitlements).where(eq(entitlements.accountId, identity.accountId))
      if (!this.deviceAccepted(entitlement, identity)) {
        throw new BudgetError('entitlement_required', 403)
      }
      await tx.update(jobs).set({ state: 'closed' }).where(this.jobFilter(identity, jobId))
    })
  }

  private async budgetInfo(
    tx: Tx, now: Date, identity: Identity, budget: Budget,
  ): Promise<BudgetInfo> {
    const [entitlement] = await tx.select().from(entitlements).where(eq(entitlements.accountId, identity.accountId))
    if (!this.deviceAccepted(entitlement, identity)) {
      throw new BudgetError('entitlement_required', 403)
    }

    const month = now.toISOString().slice(0, 7)
    const [{ used }] = await tx.select({ used: count() }).from(jobs).where(and(
      eq(jobs.accountId, identity.accountId), eq(jobs.month, month),
      this.countsAgainstAllowance(now),
    ))
    const remainingJobs = Math.max(0, entitlement.monthlyJobs - used)
    const estimate = budget.policy === MANAGED_JOB_POLICY
      ? this.jobCap
      : cost(this.rate, budget.maxInput, budget.maxOutput) * budget.maxAttempts
        + cost(this.rate, 0, 0, budget.ocrPages)
    const details = { estimatedMicroUsd: estimate, remainingJobs, remainingMicroUsd: estimate,
      rateVersion: this.rate.version, model: this.rate.model }
    if (budget.rateVersion !== undefined && budget.rateVersion !== this.rate.version) {
      throw new BudgetError('rate_revision_changed', 409, details)
    }
    const [previous] = await tx.select().from(jobs).where(this.jobFilter(identity, budget.jobId))

    if (estimate > this.jobCap || estimate > MAX_JOB_MICRO_USD) {
      throw new BudgetError('job_budget_exceeded', 402, details)
    }
    if (previous) {
      if (previous.state === 'closed') throw new BudgetError('job_conflict', 409, details)
      if (previous.rateVersion !== this.rate.version) throw new BudgetError('rate_revision_changed', 409, details)
      if (previous.estimate !== estimate || previous.maxInput !== budget.maxInput
        || previous.maxOutput !== budget.maxOutput || previous.maxAttempts !== budget.maxAttempts) {
        throw new BudgetError('job_conflict', 409, details)
      }
      if (previous.state === 'expired') {
        if (!previous.dispatched && !remainingJobs) {
          throw new BudgetError('monthly_allowance_exhausted', 402, details)
        }
        const committed = await this.globalCommitted(tx, month, now, identity, budget.jobId)
        if (committed + estimate > this.globalCap || committed + estimate > MAX_GLOBAL_MICRO_USD) {
          throw new BudgetError('global_budget_exceeded', 402, details)
        }
      } else {
        const committed = await this.globalCommitted(tx, month, now)
        if (committed > this.globalCap || committed > MAX_GLOBAL_MICRO_USD) {
          throw new BudgetError('global_budget_exceeded', 402, details)
        }
      }
      return { month, estimate, remainingJobs, previous }
    }

    if (!remainingJobs) throw new BudgetError('monthly_allowance_exhausted', 402, details)
    const committed = await this.globalCommitted(tx, month, now)
    if (committed + estimate > this.globalCap || committed + estimate > MAX_GLOBAL_MICRO_USD) {
      throw new BudgetError('global_budget_exceeded', 402, details)
    }
    return { month, estimate, remainingJobs }
  }

  private async dispatchInfo(
    tx: Tx, now: Date,
    identity: Identity, jobId: string, attemptId: string, rateVersion: string, model: string,
    input: number, output: number, ocr = false,
  ) {
    const [entitlement] = await tx.select().from(entitlements).where(eq(entitlements.accountId, identity.accountId))
    if (!this.deviceAccepted(entitlement, identity)) {
      throw new BudgetError('entitlement_required', 403)
    }
    if (rateVersion !== this.rate.version) throw new BudgetError('rate_revision_changed', 409)

    const filter = this.jobFilter(identity, jobId)
    const [job] = await tx.select().from(jobs).where(filter)
    if (!job || job.state !== 'reserved' || job.expiresAt <= now) {
      throw new BudgetError('reservation_required', 409)
    }
    const details = {
      estimatedMicroUsd: job.estimate,
      remainingJobs: undefined,
      remainingMicroUsd: Math.max(0, job.estimate - job.spent),
      rateVersion: this.rate.version,
      model: this.rate.model,
    }
    if (job.rateVersion !== rateVersion) throw new BudgetError('rate_revision_changed', 409, details)
    if (job.estimate > this.jobCap || job.estimate > MAX_JOB_MICRO_USD) {
      throw new BudgetError('job_budget_exceeded', 402, details)
    }
    if (model !== job.model || input < 0 || output < 0 || input > job.maxInput || output > job.maxOutput
      || ocr !== (job.maxInput === 0 && job.maxOutput === 0)) {
      throw new BudgetError('attempt_budget_exceeded', 402, details)
    }

    const prior = await tx.select().from(attempts).where(and(
      eq(attempts.accountId, identity.accountId), eq(attempts.jobId, jobId),
    ))
    if (prior.some((attempt) => attempt.attemptId === attemptId)) {
      throw new BudgetError('attempt_already_claimed', 409, details)
    }
    if (prior.some((attempt) => attempt.spent === null)) {
      throw new BudgetError('provider_usage_unconfirmed', 409, details)
    }

    const ceiling = ocr ? cost(this.rate, 0, 0, 1) : attemptCeiling(this.rate, input, output)
    if (prior.length >= job.maxAttempts || job.spent + ceiling > job.estimate
      || job.spent + ceiling > this.jobCap) {
      throw new BudgetError('attempt_budget_exceeded', 402, { ...details, estimatedMicroUsd: ceiling })
    }
    const committed = await this.globalCommitted(tx, job.month, now)
    if (committed > this.globalCap || committed > MAX_GLOBAL_MICRO_USD) {
      throw new BudgetError('global_budget_exceeded', 402, { ...details, estimatedMicroUsd: ceiling })
    }
    return { job, ceiling }
  }

  private async globalCommitted(
    tx: Tx, month: string, now: Date,
    excludeIdentity?: Identity, excludeJobId?: string,
  ) {
    const monthFilter = eq(jobs.month, month)
    const filter = excludeIdentity && excludeJobId
      ? and(monthFilter, not(sql`${jobs.accountId} = ${excludeIdentity.accountId} and ${jobs.jobId} = ${excludeJobId}`))
      : monthFilter
    const [global] = await tx.select({
      committed: sql<string>`coalesce(sum(case
        when ${jobs.state} in ('closed', 'expired')
          or (${jobs.state} = 'reserved' and ${jobs.expiresAt} <= ${now.toISOString()}::timestamptz) then case when ${jobs.dispatched} then ${jobs.spent} else 0 end
        else greatest(${jobs.estimate}, ${jobs.spent}) end), 0)`,
    }).from(jobs).where(filter)
    return Number(global.committed)
  }

  private countsAgainstAllowance(now: Date) {
    return sql`((${jobs.state} = 'reserved' and ${jobs.expiresAt} > ${now.toISOString()}::timestamptz) or ${jobs.dispatched})`
  }

  private reservationSummary(info: BudgetInfo, remainingJobs: number) {
    const spent = info.previous?.spent ?? 0
    return {
      estimatedMicroUsd: info.estimate,
      remainingJobs,
      remainingMicroUsd: Math.max(0, info.estimate - spent),
      rateVersion: this.rate.version,
      model: this.rate.model,
    }
  }

  private jobFilter(identity: Identity, jobId: Job['jobId']) {
    return and(eq(jobs.accountId, identity.accountId), eq(jobs.jobId, jobId))
  }
}
