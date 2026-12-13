import assert from 'node:assert/strict'
import test from 'node:test'
import { readRate } from '../src/pricing.ts'

const raw = JSON.stringify({ version: 'v1', model: 'deepseek-chat', input: 1000, output: 2000, ocr: 5 })

test('no override keeps the configured model and version', () => {
  assert.deepEqual(readRate(raw, undefined)?.model, 'deepseek-chat')
  assert.equal(readRate(raw, '  ')?.version, 'v1')
})

test('MANAGED_AI_MODEL swaps the model, keeps prices and folds the model into the version', () => {
  const rate = readRate(raw, 'deepseek-v4-flash')
  assert.equal(rate?.model, 'deepseek-v4-flash')
  assert.equal(rate?.version, 'v1+deepseek-v4-flash')
  assert.equal(rate?.input, 1000)
})

test('an invalid model override is rejected', () => {
  assert.throws(() => readRate(raw, 'bad model'), /Invalid managed AI model/)
  assert.throws(() => readRate(raw, 'x'.repeat(129)), /Invalid managed AI model/)
})
