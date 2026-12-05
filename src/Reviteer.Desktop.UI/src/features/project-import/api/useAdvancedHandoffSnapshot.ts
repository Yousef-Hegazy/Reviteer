import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useMemo } from 'react';
import { useEffect } from 'react';
import { photinoBridge } from '@/shared/bridge/photinoBridge';
import type {
  GuidedIntentSnapshot,
  GuidedQuestionAnswerRequest,
  GuidedQuestionAnswerResponse,
  GuidedQuestionCommand,
} from '@/shared/contracts/generated';

const queryKey = (intentId: string) => ['guided-intent', intentId] as const;

function mergeNewerSnapshot(
  current: GuidedIntentSnapshot | undefined,
  incoming: GuidedIntentSnapshot,
): GuidedIntentSnapshot {
  return !current || incoming.sequence >= current.sequence ? incoming : current;
}

export function useAdvancedHandoffSnapshot(intentId: string | null) {
  const client = useQueryClient();
  const key = useMemo(() => queryKey(intentId ?? ''), [intentId]);
  const snapshot = useQuery({
    queryKey: key,
    queryFn: ({ queryKey }) => {
      const [, activeIntentId] = queryKey;
      if (!activeIntentId) throw new Error('A guided intent is required.');
      const current = client.getQueryData<GuidedIntentSnapshot>(queryKey);
      const command: GuidedQuestionCommand = {
        operation: 'snapshot',
        intentId: activeIntentId,
        sinceSequence: current?.sequence ?? 0,
        sharingApproved: false,
      };
      return photinoBridge.invoke<GuidedIntentSnapshot>('ai.guidedQuestions', command);
    },
    enabled: Boolean(intentId),
    retry: false,
    refetchInterval: (query) => {
      const state = query.state.data?.state;
      return state === 'Completed' || state === 'Failed' || state === 'Cancelled' ? false : 700;
    },
  });

  useEffect(() => {
    if (!intentId) return undefined;
    return photinoBridge.subscribe((envelope) => {
      if (!envelope.id.startsWith('progress-') || !envelope.payloadJson) return;
      try {
        const event = JSON.parse(envelope.payloadJson) as {
          method?: string;
          intentId?: string;
          snapshot?: GuidedIntentSnapshot;
        };
        if (event.method !== 'ai.guidedQuestions' || event.intentId !== intentId || !event.snapshot) return;
        client.setQueryData<GuidedIntentSnapshot>(key, (current) => mergeNewerSnapshot(current, event.snapshot!));
      } catch {
        // Ignore unrelated progress events and malformed payloads.
      }
    });
  }, [client, intentId, key]);

  const answer = useMutation({
    mutationFn: (request: Omit<GuidedQuestionAnswerRequest, 'intentId' | 'operationId'>) => {
      if (!intentId) throw new Error('A guided intent is required.');
      const command: GuidedQuestionCommand = {
        operation: 'answer',
        intentId,
        questionId: request.questionId,
        cardRevision: request.cardRevision,
        optionId: request.optionId,
        operationId: crypto.randomUUID(),
        sharingApproved: false,
      };
      return photinoBridge.invoke<GuidedQuestionAnswerResponse>('ai.guidedQuestions', command);
    },
    onSuccess: (response) => {
      client.setQueryData<GuidedIntentSnapshot>(key, (current) => mergeNewerSnapshot(current, response.snapshot));
    },
  });

  return { snapshot, answer };
}
