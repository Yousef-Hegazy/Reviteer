import { BudgetError } from './ledger'

const pngSignature = [137, 80, 78, 71, 13, 10, 26, 10]

export function decodePage(body: Record<string, unknown>): Uint8Array<ArrayBuffer> {
  if (body.cloudConsent !== true || typeof body.pageImage !== 'string' || body.pageImage.length > 5_592_408) {
    throw new BudgetError('invalid_ocr_request', 400)
  }
  let image: Uint8Array<ArrayBuffer>
  try {
    image = Uint8Array.from(atob(body.pageImage), (value) => value.charCodeAt(0))
  } catch {
    throw new BudgetError('invalid_ocr_image', 400)
  }
  if (image.length < 24 || image.length > 4_194_304 || !pngSignature.every((value, index) => image[index] === value)) {
    throw new BudgetError('invalid_ocr_image', 400)
  }
  return image
}

export async function recognizePage(key: string, image: Uint8Array<ArrayBuffer>) {
  const form = new FormData()
  form.set('purpose', 'text_recognition')
  form.set('file', new Blob([image], { type: 'image/png' }), 'page.png')
  const response = await fetch('https://api.deepseek.com/v1/tools/ocr', {
    method: 'POST', redirect: 'error', signal: AbortSignal.timeout(185_000),
    headers: { Authorization: `Bearer ${key}` }, body: form,
  })
  if (!response.ok) {
    await response.body?.cancel()
    throw new Error('OCR provider rejected the request')
  }
  // Leading keepalive newlines and OCR output are handled as one bounded JSON result.
  if (!response.body) throw new Error('OCR result is missing')
  const reader = response.body.getReader()
  const decoder = new TextDecoder()
  let size = 0
  let data = ''
  try {
    for (;;) {
      const { done, value } = await reader.read()
      if (done) break
      size += value.byteLength
      if (size > 1_048_576) throw new Error('OCR result exceeds the response limit')
      data += decoder.decode(value, { stream: true })
    }
    data += decoder.decode()
  } finally {
    await reader.cancel()
    reader.releaseLock()
  }
  const result = JSON.parse(data) as {
    page_count?: number
    pages?: { index?: number; text?: string; finish_reason?: string }[]
  }
  const page = result.pages?.[0]
  if (result.page_count !== 1 || result.pages?.length !== 1 ||
      page?.index !== 0 || page.finish_reason !== 'stop' || typeof page.text !== 'string') {
    throw new Error('OCR provider returned incomplete output')
  }
  return { text: page.text.replace(/<｜box｜>[^\n]*?<｜\/box｜>/g, '').replace(/<｜\/?ref｜>/g, '') }
}
