import { betterAuth } from 'better-auth'
import { bearer } from 'better-auth/plugins'
import { Pool } from 'pg'

/** Minimal Workers KV surface used for Better Auth secondary storage. */
export type AuthKv = {
  get(key: string): Promise<string | null>
  put(key: string, value: string, options?: { expirationTtl?: number }): Promise<void>
  delete(key: string): Promise<void>
}

/**
 * Better Auth rate-limit counters on Workers KV (custom rate-limit storage, so sessions stay in PostgreSQL). KV has
 * no atomic increment, so counters are best-effort across isolates; each window is still capped per IP and path.
 */
export function kvRateLimitStorage(kv: AuthKv, now: () => number = Date.now) {
  return {
    async consume(key: string, rule: { window: number; max: number }) {
      const storageKey = `rl:${key}`
      const stored = await kv.get(storageKey)
      const entry = stored ? JSON.parse(stored) as { count: number; resetAt: number } : null
      const current = entry && entry.resetAt > now() ? entry : { count: 0, resetAt: now() + rule.window * 1000 }
      current.count += 1
      await kv.put(storageKey, JSON.stringify(current),
        { expirationTtl: Math.max(60, Math.ceil((current.resetAt - now()) / 1000)) })
      const allowed = current.count <= rule.max
      return { allowed, retryAfter: allowed ? null : Math.max(1, Math.ceil((current.resetAt - now()) / 1000)) }
    },
  }
}

export function createGatewayAuth(
  database: Pool, baseURL: string, secret: string, allowSignUp: boolean, authKv?: AuthKv,
) {
  return betterAuth({
    database,
    baseURL,
    secret,
    emailAndPassword: { enabled: true, disableSignUp: !allowSignUp },
    session: { expiresIn: 60 * 60, disableSessionRefresh: true },
    plugins: [bearer({ requireSignature: true })],
    advanced: { ipAddress: { ipAddressHeaders: ['cf-connecting-ip'] } },
    ...(authKv ? {
      rateLimit: {
        enabled: true,
        customStorage: kvRateLimitStorage(authKv),
        window: 60,
        max: 60,
        customRules: {
          '/sign-in/email': { window: 60, max: 5 },
          '/sign-up/email': { window: 3600, max: 5 },
          '/get-session': { window: 60, max: 60 },
        },
      },
    } : {}),
  })
}

export function isDevelopmentLedgerBypassEnabled(
  environment: string | undefined,
  enabled: string | undefined,
  authBaseUrl: string | undefined,
) {
  if (environment !== 'development' || enabled !== '1' || !authBaseUrl) return false
  try {
    const hostname = new URL(authBaseUrl).hostname.toLowerCase()
    return hostname === '127.0.0.1' || hostname === 'localhost' || hostname === '[::1]'
  } catch {
    return false
  }
}
