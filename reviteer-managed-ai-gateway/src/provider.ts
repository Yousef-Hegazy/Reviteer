import { BudgetError } from './ledger'

type Completion = {
  model: string
  content: string | null
  finishReason: string
  toolCalls?: unknown[]
  usage: { promptTokens: number; completionTokens: number; cachedPromptTokens: number }
}

export class ProviderError extends Error {
  constructor(readonly reason: string, readonly retryable: boolean) {
    super(reason)
  }
}

export async function completeDeepSeek(key: string, payload: Record<string, unknown>): Promise<Completion> {
  const response = await fetch('https://api.deepseek.com/chat/completions', {
    method: 'POST',
    redirect: 'error',
    signal: AbortSignal.timeout(45_000),
    headers: { Authorization: `Bearer ${key}`, 'Content-Type': 'application/json' },
    body: JSON.stringify(payload),
  })
  if (!response.ok) {
    const retryable = response.status === 408 || response.status === 429 || response.status >= 500
    const reason = response.status === 401 || response.status === 403
      ? 'provider_auth_failed'
      : response.status === 429
        ? 'provider_rate_limited'
        : response.status >= 500 || response.status === 408
          ? 'provider_unavailable'
          : 'provider_request_failed'
    console.error('deepseek_upstream_error', { status: response.status, reason, retryable })
    throw new ProviderError(reason, retryable)
  }
  const result = await response.json() as {
    model?: string
    choices?: { message?: { content?: string | null; tool_calls?: unknown[] }; finish_reason?: string }[]
    usage?: { prompt_tokens?: number; completion_tokens?: number; prompt_cache_hit_tokens?: number }
  }
  const choice = result.choices?.[0]
  const model = result.model
  const prompt = result.usage?.prompt_tokens
  const output = result.usage?.completion_tokens
  const cached = result.usage?.prompt_cache_hit_tokens ?? 0
  if (typeof model !== 'string' || !model.trim() || model.length > 128
    || !choice?.message || !choice.finish_reason || typeof prompt !== 'number' || typeof output !== 'number'
    || ![prompt, output, cached].every((value) => Number.isSafeInteger(value) && value >= 0 && value <= 1_000_000)
    || cached > prompt) throw new ProviderError('provider_usage_unconfirmed', false)
  return {
    model,
    content: choice.message.content ?? null,
    finishReason: choice.finish_reason,
    toolCalls: choice.message.tool_calls,
    usage: { promptTokens: prompt, completionTokens: output, cachedPromptTokens: cached },
  }
}

const roles = new Set(['system', 'user', 'assistant', 'tool'])
const MAX_MESSAGES = 256
const MAX_TOOLS = 32
const MAX_TOOLS_BYTES = 65_536
const toolName = /^[a-zA-Z0-9_-]{1,64}$/

function isObject(value: unknown): value is Record<string, unknown> {
  return value !== null && typeof value === 'object' && !Array.isArray(value)
}

function invalidChat(): never {
  throw new BudgetError('invalid_chat_request', 400)
}

function validToolCall(call: unknown) {
  return isObject(call) && call.type === 'function' && typeof call.id === 'string' && call.id.length > 0
    && call.id.length <= 128 && isObject(call.function) && typeof call.function.name === 'string'
    && toolName.test(call.function.name) && typeof call.function.arguments === 'string'
}

/** Forwards only whitelisted fields of well-formed messages, so malformed requests never reach the paid provider. */
function sanitizeMessage(message: unknown) {
  if (!isObject(message) || typeof message.role !== 'string' || !roles.has(message.role)) invalidChat()
  const { role, content, tool_calls: toolCalls, tool_call_id: toolCallId } = message
  const hasCalls = toolCalls !== undefined
  if (hasCalls && (role !== 'assistant' || !Array.isArray(toolCalls) || !toolCalls.length
    || toolCalls.length > MAX_TOOLS || !toolCalls.every(validToolCall))) invalidChat()
  if (typeof content !== 'string' && !(content === null && role === 'assistant' && hasCalls)) invalidChat()
  if (role === 'tool' && (typeof toolCallId !== 'string' || !toolCallId || toolCallId.length > 128)) invalidChat()
  if (role !== 'tool' && toolCallId !== undefined) invalidChat()
  return {
    role,
    content,
    ...(hasCalls ? { tool_calls: toolCalls } : {}),
    ...(role === 'tool' ? { tool_call_id: toolCallId } : {}),
  }
}

function validTools(tools: unknown) {
  if (tools === undefined) return undefined
  if (!Array.isArray(tools) || tools.length > MAX_TOOLS
    || !tools.every((tool) => isObject(tool) && tool.type === 'function' && isObject(tool.function)
      && typeof tool.function.name === 'string' && toolName.test(tool.function.name))
    || new TextEncoder().encode(JSON.stringify(tools)).length > MAX_TOOLS_BYTES) invalidChat()
  return tools
}

export function providerPayload(body: Record<string, unknown>, model: string, output: number) {
  if (body.model !== model || !Array.isArray(body.messages) || !body.messages.length
    || body.messages.length > MAX_MESSAGES) invalidChat()
  const messages = body.messages.map(sanitizeMessage)
  const tools = validTools(body.tools)
  if (body.toolChoice !== undefined && typeof body.toolChoice !== 'string'
    && !isObject(body.toolChoice)) invalidChat()
  return {
    model,
    messages,
    tools,
    tool_choice: body.toolChoice,
    max_tokens: output,
    response_format: { type: body.responseFormat === 'json_object' ? 'json_object' : 'text' },
    stream: false,
  }
}
