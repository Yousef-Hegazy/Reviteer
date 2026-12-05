import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { create } from 'zustand';
import { useProjectImportStore } from '@/features/project-import/store/useProjectImportStore';
import { photinoBridge } from '@/shared/bridge/photinoBridge';
import type { AiProviderKind, ConversionQuestion } from '@/shared/contracts/generated';
import type { LocaleCode } from '@/shared/stores/useShellStore';

export interface GuidedProvider {
  providerKind: AiProviderKind;
  profileId?: string;
  modelId: string;
}

interface Budget {
  estimatedMicroUsd?: number | null;
  remainingJobs?: number | null;
  reason?: string | null;
}

interface GuidedResult {
  ok: boolean;
  reason?: string;
  message?: string | null;
  budget?: Budget;
  complete?: boolean;
  advanced?: boolean;
  buildJobId?: string | null;
}

interface Snapshot {
  current: boolean;
  questions?: readonly ConversionQuestion[];
  answers?: Readonly<Record<string, string>>;
  advanced?: boolean;
}

interface Intent {
  id: string;
  revision: number;
  provider: GuidedProvider;
  budget?: Budget;
  complete?: boolean;
  advanced?: boolean;
}

interface Session {
  intent: Intent | null;
  selections: Record<string, string>;
  setIntent: (intent: Intent | null) => void;
  select: (id: string, option: string) => void;
}

export const useGuidedSession = create<Session>((set) => ({
  intent: null,
  selections: {},
  setIntent: (intent) => set((state) => ({
    intent,
    selections: intent?.id === state.intent?.id ? state.selections : {},
  })),
  select: (id, option) => set((state) => ({ selections: { ...state.selections, [id]: option } })),
}));

function send<T>(operation: string, intentId: string, data: object = {}) {
  return photinoBridge.invoke<T>('ai.guidedQuestions', { operation, intentId, ...data }, operation === 'run' ? 600_000 : 120_000);
}

export function useGuidedQuestions(intent: Intent | null) {
  const cache = useQueryClient();
  const intentId = intent?.id ?? '';
  const queryKey = ['guided-questions', intentId];
  const snapshot = useQuery({
    queryKey,
    queryFn: () => send<Snapshot>('snapshot', intentId),
    enabled: Boolean(intentId),
    refetchInterval: intent?.complete ? false : 700,
    retry: false,
  });
  const mutation = useMutation({
    mutationFn: async (action:
      | { kind: 'prepare'; intent: Intent; consent: boolean }
      | { kind: 'run'; locale: LocaleCode; note?: string }
      | { kind: 'reset' | 'handoff' }) => {
      const current = action.kind === 'prepare'
        ? action.intent
        : (intent ?? useGuidedSession.getState().intent);
      if (!current) return;
      const activeKey = ['guided-questions', current.id];
      let response: GuidedResult;
      switch (action.kind) {
        case 'prepare':
          response = await send('prepare', current.id, { provider: current.provider, sharingApproved: action.consent });
          break;
        case 'run': {
          await cache.cancelQueries({ queryKey: activeKey });
          const unsubscribe = photinoBridge.subscribe((envelope) => {
            if (!envelope.id.startsWith('progress-') || !envelope.payloadJson) return;
            try {
              const event = JSON.parse(envelope.payloadJson) as { method?: string; intentId?: string; snapshot?: Snapshot };
              if (event.method === 'ai.guidedQuestions' && event.intentId === current.id && event.snapshot?.current) {
                cache.setQueryData(activeKey, event.snapshot);
              }
            } catch {
              // Unrelated IPC progress must not interrupt this turn.
            }
          });
          try {
            response = await send('run', current.id, { locale: action.locale, note: action.note });
          } finally {
            unsubscribe();
          }
          break;
        }
        case 'reset':
        case 'handoff':
          response = await send(action.kind, current.id);
          break;
      }
      if (!response.ok) {
        const reason = response.advanced
          ? 'advanced'
          : response.reason === 'budget' && response.budget?.reason
            ? `budget:${response.budget.reason}`
            : response.reason === 'inference' && response.message
              ? `inference:${response.message}`
              : response.reason ?? 'unavailable';
        throw new Error(reason);
      }
      const store = useGuidedSession.getState();
      if (action.kind === 'prepare') store.setIntent({ ...current, budget: response.budget });
      else if (store.intent?.id === current.id && action.kind === 'reset') store.setIntent(null);
      else if (store.intent?.id === current.id && action.kind === 'run') {
        store.setIntent({ ...current, complete: response.complete, advanced: response.advanced });
        if (response.buildJobId) {
          const importStore = useProjectImportStore.getState();
          importStore.startJob(response.buildJobId, Date.now(), importStore.validatedInputKey ?? '');
        }
      }
      await cache.invalidateQueries({ queryKey: ['guided-questions', current.id] });
    },
  });
  const answer = useMutation({
    mutationFn: async (choice: { questionId: string; optionId: string }) => {
      const response = await send<GuidedResult>('answer', intentId, choice);
      if (!response.ok) throw new Error('answer');
    },
    onSuccess: () => cache.invalidateQueries({ queryKey }),
  });
  return { snapshot, mutation, answer };
}
