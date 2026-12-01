import type {
  IpcRequestEnvelope,
  IpcResponseEnvelope,
  PongResponse,
} from '@/shared/contracts/generated';

declare global {
  interface External {
    sendMessage?: (message: string) => void;
    receiveMessage?: (callback: (message: string) => void) => void;
  }
}

type PendingRequest = {
  resolve: (value: IpcResponseEnvelope) => void;
  reject: (reason: Error) => void;
  timer: ReturnType<typeof setTimeout>;
};

export type IpcEventListener = (envelope: IpcResponseEnvelope) => void;

const DEFAULT_TIMEOUT_MS = 10_000;

class PhotinoBridge {
  private pending = new Map<string, PendingRequest>();
  private listeners = new Set<IpcEventListener>();
  private initialized = false;
  private sequence = 0;

  public init(): void {
    if (this.initialized || typeof window === 'undefined') {
      return;
    }

    if (window.external && typeof window.external.receiveMessage === 'function') {
      window.external.receiveMessage((rawMessage: string) => {
        this.handleIncomingMessage(rawMessage);
      });
      this.initialized = true;
    }
  }

  public subscribe(listener: IpcEventListener): () => void {
    this.listeners.add(listener);
    return () => {
      this.listeners.delete(listener);
    };
  }

  public handleIncomingMessage(rawMessage: string): void {
    let envelope: IpcResponseEnvelope;
    try {
      envelope = JSON.parse(rawMessage) as IpcResponseEnvelope;
    } catch {
      return;
    }

    const pending = this.pending.get(envelope.id);
    if (pending) {
      clearTimeout(pending.timer);
      this.pending.delete(envelope.id);
      pending.resolve(envelope);
      return;
    }

    for (const listener of this.listeners) {
      listener(envelope);
    }
  }

  public async invoke<TResponse = unknown>(
    method: string,
    payload?: unknown,
    timeoutMs = DEFAULT_TIMEOUT_MS,
    signal?: AbortSignal,
  ): Promise<TResponse> {
    this.init();

    if (signal?.aborted) {
      const abortError = new Error(`IPC request '${method}' was aborted.`);
      abortError.name = 'AbortError';
      throw abortError;
    }

    const id = `req-${++this.sequence}-${Date.now()}`;
    const request: IpcRequestEnvelope = {
      id,
      method,
      payloadJson: payload === undefined ? null : JSON.stringify(payload),
    };

    const sendMessage = typeof window !== 'undefined' ? window.external?.sendMessage : undefined;
    if (typeof sendMessage !== 'function') {
      return this.mockFallback<TResponse>(method);
    }

    const response = await new Promise<IpcResponseEnvelope>((resolve, reject) => {
      const cleanup = () => {
        signal?.removeEventListener('abort', onAbort);
      };
      const onAbort = () => {
        clearTimeout(timer);
        this.pending.delete(id);
        cleanup();
        const abortError = new Error(`IPC request '${method}' was aborted.`);
        abortError.name = 'AbortError';
        reject(abortError);
      };
      const timer = setTimeout(() => {
        this.pending.delete(id);
        cleanup();
        reject(new Error(`IPC request '${method}' timed out after ${timeoutMs}ms.`));
      }, timeoutMs);

      signal?.addEventListener('abort', onAbort, { once: true });
      this.pending.set(id, {
        resolve: (value) => {
          cleanup();
          resolve(value);
        },
        reject: (reason) => {
          cleanup();
          reject(reason);
        },
        timer,
      });
      sendMessage.call(window.external, JSON.stringify(request));
    });

    if (!response.ok) {
      throw new Error(response.error ?? `IPC method '${method}' failed.`);
    }

    if (!response.payloadJson) {
      return undefined as TResponse;
    }

    return JSON.parse(response.payloadJson) as TResponse;
  }

  private async mockFallback<TResponse>(method: string): Promise<TResponse> {
    if (method === 'ping') {
      const mockPong: PongResponse = {
        status: 'ok (browser-mock)',
        serverTimestampUtc: new Date().toISOString(),
        version: '0.1.0-mock',
      };
      return mockPong as TResponse;
    }

    throw new Error(`No browser mock registered for IPC method '${method}'.`);
  }
}

export function isNativeHost(): boolean {
  return typeof window !== 'undefined' && typeof window.external?.sendMessage === 'function';
}

export const photinoBridge = new PhotinoBridge();
