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
