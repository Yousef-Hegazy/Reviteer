import '@/shared/i18n/i18n';
import { QueryClientProvider } from '@tanstack/react-query';
import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import { afterEach, beforeEach, expect, it, vi } from 'vitest';
import {
  EnvironmentHealthAlert,
  EnvironmentHealthSettings,
} from '@/features/environment-health/components/EnvironmentHealth';
import { useConverterBannerStore } from '@/features/environment-health/store/useConverterBannerStore';
import { useProjectImportStore } from '@/features/project-import/store/useProjectImportStore';
import { photinoBridge } from '@/shared/bridge/photinoBridge';
import { createQueryClient } from '@/shared/query/queryClient';

afterEach(() => vi.restoreAllMocks());
beforeEach(() => {
  localStorage.clear();
  useConverterBannerStore.getState().reset();
  useProjectImportStore.setState({ files: [{ id: 'f1', name: 'plan.dwg', path: 'C:/plan.dwg', kind: 'dwg', role: 'primary' } as never] });
});

it('shows and dismisses the missing converter alert and transitions to ready after installation', async () => {
  const invoke = vi.spyOn(photinoBridge, 'invoke').mockImplementation(async (method) => {
    if (method === 'environment.status') return { autoCad: false, oda: false, winget: true };
    if (method === 'environment.poll') {
      return {
        status: 'completed',
        progress: ['installing'],
        health: { autoCad: false, oda: true, winget: true },
      };
    }
    return undefined;
  });

  render(
    <QueryClientProvider client={createQueryClient()}>
      <EnvironmentHealthAlert />
      <EnvironmentHealthSettings />
    </QueryClientProvider>,
  );

  expect(await screen.findByText(/No AutoCAD or ODA converter/)).toBeInTheDocument();
  fireEvent.click(screen.getByRole('button', { name: 'Dismiss' }));
  expect(screen.queryByText(/No AutoCAD or ODA converter/)).not.toBeInTheDocument();

  expect(screen.getByText(/administrator approval/)).toBeInTheDocument();
  fireEvent.click(screen.getByRole('button', { name: 'Install ODA Converter' }));
  fireEvent.click(await screen.findByRole('button', { name: 'Accept and install' }));
  await waitFor(() =>
    expect(invoke).toHaveBeenCalledWith('environment.install', { licenseAccepted: true }),
  );
  await waitFor(() => expect(invoke).toHaveBeenCalledWith('environment.poll'));
  await waitFor(() =>
    expect(screen.getByRole('button', { name: 'Install ODA Converter' })).toBeDisabled(),
  );
});

it('does not show the alert when AutoCAD is available', async () => {
  vi.spyOn(photinoBridge, 'invoke').mockResolvedValue({
    autoCad: true,
    oda: false,
    winget: false,
  });

  render(
    <QueryClientProvider client={createQueryClient()}>
      <EnvironmentHealthAlert />
    </QueryClientProvider>,
  );

  await waitFor(() => expect(photinoBridge.invoke).toHaveBeenCalledWith('environment.status'));
  expect(screen.queryByText(/No AutoCAD or ODA converter/)).not.toBeInTheDocument();
});
