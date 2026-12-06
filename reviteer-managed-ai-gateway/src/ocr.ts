import { BudgetError } from './ledger'

const pngSignature = [137, 80, 78, 71, 13, 10, 26, 10]
const MAX_IMAGE_BYTES = 4_194_304
const MAX_BASE64_CHARS = 5_592_408
// Base64 of the first 7 signature bytes (iVBORw0KGg); the eleventh character depends on the next byte.
const PNG_BASE64_PREFIX = 'iVBORw0KGg'

type Base64Decoder = { fromBase64?: (value: string) => Uint8Array<ArrayBuffer> }

function decodeBase64(value: string): Uint8Array<ArrayBuffer> {
  // The native decoder runs outside JS and avoids a per-byte callback over multi-megabyte pages.
  const native = (Uint8Array as unknown as Base64Decoder).fromBase64
  if (native) return native.call(Uint8Array, value)
  const binary = atob(value)
  const bytes = new Uint8Array(binary.length)
  for (let index = 0; index < binary.length; index++) bytes[index] = binary.charCodeAt(index)
  return bytes
}

/** Cheap checks first, from the string alone, so oversized or non-PNG payloads cost no decoding CPU. */
export function decodePage(body: Record<string, unknown>): Uint8Array<ArrayBuffer> {
  const encoded = body.pageImage
  if (body.cloudConsent !== true || typeof encoded !== 'string' || encoded.length > MAX_BASE64_CHARS) {
    throw new BudgetError('invalid_ocr_request', 400)
  }
  const padding = encoded.endsWith('==') ? 2 : encoded.endsWith('=') ? 1 : 0
  const decodedLength = Math.floor(encoded.length * 3 / 4) - padding
  if (encoded.length % 4 !== 0 || decodedLength < 24 || decodedLength > MAX_IMAGE_BYTES
    || !encoded.startsWith(PNG_BASE64_PREFIX)) {
    throw new BudgetError('invalid_ocr_image', 400)
  }
  let image: Uint8Array<ArrayBuffer>
  try {
    image = decodeBase64(encoded)
  } catch {
    throw new BudgetError('invalid_ocr_image', 400)
  }
  if (image.length !== decodedLength || !pngSignature.every((value, index) => image[index] === value)) {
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
