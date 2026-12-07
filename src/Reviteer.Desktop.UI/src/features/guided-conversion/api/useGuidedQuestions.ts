import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useEffect, useMemo, useRef } from 'react';
import { useProjectImportStore } from '@/features/project-import/store/useProjectImportStore';
import type {
  GuidedIntentSnapshot,
  GuidedQuestionAnswerResponse,
} from '@/shared/contracts/generated';
import { photinoBridge } from '@/shared/bridge/photinoBridge';
import {
  operationId,
  syncReviewApprovalEvidence,
  useGuidedSession,
  type GuidedQuestionView,
  type Intent,
} from '@/features/guided-conversion/api/guidedSessionStore';
import type { LocaleCode } from '@/shared/stores/useShellStore';


export { useGuidedSession };
export type { GuidedProvider, GuidedReviewApprovalEvidence, GuidedSavedBuildEvidence } from '@/features/guided-conversion/api/guidedSessionStore';

type ProgressEnvelope = {
  method?: string;
  intentId?: string;
  snapshot?: GuidedIntentSnapshot;
};


function answerOperationKey(intentId: string, questionId: string, cardRevision: number, optionId: string) {
  return JSON.stringify([intentId, questionId, cardRevision, optionId]);
}

function send<T>(operation: string, intentId: string, data: object = {}) {
  const timeoutMs = operation === 'run' || operation === 'answer' ? 600_000 : 120_000;
  return photinoBridge.invoke<T>('ai.guidedQuestions', { operation, intentId, ...data }, timeoutMs);
}

/**
 * Applying an answer (or revalidating) makes the host bump its preview revision. Adopt the new number so the
 * screen only goes stale from user-made input changes, never from the host's own update.
 */
function adoptPreviewRevision(snapshot: GuidedIntentSnapshot) {
  if (!snapshot.current) return;
  const guided = useGuidedSession.getState();
  const intent = guided.intent;
  if (intent?.id !== snapshot.intentId || intent.revision === snapshot.previewRevision) return;
  const importState = useProjectImportStore.getState();
  // Only move forward from the revision this intent was validated against; never resurrect a cleared preview.
  if (importState.hostPreviewRevision === null || importState.hostPreviewRevision !== intent.revision) return;
  importState.setHostPreviewRevision(snapshot.previewRevision);
  guided.setIntent({ ...intent, revision: snapshot.previewRevision });
}

function publishSnapshot(
  cache: ReturnType<typeof useQueryClient>,
  queryKey: readonly unknown[],
  incoming: GuidedIntentSnapshot,
) {
  const latest = cache.setQueryData<GuidedIntentSnapshot>(queryKey, (current) =>
    !current || incoming.sequence > current.sequence ? incoming : current);
  if (latest) {
    adoptPreviewRevision(latest);
    syncReviewApprovalEvidence(latest);
  }
}

function subscribeToProgress(
  intentId: string,
  cache: ReturnType<typeof useQueryClient>,
  queryKey: readonly unknown[],
) {
  return photinoBridge.subscribe((envelope) => {
    if (!envelope.id.startsWith('progress-') || !envelope.payloadJson) return;
    try {
      const event = JSON.parse(envelope.payloadJson) as ProgressEnvelope;
      if (event.method === 'ai.guidedQuestions' && event.intentId === intentId && event.snapshot?.current) {
        publishSnapshot(cache, queryKey, event.snapshot);
      }
    } catch {
      // Unrelated IPC progress must not interrupt this guided operation.
    }
  });
}

async function withProgress<T>(
  intentId: string,
  cache: ReturnType<typeof useQueryClient>,
  queryKey: readonly unknown[],
  operation: () => Promise<T>,
) {
  const unsubscribe = subscribeToProgress(intentId, cache, queryKey);
  try {
    return await operation();
  } finally {
    unsubscribe();
  }
}

function toQuestionView(snapshot: GuidedIntentSnapshot | undefined): GuidedQuestionView | undefined {
  if (!snapshot) return undefined;
  return {
    current: snapshot.current,
    questions: snapshot.questions.map((record) => record.question),
    answers: Object.fromEntries(snapshot.questions.flatMap((record) =>
      record.chosenOptionId ? [[record.question.id, record.chosenOptionId]] : [])),
    advanced: snapshot.state === 'AdvancedRequired',
  };
}

function startAcceptedBuild(snapshot: GuidedIntentSnapshot) {
  if (snapshot.state !== 'Building' || !snapshot.acceptedBuildJobId) return;
  const store = useProjectImportStore.getState();
  if (store.jobId !== snapshot.acceptedBuildJobId) {
    store.startJob(snapshot.acceptedBuildJobId, Date.now(), store.validatedInputKey ?? '');
  }
  useGuidedSession.getState().setTrackedBuildJobId(snapshot.acceptedBuildJobId);
}

export function useGuidedQuestions(intent: Intent | null) {
  const cache = useQueryClient();
  const inFlightAnswers = useRef(new Map<string, Promise<GuidedQuestionAnswerResponse>>());
  const intentId = intent?.id ?? '';
  const queryKey = useMemo(() => ['guided-questions', intentId] as const, [intentId]);
  const localJobId = useProjectImportStore((state) => state.jobId);
  const localJobStatus = useProjectImportStore((state) => state.jobStatus);
  const trackedBuildJobId = useGuidedSession((state) => state.trackedBuildJobId);
  const runOperation = useGuidedSession((state) => state.runOperation);
  const runNeedsRefresh = runOperation?.intentId === intentId && runOperation.requiresStatusRefresh;
  const hostSnapshot = useQuery({
    queryKey,
    queryFn: async ({ queryKey: activeKey }) => {
      const activeIntentId = activeKey[1] as string;
      const incoming = await send<GuidedIntentSnapshot>('snapshot', activeIntentId, { sinceSequence: 0 });
      const latest = cache.getQueryData<GuidedIntentSnapshot>(activeKey);
      const selected = latest && latest.sequence >= incoming.sequence ? latest : incoming;
      syncReviewApprovalEvidence(selected);
      return selected;
    },
    enabled: Boolean(intentId),
    retry: false,
    refetchInterval: (query) => query.state.data?.state === 'Checking' ? 750 : false,
  });
  useEffect(() => {
    if (hostSnapshot.data) startAcceptedBuild(hostSnapshot.data);
  }, [hostSnapshot.data]);
  useEffect(() => {
    const operation = useGuidedSession.getState().runOperation;
    const snapshot = hostSnapshot.data;
    if (operation?.intentId === intentId && snapshot?.intentId === intentId &&
      (snapshot.previewRevision !== operation.previewRevision ||
        snapshot.state !== 'Preparing' || snapshot.nextAction !== 'ContinueCheck')) {
      useGuidedSession.getState().clearRunOperation(intentId);
    }
  }, [hostSnapshot.data, intentId]);
  useEffect(() => {
    const hasTrackedJob = localJobId || trackedBuildJobId;
    if (!intentId || !hasTrackedJob || !['running', 'completed'].includes(localJobStatus)) return;
    void cache.invalidateQueries({ queryKey, exact: true });
  }, [cache, intentId, localJobId, localJobStatus, queryKey, trackedBuildJobId]);
  const snapshot = { data: toQuestionView(hostSnapshot.data) };
  const mutation = useMutation({
    mutationFn: async (action:
      | { kind: 'prepare'; intent: Intent; consent: boolean }
      | { kind: 'run'; locale: LocaleCode; note?: string; instruction?: boolean }
      | { kind: 'recheck'; locale: LocaleCode }
      | { kind: 'reset' | 'handoff' }) => {
      const current = action.kind === 'prepare'
        ? action.intent
        : (intent ?? useGuidedSession.getState().intent);
      if (!current) return undefined;
      const activeKey = ['guided-questions', current.id] as const;
      let response: GuidedIntentSnapshot;
      switch (action.kind) {
        case 'prepare':
          response = await send<GuidedIntentSnapshot>('prepare', current.id, {
            provider: current.provider,
            sharingApproved: action.consent,
          });
          break;
        case 'run':
          await cache.cancelQueries({ queryKey: activeKey });
          if (action.instruction) {
            // A note typed mid-review is a new instruction turn: it needs its own operation id (REG-08).
            response = await withProgress(current.id, cache, activeKey, () =>
              send<GuidedIntentSnapshot>('run', current.id, {
                locale: action.locale,
                note: action.note,
                operationId: operationId(),
              }));
          } else {
            const operation = useGuidedSession.getState().getOrCreateRunOperation(
              current.id, current.revision,
            );
            try {
              response = await withProgress(current.id, cache, activeKey, () =>
                send<GuidedIntentSnapshot>('run', current.id, {
                  locale: action.locale,
                  note: action.note,
                  operationId: operation.operationId,
                }));
            } catch (error) {
              useGuidedSession.getState().markRunOutcomeUnknown(current.id, current.revision);
              throw error;
            }
          }
          break;
        case 'recheck':
          // Ask the host to re-read the preview and overrides so local-review items resolve and the plan recomputes.
          await cache.cancelQueries({ queryKey: activeKey });
          response = await withProgress(current.id, cache, activeKey, () =>
            send<GuidedIntentSnapshot>('revalidate', current.id, {
              locale: action.locale,
              operationId: operationId(),
            }));
          break;
        case 'reset':
        case 'handoff':
          response = await send<GuidedIntentSnapshot>(action.kind, current.id);
          break;
      }

      const store = useGuidedSession.getState();
      if (action.kind === 'prepare' && response.current) {
        store.setIntent({ ...current, revision: response.previewRevision });
      } else if (store.intent?.id === current.id && action.kind === 'reset') {
        store.setIntent(null);
      }
      publishSnapshot(cache, activeKey, response);
      startAcceptedBuild(response);
      return response;
    },
  });
  const answer = useMutation({
    mutationFn: async (choice: { questionId: string; optionId?: string; answerText?: string; note?: string }) => {
      const current = intent ?? useGuidedSession.getState().intent;
      if (!current) throw new Error('PreviewChanged');
      const activeKey = ['guided-questions', current.id] as const;
      const snapshot = cache.getQueryData<GuidedIntentSnapshot>(activeKey);
      const record = snapshot?.questions.find((item) => item.question.id === choice.questionId);
      if (!record) throw new Error('EvidenceRequired');
      const idempotencyKey = answerOperationKey(
        current.id, choice.questionId, record.cardRevision, choice.optionId ?? `text:${choice.answerText ?? ''}`,
      );
      const answerId = useGuidedSession.getState().getOrCreateAnswerOperationId(idempotencyKey);
      let pending = inFlightAnswers.current.get(idempotencyKey);
      if (!pending) {
        pending = withProgress(current.id, cache, activeKey, () =>
          send<GuidedQuestionAnswerResponse>('answer', current.id, {
          questionId: choice.questionId,
          cardRevision: record.cardRevision,
          optionId: choice.optionId,
          answerText: choice.answerText,
          note: choice.note,
          operationId: answerId,
          }));
        inFlightAnswers.current.set(idempotencyKey, pending);
        void pending.finally(() => {
          if (inFlightAnswers.current.get(idempotencyKey) === pending) {
            inFlightAnswers.current.delete(idempotencyKey);
          }
        }).catch(() => undefined);
      }
      const response = await pending;
      publishSnapshot(cache, activeKey, response.snapshot);
      startAcceptedBuild(response.snapshot);
      if (response.accepted || response.duplicate) {
        useGuidedSession.getState().clearAnswerOperationId(idempotencyKey);
      }
      if (!response.accepted) throw new Error(response.rejectionReason);
      return response;
    },
  });
  async function refreshSnapshot() {
    const refreshed = await hostSnapshot.refetch();
    if (!refreshed.isError) useGuidedSession.getState().clearRunStatusRefresh(intentId);
    return refreshed;
  }

  return { snapshot, hostSnapshot, mutation, answer, runNeedsRefresh, refreshSnapshot };
}
