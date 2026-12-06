import '@/shared/i18n/i18n';
import i18n from '@/shared/i18n/i18n';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import { useEffect } from 'react';
import { afterEach, beforeEach, expect, it, vi } from 'vitest';
import { useAccountSheetStore } from '@/features/account/api/useAccountSession';
import { useGuidedSession, type GuidedProvider } from '@/features/guided-conversion/api/useGuidedQuestions';
import { GuidedReview } from '@/features/guided-conversion/components/GuidedReview';
import { photinoBridge } from '@/shared/bridge/photinoBridge';
import { makeQuestion, makeRecord, makeSnapshot } from './guidedTestFixtures';

vi.mock('@/features/guided-conversion/components/GuidedProviderFields', () => ({
  GuidedProviderFields: ({ onSelection }: { onSelection: (provider: GuidedProvider) => void }) => {
    useEffect(() => {
      onSelection({ providerKind: 'ManagedDeepSeek', modelId: 'deepseek-chat' });
    }, [onSelection]);
    return null;
  },
}));

function renderReview() {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(
    <QueryClientProvider client={client}>
      <GuidedReview t={i18n.getFixedT('en')} language="en" connected ready inputKey="input-key"
        revision={4} canPrepare preparing={false} hasDrawing
        prepare={vi.fn().mockResolvedValue({ ok: true, revision: 4 })} onReview={vi.fn()} />
    </QueryClientProvider>,
  );
}

function mockSignedOutStatus() {
  return { signedIn: false, entitled: false, deviceHashPrefix: 'a1b2c3d4e5f6' };
}

beforeEach(async () => {
  await i18n.changeLanguage('en');
  useGuidedSession.getState().setIntent(null);
  useAccountSheetStore.getState().setOpen(false);
  useAccountSheetStore.getState().clearResumeSend();
});
afterEach(() => vi.restoreAllMocks());

it('hands off to Advanced only after the user activates that recovery action', async () => {
  const intentId = 'intent-explicit-handoff';
  useGuidedSession.getState().setIntent({
    id: intentId,
    revision: 4,
    provider: { providerKind: 'PersonalDeepSeek', modelId: 'deepseek-chat' },
  });
  const invoke = vi.spyOn(photinoBridge, 'invoke').mockImplementation(async (method) => {
    if (method === 'auth.status') return mockSignedOutStatus();
    return makeSnapshot(intentId, {
      state: 'AdvancedRequired',
      nextAction: 'ReviewInAdvanced',
      reason: 'NoBuildableOutput',
      questions: [],
      buildPlan: { previewRevision: 4, buildableGeometryCount: 0, excludedElementCount: 0,
        defaultedItemCount: 0, unresolvedItemCount: 0, missingCategories: [],
        partialExportAvailable: false, outputExists: false, validated: false, builtCategories: [],
        mappingSource: 'Unknown', verifiedProfileMappingCount: 0, verifiedOverrideMappingCount: 0 },
    });
  });

  renderReview();

  const handoff = { operation: 'handoff', intentId };
  expect(await screen.findByRole('button', { name: 'Continue in Advanced' })).toBeInTheDocument();
  expect(invoke).not.toHaveBeenCalledWith('ai.guidedQuestions', expect.objectContaining(handoff), 120_000);

  fireEvent.click(screen.getByRole('button', { name: 'Continue in Advanced' }));

  await waitFor(() => expect(invoke).toHaveBeenCalledWith(
    'ai.guidedQuestions', expect.objectContaining(handoff), 120_000,
  ));
});

it('shows validated partial scope separately from answered history and review approval', async () => {
  const intentId = 'intent-partial-scope';
  useGuidedSession.getState().setIntent({
    id: intentId,
    revision: 4,
    provider: { providerKind: 'PersonalDeepSeek', modelId: 'deepseek-chat' },
  });
  const verifiedQuestion = makeQuestion(1, [], 'Verify A-WALL layer mapping');
  vi.spyOn(photinoBridge, 'invoke').mockImplementation(async (method) => {
    if (method === 'auth.status') return mockSignedOutStatus();
    return makeSnapshot(intentId, {
      state: 'ReadyForApproval',
      reason: 'ReviewReady',
      nextAction: 'ApproveBuild',
      questions: [makeRecord(verifiedQuestion, 'Resolved', 'verify')],
      buildPlan: {
        previewRevision: 4,
        buildableGeometryCount: 8,
        excludedElementCount: 2,
        defaultedItemCount: 0,
        unresolvedItemCount: 0,
        missingCategories: ['Openings'],
        partialExportAvailable: true,
        outputExists: false,
        validated: true,
        builtCategories: ['Walls'],
        mappingSource: 'ExistingProfileRules',
        verifiedProfileMappingCount: 1,
        verifiedOverrideMappingCount: 0,
      },
    });
  });

  renderReview();

  expect(await screen.findByRole('heading', { name: 'Validated build plan' })).toBeInTheDocument();
  expect(screen.getByText('Walls')).toBeInTheDocument();
  expect(screen.getByText('Missing categories: Openings')).toBeInTheDocument();
  expect(screen.getByText('A partial export is available and will need explicit review.')).toBeInTheDocument();
  expect(screen.getByRole('button', { name: 'Build in Revit' })).toBeEnabled();
  expect(screen.queryByText(/allowPartialExport\s*:/i)).not.toBeInTheDocument();

  fireEvent.click(screen.getByRole('button', { name: 'Answered questions (1)' }));

  expect(await screen.findByText('Question 1?')).toBeInTheDocument();
  expect(screen.getByText('Verify A-WALL layer mapping')).toBeInTheDocument();
  expect(screen.getByRole('button', { name: 'Build in Revit' })).toBeEnabled();
});
