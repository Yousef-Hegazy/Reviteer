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

export function providerPayload(body: Record<string, unknown>, model: string, output: number) {
  if (body.model !== model || !Array.isArray(body.messages) || !body.messages.length
    || (body.tools !== undefined && (!Array.isArray(body.tools)
      || body.tools.length > 32 || body.tools.some((tool) => !tool || tool.type !== 'function')))) {
    throw new BudgetError('invalid_chat_request', 400)
  }
  if (body.toolChoice !== undefined && typeof body.toolChoice !== 'string'
    && (body.toolChoice === null || typeof body.toolChoice !== 'object')) {
    throw new BudgetError('invalid_chat_request', 400)
  }
  return {
    model,
    messages: body.messages,
    tools: body.tools,
    tool_choice: body.toolChoice,
    max_tokens: output,
    response_format: { type: body.responseFormat === 'json_object' ? 'json_object' : 'text' },
    stream: false,
  }
}
