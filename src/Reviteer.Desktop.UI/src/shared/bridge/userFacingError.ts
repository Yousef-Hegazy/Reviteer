import { IpcTimeoutError } from '@/shared/bridge/photinoBridge';

export interface UserFacingError {
  /** Localized, safe to show on screen. */
  message: string;
  /** Raw technical text; show only behind a "Details" disclosure. Null when there is none. */
  detail: string | null;
}

type TranslateKey = (key: string) => string;

function rawErrorDetail(error: unknown): string | null {
  const text = typeof error === 'string' ? error : error instanceof Error ? error.message : '';
  const trimmed = text.trim();
  return trimmed.length > 0 ? trimmed : null;
}

/**
 * Maps a thrown value (IPC error, worker error string, ...) to a localized message.
 * Raw technical text never becomes the visible message; it is returned separately as `detail`.
 */
export function describeUserFacingError(
  error: unknown,
  fallbackKey: string,
  t: TranslateKey,
): UserFacingError {
  const detail = rawErrorDetail(error);
  if (error instanceof IpcTimeoutError) {
    return { message: t('errors.ipcTimeout'), detail };
  }
  return { message: t(fallbackKey), detail };
}
