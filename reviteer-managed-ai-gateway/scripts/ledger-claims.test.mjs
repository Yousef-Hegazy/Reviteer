import assert from 'node:assert/strict'
import test from 'node:test'
import { randomUUID } from 'node:crypto'
import { Client } from 'pg'
import { Ledger, STALE_CLAIM_MS } from '../src/ledger.ts'

const rate = { version: 'ledger-test-v1', model: 'deepseek-chat', input: 1_000_000, output: 2_000_000, ocr: 225 }
const budget = (jobId) => ({ jobId, policy: 'managed-job-v1', maxInput: 128_000, maxOutput: 1_024, maxAttempts: 3, ocrPages: 0 })
const blockedAfter = (ms) => new Promise((resolve) => setTimeout(() => resolve('blocked'), ms))

async function withLedger(run) {
  assert.ok(process.env.DATABASE_URL, 'DATABASE_URL must point to isolated local Postgres')
  const client = new Client({ connectionString: process.env.DATABASE_URL })
  await client.connect()
  const accountId = `ledger-${randomUUID()}`
  const identity = { accountId, deviceHash: 'd'.repeat(64) }
  let clock = new Date()
  const ledger = new Ledger(client, rate, 50_000, 100_000, () => clock)
  await client.query('insert into managed_entitlements values ($1, $2, true, 5)', [accountId, identity.deviceHash])
  try {
    await run({ ledger, identity, advance: (ms) => { clock = new Date(clock.getTime() + ms) } })
  } finally {
    await client.query('delete from managed_attempts where "accountId" = $1', [accountId])
    await client.query('delete from managed_jobs where "accountId" = $1', [accountId])
    await client.query('delete from managed_entitlements where "accountId" = $1', [accountId])
    await client.end()
  }
}

test('an unsettled claim is settled at its ceiling once stale so the job can be retried', async () => {
  await withLedger(async ({ ledger, identity, advance }) => {
    const job = budget(`stale-${randomUUID()}`)
    await ledger.reserve(identity, job)
    const ceiling = await ledger.claim(identity, job.jobId, 'a1', rate.version, rate.model, 1_000, 256)
    await assert.rejects(ledger.claim(identity, job.jobId, 'a2', rate.version, rate.model, 1_000, 256),
      (error) => error.reason === 'provider_usage_unconfirmed')

    advance(STALE_CLAIM_MS + 1_000)
    await ledger.reserve(identity, job) // the reservation lapsed too; reopen it
    assert.ok(await ledger.claim(identity, job.jobId, 'a2', rate.version, rate.model, 1_000, 256) > 0)
    const settled = await ledger.settle(identity, job.jobId, 'a1', 0)
    assert.deepEqual([settled.status, settled.microUsd, settled.replayed], ['settled', ceiling, true])
  })
})

test('a closed job releases its reservation and a new job id can be reserved after cancel', async () => {
  await withLedger(async ({ ledger, identity }) => {
    const first = budget(`cancel-${randomUUID()}`)
    await ledger.reserve(identity, first)
    assert.equal((await ledger.status(identity)).remainingJobs, 4)
    await ledger.close(identity, first.jobId)
    assert.equal((await ledger.status(identity)).remainingJobs, 5)
    await assert.rejects(ledger.reserve(identity, first), (error) => error.reason === 'job_conflict')
    await ledger.reserve(identity, budget(`${first.jobId}-r1`))
    assert.equal((await ledger.status(identity)).remainingJobs, 4)
  })
})

test('status and quote do not wait on the ledger locks', async () => {
  await withLedger(async ({ ledger, identity }) => {
    const blocker = new Client({ connectionString: process.env.DATABASE_URL })
    await blocker.connect()
    try {
      await blocker.query('begin')
      await blocker.query('select pg_advisory_xact_lock(1447310593)')
      await blocker.query('select pg_advisory_xact_lock(hashtextextended($1, 0))', [identity.accountId])
      const status = await Promise.race([ledger.status(identity), blockedAfter(2_000)])
      assert.notEqual(status, 'blocked')
      assert.equal(status.entitled, true)
      assert.notEqual(await Promise.race([ledger.quote(identity, budget(`q-${randomUUID()}`)), blockedAfter(2_000)]), 'blocked')
    } finally {
      await blocker.query('rollback')
      await blocker.end()
    }
  })
})
