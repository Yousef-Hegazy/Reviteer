import { and, count, eq, sql } from 'drizzle-orm'
import { drizzle } from 'drizzle-orm/node-postgres'
import type { Client } from 'pg'
import { attempts, entitlements, jobs } from './schema'
import { cost, type Rate } from './pricing'

type Identity = { accountId: string; deviceHash: string }
export type Budget = { jobId: string; maxInput: number; maxOutput: number; maxAttempts: number; ocrPages: number }
type Job = typeof jobs.$inferSelect

export class BudgetError extends Error {
  constructor(readonly reason: string, readonly status: 400 | 403 | 404 | 409 | 402, readonly details?: {
    estimatedMicroUsd: number
    remainingJobs: number
  }) {
    super(reason)
  }
}

export class Ledger {
  private readonly db

  constructor(client: Client, private readonly rate: Rate, private readonly jobCap: number,
    private readonly globalCap: number, private readonly now = () => new Date()) {
    this.db = drizzle(client)
  }

  private locked<T>(action: (tx: Parameters<Parameters<typeof this.db.transaction>[0]>[0], now: Date) => Promise<T>) {
    return this.db.transaction(async (tx) => {
      // All budget mutations use the same transaction-scoped lock, including across Worker instances.
      await tx.execute(sql`select pg_advisory_xact_lock(1447310593)`)
      const now = this.now()
      await tx.update(jobs).set({ state: 'closed' }).where(
        sql`${jobs.state} <> 'closed' and ${jobs.expiresAt} <= ${now.toISOString()}::timestamptz`,
      )
      return action(tx, now)
    })
  }

  status(identity: Identity) {
    return this.locked(async (tx, now) => {
      const [entitlement] = await tx.select().from(entitlements).where(eq(entitlements.accountId, identity.accountId))
      if (!entitlement?.enabled || entitlement.deviceHash !== identity.deviceHash) {
        return { entitled: false, remainingJobs: 0, monthlyJobs: 0 }
      }

      const month = now.toISOString().slice(0, 7)
      const [{ used }] = await tx.select({ used: count() }).from(jobs).where(and(
        eq(jobs.accountId, identity.accountId), eq(jobs.month, month),
        sql`(${jobs.state} <> 'closed' or ${jobs.dispatched})`,
      ))
      const remainingJobs = Math.max(0, entitlement.monthlyJobs - used)
      return { entitled: true, remainingJobs, monthlyJobs: entitlement.monthlyJobs }
    })
  }

  reserve(identity: Identity, budget: Budget) {
    return this.locked(async (tx, now) => {
      const [entitlement] = await tx.select().from(entitlements).where(eq(entitlements.accountId, identity.accountId))
      if (!entitlement?.enabled || entitlement.deviceHash !== identity.deviceHash) {
        throw new BudgetError('entitlement_required', 403)
      }

      const month = now.toISOString().slice(0, 7)
      const [{ used }] = await tx.select({ used: count() }).from(jobs).where(and(
        eq(jobs.accountId, identity.accountId), eq(jobs.month, month),
        sql`(${jobs.state} <> 'closed' or ${jobs.dispatched})`,
      ))
      const remainingJobs = Math.max(0, entitlement.monthlyJobs - used)
      const estimate = cost(this.rate, budget.maxInput, budget.maxOutput) * budget.maxAttempts
        + cost(this.rate, 0, 0, budget.ocrPages)
      const details = { estimatedMicroUsd: estimate, remainingJobs }
      const [previous] = await tx.select().from(jobs).where(this.jobFilter(identity, budget.jobId))
      if (previous) {
        if (previous.state === 'closed' || previous.estimate !== estimate || previous.rateVersion !== this.rate.version
          || previous.maxInput !== budget.maxInput || previous.maxOutput !== budget.maxOutput
          || previous.maxAttempts !== budget.maxAttempts) throw new BudgetError('job_conflict', 409, details)
        return details
      }
      if (!remainingJobs) throw new BudgetError('monthly_allowance_exhausted', 402, details)
      if (estimate > this.jobCap) throw new BudgetError('job_budget_exceeded', 402, details)

      const [global] = await tx.select({
        committed: sql<string>`coalesce(sum(case when ${jobs.state} = 'closed' then ${jobs.spent}
          else greatest(${jobs.estimate}, ${jobs.spent}) end), 0)`,
      }).from(jobs).where(eq(jobs.month, month))
      if (Number(global.committed) + estimate > this.globalCap) {
        throw new BudgetError('global_budget_exceeded', 402, details)
      }
      await tx.insert(jobs).values({
        accountId: identity.accountId, jobId: budget.jobId, month, estimate,
        state: 'reserved', rateVersion: this.rate.version, model: this.rate.model,
        maxAttempts: budget.maxAttempts, maxInput: budget.maxInput, maxOutput: budget.maxOutput,
        expiresAt: new Date(now.getTime() + 30 * 60_000),
      })
      return { ...details, remainingJobs: remainingJobs - 1 }
    })
  }

  claim(identity: Identity, jobId: string, attemptId: string, model: string, input: number, output: number, ocr = false) {
    return this.locked(async (tx, now) => {
      const [entitlement] = await tx.select().from(entitlements).where(eq(entitlements.accountId, identity.accountId))
      if (!entitlement?.enabled || entitlement.deviceHash !== identity.deviceHash) {
        throw new BudgetError('entitlement_required', 403)
      }
      const filter = this.jobFilter(identity, jobId)
      const [job] = await tx.select().from(jobs).where(filter)
      if (!job || job.state === 'closed' || job.expiresAt <= now) throw new BudgetError('reservation_required', 409)
      const prior = await tx.select().from(attempts).where(and(
        eq(attempts.accountId, identity.accountId), eq(attempts.jobId, jobId),
      ))
      if (prior.some((attempt) => attempt.attemptId === attemptId)) throw new BudgetError('attempt_already_claimed', 409)
      const ceiling = cost(this.rate, input, output, ocr ? 1 : 0)
      if (prior.some((attempt) => attempt.spent === null) || job.rateVersion !== this.rate.version
        || ocr !== (job.maxInput === 0 && job.maxOutput === 0)
        || model !== job.model || input > job.maxInput || output > job.maxOutput
        || prior.length >= job.maxAttempts || job.spent + ceiling > job.estimate) {
        throw new BudgetError('attempt_budget_exceeded', 402)
      }
      await tx.insert(attempts).values({ accountId: identity.accountId, jobId, attemptId, ceiling })
      await tx.update(jobs).set({ dispatched: true, spent: job.spent + ceiling }).where(filter)
      return ceiling
    })
  }

  settle(identity: Identity, jobId: string, attemptId: string, actual: number) {
    return this.locked(async (tx) => {
      const filter = and(eq(attempts.accountId, identity.accountId), eq(attempts.jobId, jobId),
        eq(attempts.attemptId, attemptId))
      const [attempt] = await tx.select().from(attempts).where(filter)
      if (!attempt || attempt.spent !== null) return
      await tx.update(attempts).set({ spent: actual }).where(filter)
      await tx.update(jobs).set({ spent: sql`${jobs.spent} - ${attempt.ceiling} + ${actual}` })
        .where(this.jobFilter(identity, jobId))
    })
  }

  close(identity: Identity, jobId: string) {
    return this.locked(async (tx) => {
      const [entitlement] = await tx.select().from(entitlements).where(eq(entitlements.accountId, identity.accountId))
      if (!entitlement?.enabled || entitlement.deviceHash !== identity.deviceHash) {
        throw new BudgetError('entitlement_required', 403)
      }
      await tx.update(jobs).set({ state: 'closed' }).where(this.jobFilter(identity, jobId))
    })
  }

  private jobFilter(identity: Identity, jobId: Job['jobId']) {
    return and(eq(jobs.accountId, identity.accountId), eq(jobs.jobId, jobId))
  }
}
