export function isSuperAdminEmail(configured: string | undefined, email: string | undefined | null): boolean {
  if (!configured || !email) return false
  const normalized = email.trim().toLowerCase()
  if (!normalized) return false
  return configured
    .split(',')
    .map((entry) => entry.trim().toLowerCase())
    .filter(Boolean)
    .includes(normalized)
}

export function mockChatCompletion(outbound: { response_format?: { type?: string } }, input: number) {
  const content = outbound.response_format?.type === 'json_object'
    ? JSON.stringify({ version: 1, questions: [] })
    : 'Local mock response'
  return {
    content,
    finishReason: 'stop',
    usage: { promptTokens: Math.min(input, 8), completionTokens: 1, cachedPromptTokens: 0 },
  }
}

export function isDevMockEnabled(env: {
  MANAGED_AI_DEV_MOCK?: string
  BETTER_AUTH_URL?: string
  HYPERDRIVE?: unknown
}): boolean {
  return env.MANAGED_AI_DEV_MOCK === '1'
    && new URL(env.BETTER_AUTH_URL ?? 'https://invalid.invalid').hostname === '127.0.0.1'
    && !env.HYPERDRIVE
}
