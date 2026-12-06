import type { MiddlewareHandler } from 'hono'

/** Subset of the Cloudflare Workers Rate Limiting binding. */
export type RateLimiter = { limit(options: { key: string }): Promise<{ success: boolean }> }

/** Per-IP admission check that runs before any body parsing, auth or database work. */
export function rateLimitGuard<E extends { Bindings: object }>(
  pick: (env: E['Bindings']) => RateLimiter | undefined,
  scope: string,
): MiddlewareHandler<E> {
  return async (c, next) => {
    const limiter = pick(c.env ?? {})
    if (limiter) {
      const ip = c.req.header('CF-Connecting-IP') ?? 'unknown'
      const { success } = await limiter.limit({ key: `${scope}:${ip}` })
      if (!success) {
        c.header('Retry-After', '60')
        return c.json({ reason: 'rate_limited' }, 429)
      }
    }
    await next()
  }
}

// Better Auth signed bearer tokens are `<token>.<signature>` (URL-encoded). Anything else cannot be a session, so it
// is refused before a database connection is opened.
const bearerShape = /^Bearer [A-Za-z0-9._~%+=-]{16,1024}$/

export function isPlausibleBearer(header: string | undefined): header is string {
  return header !== undefined && bearerShape.test(header) && header.includes('.')
}
