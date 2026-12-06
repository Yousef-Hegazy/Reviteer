import type {
  GuidedIntentSnapshot,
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
  method: string;
  intentId?: string;
  resolve: (value: IpcResponseEnvelope) => void;
  reject: (reason: Error) => void;
  timer: ReturnType<typeof setTimeout>;
};

export type IpcEventListener = (envelope: IpcResponseEnvelope) => void;

const DEFAULT_TIMEOUT_MS = 10_000;

/** Thrown when the host does not answer an IPC request in time. Carries no user-facing copy. */
export class IpcTimeoutError extends Error {
  public readonly method: string;
  public readonly timeoutMs: number;

  constructor(method: string, timeoutMs: number) {
    super(`IPC request '${method}' timed out after ${timeoutMs}ms.`);
    this.name = 'IpcTimeoutError';
    this.method = method;
    this.timeoutMs = timeoutMs;
  }
}

class PhotinoBridge {
  private pending = new Map<string, PendingRequest>();
  private listeners = new Set<IpcEventListener>();
  private initialized = false;
  private sequence = 0;
  private guidedSnapshots = new Map<string, GuidedIntentSnapshot>();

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

    const progress = this.readGuidedProgress(envelope);
    if (progress && !this.rememberGuidedSnapshot(progress)) {
      return;
    }

    const pending = this.pending.get(envelope.id);
    if (pending) {
      clearTimeout(pending.timer);
      this.pending.delete(envelope.id);
      pending.resolve(this.reconcileGuidedResponse(envelope, pending.intentId));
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
    const requestPayload = this.prepareGuidedPayload(method, payload);
    const request: IpcRequestEnvelope = {
      id,
      method,
      payloadJson: requestPayload === undefined ? null : JSON.stringify(requestPayload),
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
        this.cancelGuidedOperation(method, requestPayload);
        const abortError = new Error(`IPC request '${method}' was aborted.`);
        abortError.name = 'AbortError';
        reject(abortError);
      };
      const timer = setTimeout(() => {
        this.pending.delete(id);
        cleanup();
        this.cancelGuidedOperation(method, requestPayload);
        reject(new IpcTimeoutError(method, timeoutMs));
      }, timeoutMs);

      signal?.addEventListener('abort', onAbort, { once: true });
      this.pending.set(id, {
        method,
        intentId: this.guidedIntentId(method, requestPayload),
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

  private prepareGuidedPayload(method: string, payload: unknown): unknown {
    if (method !== 'ai.guidedQuestions' || !this.isRecord(payload)) return payload;

    const operation = payload.operation;
    if (operation !== 'run' && operation !== 'answer') return payload;

    const command: Record<string, unknown> = { ...payload };
    if (typeof command.operationId !== 'string' || command.operationId.length === 0) {
      command.operationId = this.newOperationId();
    }
    if (operation === 'answer' && typeof command.cardRevision !== 'number' && typeof command.intentId === 'string') {
      const snapshot = this.guidedSnapshots.get(command.intentId);
      const questionId = command.questionId;
      const question = snapshot?.questions.find((record) => record.question.id === questionId);
      if (question) command.cardRevision = question.cardRevision;
    }
    return command;
  }

  private cancelGuidedOperation(method: string, payload: unknown): void {
    if (method !== 'ai.guidedQuestions' || !this.isRecord(payload) ||
      (payload.operation !== 'run' && payload.operation !== 'answer') ||
      typeof payload.intentId !== 'string' || typeof payload.operationId !== 'string') return;

    void this.invoke('ai.guidedQuestions', {
      operation: 'cancel',
      intentId: payload.intentId,
      operationId: payload.operationId,
    }, 10_000).catch(() => undefined);
  }

  private reconcileGuidedResponse(envelope: IpcResponseEnvelope, intentId?: string): IpcResponseEnvelope {
    if (!envelope.payloadJson || !intentId) return envelope;
    try {
      const payload = JSON.parse(envelope.payloadJson) as unknown;
      const incoming = this.snapshotFromPayload(payload);
      if (!incoming || incoming.intentId !== intentId) return envelope;
      const remembered = this.guidedSnapshots.get(intentId);
      if (!remembered || incoming.sequence >= remembered.sequence) {
        this.rememberGuidedSnapshot(incoming);
        return envelope;
      }

      if (this.isRecord(payload) && this.isGuidedSnapshot(payload)) {
        return { ...envelope, payloadJson: JSON.stringify(remembered) };
      }
      if (this.isRecord(payload) && this.isRecord(payload.snapshot)) {
        return { ...envelope, payloadJson: JSON.stringify({ ...payload, snapshot: remembered }) };
      }
      return envelope;
    } catch {
      return envelope;
    }
  }

  private readGuidedProgress(envelope: IpcResponseEnvelope): GuidedIntentSnapshot | undefined {
    if (!envelope.id.startsWith('progress-') || !envelope.payloadJson) return undefined;
    try {
      const event = JSON.parse(envelope.payloadJson) as unknown;
      if (!this.isRecord(event) || event.method !== 'ai.guidedQuestions' || !this.isGuidedSnapshot(event.snapshot)) return undefined;
      return event.snapshot;
    } catch {
      return undefined;
    }
  }

  private snapshotFromPayload(payload: unknown): GuidedIntentSnapshot | undefined {
    if (this.isGuidedSnapshot(payload)) return payload;
    if (this.isRecord(payload) && this.isGuidedSnapshot(payload.snapshot)) return payload.snapshot;
    return undefined;
  }

  private rememberGuidedSnapshot(snapshot: GuidedIntentSnapshot): boolean {
    const prior = this.guidedSnapshots.get(snapshot.intentId);
    if (prior && snapshot.sequence <= prior.sequence) return false;
    this.guidedSnapshots.set(snapshot.intentId, snapshot);
    while (this.guidedSnapshots.size > 128) {
      const oldest = this.guidedSnapshots.keys().next().value;
      if (oldest === undefined) break;
      this.guidedSnapshots.delete(oldest);
    }
    return true;
  }

  private guidedIntentId(method: string, payload: unknown): string | undefined {
    return method === 'ai.guidedQuestions' && this.isRecord(payload) && typeof payload.intentId === 'string'
      ? payload.intentId
      : undefined;
  }

  private newOperationId(): string {
    if (typeof crypto !== 'undefined' && typeof crypto.randomUUID === 'function') {
      return crypto.randomUUID();
    }
    return `guided-${Date.now()}-${++this.sequence}`;
  }

  private isGuidedSnapshot(value: unknown): value is GuidedIntentSnapshot {
    return this.isRecord(value) && typeof value.intentId === 'string' &&
      typeof value.sequence === 'number' && Array.isArray(value.questions);
  }

  private isRecord(value: unknown): value is Record<string, unknown> {
    return typeof value === 'object' && value !== null && !Array.isArray(value);
  }
}

export function isNativeHost(): boolean {
  return typeof window !== 'undefined' && typeof window.external?.sendMessage === 'function';
}

export const photinoBridge = new PhotinoBridge();
