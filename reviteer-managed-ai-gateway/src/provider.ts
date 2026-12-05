import { BudgetError } from './ledger'

type Completion = {
  content: string | null
  finishReason: string
  toolCalls?: unknown[]
  usage: { promptTokens: number; completionTokens: number; cachedPromptTokens: number }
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
    const detail = await response.text().catch(() => '')
    console.error('deepseek_upstream_error', { status: response.status, detail: detail.slice(0, 300) })
    throw new Error(`Provider rejected the request (${response.status})`)
  }
  const result = await response.json() as {
    choices?: { message?: { content?: string | null; tool_calls?: unknown[] }; finish_reason?: string }[]
    usage?: { prompt_tokens?: number; completion_tokens?: number; prompt_cache_hit_tokens?: number }
  }
  const choice = result.choices?.[0]
  const prompt = result.usage?.prompt_tokens
  const output = result.usage?.completion_tokens
  const cached = result.usage?.prompt_cache_hit_tokens ?? 0
  if (!choice?.message || !choice.finish_reason || typeof prompt !== 'number' || typeof output !== 'number'
    || ![prompt, output, cached].every((value) => Number.isSafeInteger(value) && value >= 0 && value <= 1_000_000)
    || cached > prompt) throw new Error('Provider returned incomplete usage')
  return {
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
  return {
    model,
    messages: body.messages,
    tools: body.tools,
    max_tokens: output,
    response_format: { type: body.responseFormat === 'json_object' ? 'json_object' : 'text' },
    stream: false,
  }
}
