import { boolean, index, integer, pgTable, primaryKey, text, timestamp } from 'drizzle-orm/pg-core'

export const entitlements = pgTable('managed_entitlements', {
  accountId: text().primaryKey(),
  deviceHash: text().notNull(),
  // Issued once by POST /v1/ai/enroll; later requests must carry an HMAC proof made with it.
  deviceKey: text(),
  enabled: boolean().notNull().default(false),
  monthlyJobs: integer().notNull(),
})

export const jobs = pgTable('managed_jobs', {
  accountId: text().notNull().references(() => entitlements.accountId),
  jobId: text().notNull(),
  month: text().notNull(),
  state: text().notNull(),
  rateVersion: text().notNull(),
  model: text().notNull(),
  estimate: integer().notNull(),
  spent: integer().notNull().default(0),
  dispatched: boolean().notNull().default(false),
  maxAttempts: integer().notNull(),
  maxInput: integer().notNull(),
  maxOutput: integer().notNull(),
  expiresAt: timestamp({ withTimezone: true }).notNull(),
}, (table) => [
  primaryKey({ columns: [table.accountId, table.jobId] }),
  index('managed_jobs_month').on(table.month),
  index('managed_jobs_expires_at').on(table.expiresAt),
])

export const attempts = pgTable('managed_attempts', {
  accountId: text().notNull(),
  jobId: text().notNull(),
  attemptId: text().notNull(),
  ceiling: integer().notNull(),
  spent: integer(),
  claimedAt: timestamp({ withTimezone: true }).notNull().defaultNow(),
}, (table) => [primaryKey({ columns: [table.accountId, table.jobId, table.attemptId] })])
