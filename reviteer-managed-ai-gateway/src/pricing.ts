export type Rate = {
  version: string
  model: string
  input: number
  cachedInput?: number
  output: number
  ocr: number
}

export function cost(rate: Rate, input: number, output: number, pages = 0, cachedInput = 0) {
  const inputCost = (input - cachedInput) * rate.input + cachedInput * (rate.cachedInput ?? rate.input)
  return Math.ceil((inputCost + output * rate.output) / 1_000_000) + pages * rate.ocr
}

export function readRate(raw: string | undefined): Rate | undefined {
  if (!raw) return
  const rate = JSON.parse(raw) as Rate
  if (!rate.version || !rate.model || ![rate.input, rate.output, rate.ocr].every(
    (value) => Number.isSafeInteger(value) && value > 0 && value <= 1_000_000_000,
  ) || (rate.cachedInput !== undefined && (!Number.isSafeInteger(rate.cachedInput)
    || rate.cachedInput < 0 || rate.cachedInput > rate.input))) throw new Error('Invalid managed AI rate table')
  return rate
}
