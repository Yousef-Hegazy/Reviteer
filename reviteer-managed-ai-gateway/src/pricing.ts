export type Rate = {
  version: string
  model: string
  input: number
  cachedInput?: number
  output: number
  ocr: number
}

export const MAX_JOB_MICRO_USD = 50_000
export const MAX_GLOBAL_MICRO_USD = 100_000
export const MANAGED_JOB_POLICY = 'managed-job-v1'

const inputTokenBytes = 3
const estimateSafetyFactor = 1.25

export function cost(rate: Rate, input: number, output: number, pages = 0, cachedInput = 0) {
  const inputCost = (input - cachedInput) * rate.input + cachedInput * (rate.cachedInput ?? rate.input)
  return Math.ceil((inputCost + output * rate.output) / 1_000_000) + pages * rate.ocr
}

export function estimateInputTokens(serializedPayloadBytes: number) {
  if (!Number.isSafeInteger(serializedPayloadBytes) || serializedPayloadBytes < 0) {
    throw new Error('Invalid serialized provider payload size')
  }
  return Math.max(1, Math.ceil(serializedPayloadBytes / inputTokenBytes))
}

export function attemptCeiling(rate: Rate, input: number, output: number) {
  return Math.ceil(cost(rate, input, output) * estimateSafetyFactor)
}

/** `modelOverride` (MANAGED_AI_MODEL) swaps the model without touching prices; it is folded into the version so a job never mixes models. */
export function readRate(raw: string | undefined, modelOverride?: string): Rate | undefined {
  if (!raw) return
  const rate = JSON.parse(raw) as Rate
  if (typeof rate.version !== 'string' || !rate.version.trim() || rate.version.length > 64
    || typeof rate.model !== 'string' || !rate.model.trim() || rate.model.length > 128 || ![rate.input, rate.output, rate.ocr].every(
    (value) => Number.isSafeInteger(value) && value > 0 && value <= 1_000_000_000,
  ) || (rate.cachedInput !== undefined && (!Number.isSafeInteger(rate.cachedInput)
    || rate.cachedInput < 0 || rate.cachedInput > rate.input))) throw new Error('Invalid managed AI rate table')
  const model = modelOverride?.trim()
  if (!model || model === rate.model) return rate
  const version = `${rate.version}+${model}`
  if (model.length > 128 || version.length > 64 || /[\s\u0000-\u001f]/.test(model)) throw new Error('Invalid managed AI model')
  return { ...rate, model, version }
}
