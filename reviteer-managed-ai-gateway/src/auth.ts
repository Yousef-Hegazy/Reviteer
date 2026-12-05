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
