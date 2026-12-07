import { create } from 'zustand';
import { useProjectImportStore } from '@/features/project-import/store/useProjectImportStore';
import type {
  ConversionQuestion,
  GuidedIntentSnapshot,
  GuidedQuestionProviderSelection,
} from '@/shared/contracts/generated';

export type GuidedProvider = GuidedQuestionProviderSelection;

export interface Intent {
  id: string;
  revision: number;
  provider: GuidedProvider;
  complete?: boolean;
}

export interface GuidedQuestionView {
  current: boolean;
  questions: readonly ConversionQuestion[];
  answers: Readonly<Record<string, string>>;
  advanced?: boolean;
}

export interface Session {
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

export function operationId() {
  return crypto.randomUUID();
}

export function syncReviewApprovalEvidence(snapshot: GuidedIntentSnapshot) {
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
