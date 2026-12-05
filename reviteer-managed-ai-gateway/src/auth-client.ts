import { createAuthClient } from 'better-auth/client'

export function createGatewayAuthClient(baseURL: string, fetchImplementation?: typeof fetch) {
  return createAuthClient({
    baseURL,
    fetchOptions: { customFetchImpl: fetchImplementation },
  })
}
