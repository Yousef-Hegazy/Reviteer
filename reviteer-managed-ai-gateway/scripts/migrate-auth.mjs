import { betterAuth } from 'better-auth'
import { getMigrations } from 'better-auth/db/migration'
import { bearer } from 'better-auth/plugins'
import pg from 'pg'

const { DATABASE_URL, BETTER_AUTH_URL, BETTER_AUTH_SECRET } = process.env
if (!DATABASE_URL || !BETTER_AUTH_URL || !BETTER_AUTH_SECRET) {
  throw new Error('Set DATABASE_URL, BETTER_AUTH_URL and BETTER_AUTH_SECRET')
}
const pool = new pg.Pool({ connectionString: DATABASE_URL })
try {
  const auth = betterAuth({
    database: pool,
    baseURL: BETTER_AUTH_URL,
    secret: BETTER_AUTH_SECRET,
    plugins: [bearer({ requireSignature: true })],
  })
  const { runMigrations } = await getMigrations(auth.options)
  await runMigrations()
} finally {
  await pool.end()
}
