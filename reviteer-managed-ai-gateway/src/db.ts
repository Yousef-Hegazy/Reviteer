import { Pool } from 'pg'

/**
 * One connection per request, shared by Better Auth and the ledger. Hyperdrive pools upstream, so the Worker
 * keeps exactly one client connection and must never hold two at once (auth runs first, then the ledger).
 */
export function openRequestPool(connectionString: string) {
  return new Pool({ connectionString, max: 1, connectionTimeoutMillis: 5000 })
}
