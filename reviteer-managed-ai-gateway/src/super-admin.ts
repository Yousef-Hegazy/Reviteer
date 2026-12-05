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

export function resolveLiveDeepSeekKey(env: {
  MANAGED_AI_LIVE_ENABLED?: string
  DEEPSEEK_API_KEY?: string
}): string | undefined {
  const key = env.DEEPSEEK_API_KEY?.trim()
  return env.MANAGED_AI_LIVE_ENABLED === '1' && key ? key : undefined
}
