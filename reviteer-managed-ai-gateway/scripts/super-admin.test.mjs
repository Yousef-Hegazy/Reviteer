import assert from 'node:assert/strict'
import test from 'node:test'
import { isSuperAdminEmail, mockChatCompletion } from '../src/super-admin.ts'

test('isSuperAdminEmail matches configured email case-insensitively with whitespace', () => {
  const configured = ' admin@example.com , YousefAshraf14725@gmail.com '
  assert.equal(isSuperAdminEmail(configured, 'yousefashraf14725@gmail.com'), true)
  assert.equal(isSuperAdminEmail(configured, 'YOUSEFASHRAF14725@GMAIL.COM'), true)
  assert.equal(isSuperAdminEmail(configured, 'admin@example.com'), true)
})

test('isSuperAdminEmail rejects non-admin or missing email/env', () => {
  assert.equal(isSuperAdminEmail('yousefashraf14725@gmail.com', 'other@gmail.com'), false)
  assert.equal(isSuperAdminEmail(undefined, 'yousefashraf14725@gmail.com'), false)
  assert.equal(isSuperAdminEmail('', 'yousefashraf14725@gmail.com'), false)
  assert.equal(isSuperAdminEmail('yousefashraf14725@gmail.com', undefined), false)
  assert.equal(isSuperAdminEmail('yousefashraf14725@gmail.com', '') , false)
})

test('mockChatCompletion returns valid ConversionQuestionBatch JSON for json_object', () => {
  const jsonResult = mockChatCompletion({ response_format: { type: 'json_object' } }, 12)
  assert.deepEqual(JSON.parse(jsonResult.content), { version: 1, questions: [] })

  const textResult = mockChatCompletion({ response_format: { type: 'text' } }, 12)
  assert.equal(textResult.content, 'Local mock response')
})
