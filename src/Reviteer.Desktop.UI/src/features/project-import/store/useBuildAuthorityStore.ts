import { create } from 'zustand';
import type {
  LocalBuildReview,
  LocalBuildStartResult,
  LocalBuildStatusResult,
  McpReopenQaResponse,
} from '@/shared/contracts/generated';

export interface LocalBuildAuthorityState {
  intentId: string | null;
  inputKey: string | null;
  review: LocalBuildReview | null;
  accepted: LocalBuildStartResult | null;
  status: LocalBuildStatusResult | null;
  qa: McpReopenQaResponse | null;
  error: string | null;
  beginReview: (intentId: string, inputKey: string) => void;
  setReview: (review: LocalBuildReview, inputKey: string) => void;
  invalidateReview: () => void;
  setAccepted: (accepted: LocalBuildStartResult) => void;
  setStatus: (status: LocalBuildStatusResult) => void;
  setQa: (qa: McpReopenQaResponse) => void;
  setError: (error: string | null) => void;
  reset: () => void;
}

const emptyState = {
  intentId: null,
  inputKey: null,
  review: null,
  accepted: null,
  status: null,
  qa: null,
  error: null,
};

export const useBuildAuthorityStore = create<LocalBuildAuthorityState>((set, get) => ({
  ...emptyState,
  beginReview: (intentId, inputKey) => {
    const state = get();
    const sameWorkflow = state.intentId === intentId && state.inputKey === inputKey;
    set({
      intentId,
      inputKey,
      review: null,
      error: null,
      ...(sameWorkflow ? {} : { accepted: null, status: null, qa: null }),
    });
  },
  setReview: (review, inputKey) => {
    const state = get();
    if (state.intentId !== review.intentId || state.inputKey !== inputKey) return;
    set({ review, error: null });
  },
  invalidateReview: () => set({ review: null }),
  setAccepted: (accepted) => set({ accepted, status: null, qa: null, error: null }),
  setStatus: (status) => set({ status }),
  setQa: (qa) => set({ qa, error: null }),
  setError: (error) => set({ error }),
  reset: () => set({ ...emptyState }),
}));
