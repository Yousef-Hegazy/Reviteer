import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useEffect, useMemo, useRef } from 'react';
import { create } from 'zustand';
import { useProjectImportStore } from '@/features/project-import/store/useProjectImportStore';
import type {
  ConversionQuestion,
  GuidedIntentSnapshot,
  GuidedQuestionAnswerResponse,
  GuidedQuestionProviderSelection,
} from '@/shared/contracts/generated';
import { photinoBridge } from '@/shared/bridge/photinoBridge';
import type { LocaleCode } from '@/shared/stores/useShellStore';

export type GuidedProvider = GuidedQuestionProviderSelection;

interface Intent {
  id: string;
  revision: number;
  provider: GuidedProvider;
  complete?: boolean;
}

interface GuidedQuestionView {
  current: boolean;
  questions: readonly ConversionQuestion[];
  answers: Readonly<Record<string, string>>;
  advanced?: boolean;
}

interface Session {
  intent: Intent | null;
  selections: Record<string, string>;
  answerOperationIds: Record<string, string>;
  reviewApprovalEvidence: GuidedReviewApprovalEvidence | null;
  runOperation: GuidedRunOperation | null;
  trackedBuildJobId: string | null;
  completedBuildEvidence: GuidedSavedBuildEvidence | null;
  setIntent: (intent: Intent | null) => void;
  setReviewApprovalEvidence: (evidence: GuidedReviewApprovalEvidence | null) => void;
  setTrackedBuildJobId: (jobId: string | null) => void;
  setCompletedBuildEvidence: (evidence: GuidedSavedBuildEvidence | null) => void;
  getOrCreateRunOperation: (intentId: string, previewRevision: number) => GuidedRunOperation;
  markRunOutcomeUnknown: (intentId: string, previewRevision: number) => void;
  clearRunStatusRefresh: (intentId: string) => void;
  clearRunOperation: (intentId: string) => void;
  select: (id: string, option: string) => void;
  getOrCreateAnswerOperationId: (key: string) => string;
  clearAnswerOperationId: (key: string) => void;
}

export interface GuidedReviewApprovalEvidence {
  intentId: string;
  previewRevision: number;
  sequence: number;
}

export interface GuidedSavedBuildEvidence {
  intentId: string;
  jobId: string;
  outputRvtPath: string;
}

interface GuidedRunOperation {
  intentId: string;
  previewRevision: number;
  operationId: string;
  requiresStatusRefresh: boolean;
}

export const useGuidedSession = create<Session>((set, get) => ({
  intent: null,
  selections: {},
  answerOperationIds: {},
  reviewApprovalEvidence: null,
  runOperation: null,
  trackedBuildJobId: null,
  completedBuildEvidence: null,
  setIntent: (intent) => set((state) => ({
    intent,
    selections: intent?.id === state.intent?.id ? state.selections : {},
    answerOperationIds: intent?.id === state.intent?.id ? state.answerOperationIds : {},
    reviewApprovalEvidence: intent?.id === state.intent?.id && intent?.revision === state.intent?.revision
      ? state.reviewApprovalEvidence
      : null,
    runOperation: intent?.id === state.intent?.id && intent?.revision === state.intent?.revision
      ? state.runOperation
      : null,
    trackedBuildJobId: intent?.id === state.intent?.id ? state.trackedBuildJobId : null,
    completedBuildEvidence: intent?.id === state.intent?.id && intent?.revision === state.intent?.revision
      ? state.completedBuildEvidence
      : null,
  })),
  setReviewApprovalEvidence: (reviewApprovalEvidence) => set({ reviewApprovalEvidence }),
  setTrackedBuildJobId: (trackedBuildJobId) => set({ trackedBuildJobId }),
  setCompletedBuildEvidence: (completedBuildEvidence) => set({ completedBuildEvidence }),
  getOrCreateRunOperation: (intentId, previewRevision) => {
    const existing = get().runOperation;
    if (existing?.intentId === intentId && existing.previewRevision === previewRevision) return existing;
    const operation = {
      intentId,
      previewRevision,
      operationId: operationId(),
      requiresStatusRefresh: false,
    };
    set({ runOperation: operation });
    return operation;
  },
  markRunOutcomeUnknown: (intentId, previewRevision) => set((state) => {
    const existing = state.runOperation;
    if (!existing || existing.intentId !== intentId || existing.previewRevision !== previewRevision) return state;
    return { runOperation: { ...existing, requiresStatusRefresh: true } };
  }),
  clearRunStatusRefresh: (intentId) => set((state) => {
    const existing = state.runOperation;
    if (!existing || existing.intentId !== intentId || !existing.requiresStatusRefresh) return state;
    return { runOperation: { ...existing, requiresStatusRefresh: false } };
  }),
  clearRunOperation: (intentId) => set((state) =>
    state.runOperation?.intentId === intentId ? { runOperation: null } : state),
  select: (id, option) => set((state) => ({ selections: { ...state.selections, [id]: option } })),
  getOrCreateAnswerOperationId: (key) => {
    const existing = get().answerOperationIds[key];
    if (existing) return existing;
    const next = operationId();
    set((state) => ({ answerOperationIds: { ...state.answerOperationIds, [key]: next } }));
    return next;
  },
  clearAnswerOperationId: (key) => set((state) => {
    if (!(key in state.answerOperationIds)) return state;
    const answerOperationIds = { ...state.answerOperationIds };
    delete answerOperationIds[key];
    return { answerOperationIds };
  }),
}));

type ProgressEnvelope = {
  method?: string;
  intentId?: string;
  snapshot?: GuidedIntentSnapshot;
};

function operationId() {
  return crypto.randomUUID();
}

function syncReviewApprovalEvidence(snapshot: GuidedIntentSnapshot) {
  const store = useGuidedSession.getState();
  if (store.intent?.id !== snapshot.intentId) return;
  const plan = snapshot.buildPlan;
  const canApprove = snapshot.current &&
    snapshot.state === 'ReadyForApproval' && snapshot.nextAction === 'ApproveBuild' &&
    plan?.validated && plan.previewRevision === snapshot.previewRevision &&
    plan.buildableGeometryCount > 0 && snapshot.unresolvedDecisions.length === 0;
  store.setReviewApprovalEvidence(canApprove
    ? { intentId: snapshot.intentId, previewRevision: snapshot.previewRevision, sequence: snapshot.sequence }
    : null);
}

useProjectImportStore.subscribe((state, previous) => {
  const session = useGuidedSession.getState();
  const intentId = session.intent?.id;
  const jobId = session.trackedBuildJobId;
  const build = state.lastResult?.build;
  const completedOutcome = state.outcomeKind === 'succeeded' || state.outcomeKind === 'partial';
  if (!intentId || !jobId || previous.jobId !== jobId || previous.jobStatus !== 'running' ||
    state.jobId !== null || state.jobStatus !== 'completed' || !completedOutcome ||
    !build?.succeeded || !build.outputRvtPath) {
    return;
  }
  session.setCompletedBuildEvidence({ intentId, jobId, outputRvtPath: build.outputRvtPath });
});

function answerOperationKey(intentId: string, questionId: string, cardRevision: number, optionId: string) {
  return JSON.stringify([intentId, questionId, cardRevision, optionId]);
}

function send<T>(operation: string, intentId: string, data: object = {}) {
  const timeoutMs = operation === 'run' || operation === 'answer' ? 600_000 : 120_000;
  return photinoBridge.invoke<T>('ai.guidedQuestions', { operation, intentId, ...data }, timeoutMs);
}

function publishSnapshot(
  cache: ReturnType<typeof useQueryClient>,
  queryKey: readonly unknown[],
  incoming: GuidedIntentSnapshot,
) {
  const latest = cache.setQueryData<GuidedIntentSnapshot>(queryKey, (current) =>
    !current || incoming.sequence > current.sequence ? incoming : current);
  if (latest) syncReviewApprovalEvidence(latest);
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
      | { kind: 'run'; locale: LocaleCode; note?: string }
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
          {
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
    mutationFn: async (choice: { questionId: string; optionId: string; note?: string }) => {
      const current = intent ?? useGuidedSession.getState().intent;
      if (!current) throw new Error('PreviewChanged');
      const activeKey = ['guided-questions', current.id] as const;
      const snapshot = cache.getQueryData<GuidedIntentSnapshot>(activeKey);
      const record = snapshot?.questions.find((item) => item.question.id === choice.questionId);
      if (!record) throw new Error('EvidenceRequired');
      const idempotencyKey = answerOperationKey(
        current.id, choice.questionId, record.cardRevision, choice.optionId,
      );
      const answerId = useGuidedSession.getState().getOrCreateAnswerOperationId(idempotencyKey);
      let pending = inFlightAnswers.current.get(idempotencyKey);
      if (!pending) {
        pending = withProgress(current.id, cache, activeKey, () =>
          send<GuidedQuestionAnswerResponse>('answer', current.id, {
          questionId: choice.questionId,
          cardRevision: record.cardRevision,
          optionId: choice.optionId,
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
