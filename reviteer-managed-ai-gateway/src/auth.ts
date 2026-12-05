import { betterAuth } from 'better-auth'
import { bearer } from 'better-auth/plugins'
import { Pool } from 'pg'

export function createGatewayAuth(database: Pool, baseURL: string, secret: string, allowSignUp: boolean) {
  return betterAuth({
    database,
    baseURL,
    secret,
    emailAndPassword: { enabled: true, disableSignUp: !allowSignUp },
    session: { expiresIn: 60 * 60, disableSessionRefresh: true },
    plugins: [bearer({ requireSignature: true })],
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
