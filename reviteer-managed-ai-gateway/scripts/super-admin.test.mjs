import assert from 'node:assert/strict'
import test from 'node:test'
import { isSuperAdminEmail, resolveLiveDeepSeekKey } from '../src/super-admin.ts'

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

test('resolveLiveDeepSeekKey returns key in both local dev and production when live is enabled', () => {
  assert.equal(resolveLiveDeepSeekKey({ MANAGED_AI_LIVE_ENABLED: '1', DEEPSEEK_API_KEY: 'sk-test' }), 'sk-test')
  assert.equal(resolveLiveDeepSeekKey({ MANAGED_AI_LIVE_ENABLED: '0', DEEPSEEK_API_KEY: 'sk-test' }), undefined)
  assert.equal(resolveLiveDeepSeekKey({ MANAGED_AI_LIVE_ENABLED: '1', DEEPSEEK_API_KEY: '' }), undefined)
})
