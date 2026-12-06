import { createHmac, randomBytes, timingSafeEqual } from 'node:crypto'

/**
 * Server-issued device enrollment. The hardware hash alone is client-asserted and can be copied, so an enrolled
 * entitlement also holds a random key issued once by POST /v1/ai/enroll. The desktop stores it with DPAPI and
 * sends `X-Reviteer-Device-Proof: <unix-seconds>.<hex hmac-sha256(key, "<unix-seconds>.<hash>.<operation>")>`.
 */
export type DeviceProof = { timestamp: number; mac: string; message: string }

const MAX_SKEW_SECONDS = 300
const proofShape = /^(\d{10})\.([a-f0-9]{64})$/

export function issueDeviceKey() {
  return randomBytes(32).toString('hex')
}

export function parseDeviceProof(header: string | undefined, deviceHash: string, operation: string): DeviceProof | undefined {
  const match = header ? proofShape.exec(header) : null
  if (!match) return undefined
  return { timestamp: Number(match[1]), mac: match[2], message: `${match[1]}.${deviceHash}.${operation}` }
}

/** Unenrolled entitlements keep the legacy hash-only check unless the Worker requires proofs. */
export function deviceProofAccepted(
  deviceKey: string | null, proof: DeviceProof | undefined, requireProof: boolean, now: Date,
) {
  if (!deviceKey) return !requireProof
  if (!proof || Math.abs(now.getTime() / 1000 - proof.timestamp) > MAX_SKEW_SECONDS) return false
  const expected = createHmac('sha256', deviceKey).update(proof.message).digest()
  return timingSafeEqual(expected, Buffer.from(proof.mac, 'hex'))
}

export function signDeviceProof(deviceKey: string, deviceHash: string, operation: string, timestamp: number) {
  const mac = createHmac('sha256', deviceKey).update(`${timestamp}.${deviceHash}.${operation}`).digest('hex')
  return `${timestamp}.${mac}`
}
