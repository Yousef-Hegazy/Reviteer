import type { GuidedIntentSnapshot, GuidedQuestionAnswerResponse, IpcRequestEnvelope, IpcResponseEnvelope } from '@/shared/contracts/generated';
import { photinoBridge } from '@/shared/bridge/photinoBridge';

describe('photinoBridge guided IPC sequencing', () => {
  it('keeps snapshots monotonic and cancels an aborted guided operation by operation ID', async () => {
    const sent: IpcRequestEnvelope[] = [];
    let deliver: ((message: string) => void) | undefined;
    Object.defineProperty(window, 'external', {
      configurable: true,
      value: {
        receiveMessage: (callback: (message: string) => void) => { deliver = callback; },
        sendMessage: (raw: string) => {
          const request = JSON.parse(raw) as IpcRequestEnvelope;
          sent.push(request);
          const payload = request.payloadJson ? JSON.parse(request.payloadJson) as { operation?: string } : {};
          if (payload.operation === 'cancel') {
            queueMicrotask(() => deliver?.(JSON.stringify({ id: request.id, ok: true, payloadJson: '{}' } satisfies IpcResponseEnvelope)));
          }
        },
      },
    });

    const intentId = 'bridge-sequence-' + Date.now();
    const snapshot = (sequence: number): GuidedIntentSnapshot => ({
      version: 1,
      intentId,
      sequence,
      previewRevision: 7,
      state: 'Checking',
      reason: 'None',
      nextAction: 'ContinueCheck',
      deliveryMode: 'AppManagedBatch',
      questions: [{
        question: {
          version: 1,
          id: 'question-1',
          order: 1,
          dependencyIds: [],
          prompt: 'Confirm the selected wall type?',
          options: [{ id: 'resolve', label: 'Use mapped type', action: 'Resolve', effect: 'KeepExistingMapping' }],
          recommendedOptionId: 'resolve',
          rationale: 'A wall type is required.',
          evidenceIds: [],
          uncertainty: null,
          decisionId: 'decision-1',
          cardRevision: 4,
        },
        decisionId: 'decision-1',
        cardRevision: 4,
        status: 'Open',
        isAssumption: false,
      }],
      unresolvedDecisions: [],
      current: true,
      hasNewerState: true,
      retryable: false,
      errorCode: 'None',
    });

    try {
      const response = photinoBridge.invoke<GuidedIntentSnapshot>(
        'ai.guidedQuestions',
        { operation: 'snapshot', intentId },
      );
      photinoBridge.handleIncomingMessage(JSON.stringify({
        id: 'progress-guided-new',
        ok: true,
        payloadJson: JSON.stringify({ method: 'ai.guidedQuestions', intentId, sequence: 2, snapshot: snapshot(2) }),
      }));
      deliver?.(JSON.stringify({
        id: sent[0].id,
        ok: true,
        payloadJson: JSON.stringify(snapshot(1)),
      } satisfies IpcResponseEnvelope));
      await expect(response).resolves.toMatchObject({ sequence: 2 });

      const answer = photinoBridge.invoke<GuidedQuestionAnswerResponse>(
        'ai.guidedQuestions',
        { operation: 'answer', intentId, questionId: 'question-1', optionId: 'resolve' },
      );
      const answerRequest = sent[1];
      const answerPayload = JSON.parse(answerRequest.payloadJson!) as Record<string, unknown>;
      const answerOperationId = String(answerPayload.operationId);
      expect(answerPayload.cardRevision).toBe(4);
      expect(answerOperationId).not.toBe('');
      deliver?.(JSON.stringify({
        id: answerRequest.id,
        ok: true,
        payloadJson: JSON.stringify({
          accepted: true,
          duplicate: false,
          operationId: answerOperationId,
          snapshot: snapshot(3),
          rejectionReason: 'None',
        } satisfies GuidedQuestionAnswerResponse),
      } satisfies IpcResponseEnvelope));
      await expect(answer).resolves.toMatchObject({ snapshot: { sequence: 3 } });

      const controller = new AbortController();
      const aborted = photinoBridge.invoke<GuidedIntentSnapshot>(
        'ai.guidedQuestions',
        { operation: 'run', intentId, operationId: 'run-operation-7', locale: 'en' },
        10_000,
        controller.signal,
      );
      controller.abort();
      await expect(aborted).rejects.toMatchObject({ name: 'AbortError' });
      await vi.waitFor(() => expect(sent).toHaveLength(4));

      const cancel = sent[3];
      expect(cancel.method).toBe('ai.guidedQuestions');
      expect(JSON.parse(cancel.payloadJson!)).toEqual({
        operation: 'cancel',
        intentId,
        operationId: 'run-operation-7',
      });
    } finally {
      Object.defineProperty(window, 'external', { configurable: true, value: {} });
    }
  });
});
