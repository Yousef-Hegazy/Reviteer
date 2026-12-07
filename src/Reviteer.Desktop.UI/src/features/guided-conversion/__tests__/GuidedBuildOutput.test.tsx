import '@/shared/i18n/i18n';
import i18n from '@/shared/i18n/i18n';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import { afterEach, beforeEach, expect, it, vi } from 'vitest';
import { useGuidedSession } from '@/features/guided-conversion/api/useGuidedQuestions';
import { GuidedReadyCard } from '@/features/guided-conversion/components/GuidedBuildCards';
import { useProjectImportStore } from '@/features/project-import/store/useProjectImportStore';

// GUIDE-06: Simplified never asks Replace / Save as new; it saves to the next free name.
const resolve = vi.hoisted(() => vi.fn());
const retarget = vi.hoisted(() => vi.fn().mockResolvedValue(true));
vi.mock('@/features/project-import/api/previewSessionIpc', async (importOriginal) => ({
  ...(await importOriginal<typeof import('@/features/project-import/api/previewSessionIpc')>()),
  resolveFreeOutputPath: resolve,
  setPreviewOutputPath: retarget,
}));

const plan = {
  previewRevision: 4, buildableGeometryCount: 3, excludedElementCount: 0, defaultedItemCount: 0, unresolvedItemCount: 0,
  missingCategories: [], partialExportAvailable: false, outputExists: true, validated: true, builtCategories: ['Walls'],
  mappingSource: 'ExistingProfileRules' as const, verifiedProfileMappingCount: 1, verifiedOverrideMappingCount: 0,
};

function renderCard() {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(
    <QueryClientProvider client={client}>
      <GuidedReadyCard t={i18n.getFixedT('en')} plan={plan} inputKey="key" connected ready busy={false} />
    </QueryClientProvider>,
  );
}

beforeEach(async () => {
  await i18n.changeLanguage('en');
  resolve.mockReset();
  useGuidedSession.getState().setIntent({
    id: 'intent-output', revision: 4, provider: { providerKind: 'PersonalDeepSeek', modelId: 'deepseek-chat' },
  });
  useProjectImportStore.setState({ outputPath: 'C:\\work\\Drawing.rvt' });
});
afterEach(() => useGuidedSession.getState().setIntent(null));

it('shows one "Saving as" line for an existing output and never asks Replace or Save as new', async () => {
  resolve.mockResolvedValue({ outputPath: 'C:\\work\\Drawing (2).rvt', renamed: true, originalPath: 'C:\\work\\Drawing.rvt' });
  renderCard();

  expect(await screen.findByText('Saving as Drawing (2).rvt')).toBeInTheDocument();
  expect(screen.getByRole('button', { name: 'Change' })).toBeInTheDocument();
  expect(screen.queryByRole('button', { name: /Replace|Save as new/ })).not.toBeInTheDocument();
  expect(screen.queryByText(/already exists/i)).not.toBeInTheDocument();
});

it('claims the next free name right before the build so an existing file is never overwritten', async () => {
  resolve.mockResolvedValue({ outputPath: 'C:\\work\\Drawing (2).rvt', renamed: true, originalPath: 'C:\\work\\Drawing.rvt' });
  renderCard();
  await screen.findByText('Saving as Drawing (2).rvt');

  fireEvent.click(screen.getByRole('button', { name: 'Build in Revit' }));

  await waitFor(() => expect(retarget).toHaveBeenCalledWith('C:\\work\\Drawing (2).rvt'));
  expect(useProjectImportStore.getState().outputPath).toBe('C:\\work\\Drawing (2).rvt');
});
