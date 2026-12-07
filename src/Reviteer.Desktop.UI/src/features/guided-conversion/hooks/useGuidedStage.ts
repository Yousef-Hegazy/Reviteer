import { useMemo } from 'react';
import type { GuidedSavedBuildEvidence } from '@/features/guided-conversion/api/useGuidedQuestions';
import type { GuidedIntentSnapshot } from '@/shared/contracts/generated';

/** The single stage the guided chat is in. Exactly one is active at a time. */
export type GuidedStage =
  | 'compose' // no review started yet: composer only
  | 'loading' // review started, first snapshot not back yet
  | 'stale' // the drawing changed under the review
  | 'question' // the AI is waiting for an answer
  | 'working' // the AI or the host is checking
  | 'preparing' // prepared, waiting for the run (quote / allowance)
  | 'ready' // plan validated: ready to build
  | 'building' // Revit build in progress
  | 'saved' // model written
  | 'recovery'; // needs retry / Advanced

export interface GuidedStageInputs {
  intent: { id: string; revision: number; provider: { providerKind: string } } | null;
  snapshot: GuidedIntentSnapshot | undefined;
  revision: number;
  answerPending: boolean;
  busy: boolean;
  connected: boolean;
  ready: boolean;
  runNeedsRefresh: boolean;
  isFetching: boolean;
  hasMutationError: boolean;
  jobId: string | null;
  jobStatus: string;
  trackedBuildJobId: string | null;
  completedBuildEvidence: GuidedSavedBuildEvidence | null;
}

export function deriveGuidedStage(input: GuidedStageInputs) {
  const { intent, snapshot, revision } = input;
  const loaded = Boolean(snapshot);
  const current = Boolean(intent && intent.revision === revision && snapshot?.current !== false &&
    (!snapshot || snapshot.previewRevision === revision));
  const stale = Boolean(intent && loaded && !current);
  const records = current ? (snapshot?.questions ?? []) : [];
  const answered = records.filter((record) => Boolean(record.chosenOptionId || record.answerText));
  const completedIds = new Set(records.filter((record) =>
    record.chosenOptionId && (record.status === 'Resolved' || record.status === 'Deferred'))
    .map((record) => record.decisionId));
  const eligible = records.filter((record) => record.status === 'Open' &&
    record.question.dependencyIds.every((id) => completedIds.has(id)));
  const active = snapshot?.state === 'AwaitingAnswer' && snapshot.nextAction === 'AnswerQuestion'
    ? eligible[0]
    : undefined;
  const plan = snapshot?.buildPlan;
  const canReview = Boolean(current && snapshot?.state === 'ReadyForApproval' &&
    snapshot.nextAction === 'ApproveBuild' && plan?.validated &&
    plan.previewRevision === revision && plan.buildableGeometryCount > 0 &&
    snapshot.unresolvedDecisions.length === 0);
  const invalidPlan = snapshot?.state === 'ReadyForApproval' && !canReview;
  const needsRecovery = snapshot?.state === 'AdvancedRequired' || snapshot?.state === 'Retryable' ||
    snapshot?.state === 'Failed' || snapshot?.state === 'Cancelled' ||
    snapshot?.state === 'SimplifiedRecovery' || Boolean(invalidPlan);
  const budget = snapshot?.budget;
  const managed = intent?.provider.providerKind === 'ManagedDeepSeek';
  const hasManagedQuote = managed && budget?.status === 'Admitted' &&
    budget.estimatedMicroUsd != null && budget.remainingJobs != null;
  const needsStatusRefresh = input.runNeedsRefresh ||
    (input.hasMutationError && snapshot?.state === 'Checking');
  const canRunReview = Boolean(intent && current && input.connected && input.ready && !input.busy &&
    !input.runNeedsRefresh && !input.isFetching &&
    snapshot?.state === 'Preparing' && snapshot.nextAction === 'ContinueCheck' &&
    (!managed || hasManagedQuote));
  const isBuilding = Boolean(snapshot?.acceptedBuildJobId && snapshot.state === 'Building' &&
    input.jobId === snapshot.acceptedBuildJobId && input.jobStatus === 'running');
  const savedRvtPath = input.completedBuildEvidence?.outputRvtPath;
  const isModelSaved = Boolean(intent && snapshot?.state === 'Completed' && snapshot.acceptedBuildJobId &&
    input.trackedBuildJobId === snapshot.acceptedBuildJobId &&
    input.completedBuildEvidence?.intentId === intent.id &&
    input.completedBuildEvidence.jobId === snapshot.acceptedBuildJobId && savedRvtPath);
  const checking = snapshot?.state === 'Checking' || (input.answerPending && !active);

  let stage: GuidedStage;
  if (!intent) stage = 'compose';
  else if (!loaded) stage = 'loading';
  else if (stale) stage = 'stale';
  else if (isModelSaved) stage = 'saved';
  else if (isBuilding) stage = 'building';
  else if (needsRecovery || needsStatusRefresh) stage = 'recovery';
  else if (active) stage = 'question';
  else if (canReview) stage = 'ready';
  else if (checking) stage = 'working';
  else stage = 'preparing';

  return {
    stage, loaded, current, stale, records, answered, active, plan, canReview, invalidPlan, needsRecovery,
    hasManagedQuote, needsStatusRefresh, canRunReview, isBuilding, isModelSaved, savedRvtPath, checking,
  };
}

export type GuidedStageState = ReturnType<typeof deriveGuidedStage>;

export function useGuidedStage(input: GuidedStageInputs): GuidedStageState {
  const {
    intent, snapshot, revision, answerPending, busy, connected, ready, runNeedsRefresh, isFetching,
    hasMutationError, jobId, jobStatus, trackedBuildJobId, completedBuildEvidence,
  } = input;
  return useMemo(() => deriveGuidedStage({
    intent, snapshot, revision, answerPending, busy, connected, ready, runNeedsRefresh, isFetching,
    hasMutationError, jobId, jobStatus, trackedBuildJobId, completedBuildEvidence,
  }), [intent, snapshot, revision, answerPending, busy, connected, ready, runNeedsRefresh, isFetching,
    hasMutationError, jobId, jobStatus, trackedBuildJobId, completedBuildEvidence]);
}

export type SendBlockerKind = 'addDrawing' | 'openRevit' | 'signIn' | 'chooseAi' | 'selectProfile';

export interface SendBlockerInputs {
  hasDrawing: boolean;
  connected: boolean;
  ready: boolean;
  hasProvider: boolean;
  canPrepare: boolean;
  managedSignedOut: boolean;
}

/** The one reason Send cannot proceed right now, if any. Ordered by what the user must do first. */
export function getSendBlocker(input: SendBlockerInputs): SendBlockerKind | null {
  if (!input.hasDrawing) return 'addDrawing';
  if (!input.canPrepare) return 'selectProfile';
  if (!input.connected) return input.ready ? 'openRevit' : null;
  if (!input.hasProvider) return 'chooseAi';
  if (input.managedSignedOut) return 'signIn';
  return null;
}
