import '@/shared/i18n/i18n';
import i18n from '@/shared/i18n/i18n';
import { DirectionProvider } from '@radix-ui/react-direction';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { fireEvent, render, screen } from '@testing-library/react';
import { afterEach, beforeEach, expect, it, vi } from 'vitest';
import { AccountMenu } from '@/features/health-shell/components/AccountMenu';
import { photinoBridge } from '@/shared/bridge/photinoBridge';
import type { AccountSessionStatus } from '@/shared/contracts/generated';

function renderMenu() {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(
    <DirectionProvider dir="ltr">
      <QueryClientProvider client={client}>
        <AccountMenu />
      </QueryClientProvider>
    </DirectionProvider>,
  );
}

beforeEach(async () => {
  await i18n.changeLanguage('en');
});
afterEach(() => vi.restoreAllMocks());

it('shows a Sign in item when signed out and warms status with a long timeout', async () => {
  const status: AccountSessionStatus = { signedIn: false, entitled: false, deviceHashPrefix: 'abc' };
  const invoke = vi.spyOn(photinoBridge, 'invoke').mockResolvedValue(status);
  renderMenu();
  fireEvent.keyDown(screen.getByRole('button', { name: /account/i }), { key: 'Enter' });
  expect(await screen.findByRole('menuitem', { name: 'Sign in' })).toBeTruthy();
  expect(invoke).toHaveBeenCalledWith('auth.status', undefined, 75_000);
});

it('shows email, plan, reviews left and Sign out when signed in', async () => {
  const status: AccountSessionStatus = {
    signedIn: true, email: 'pilot@reviteer.app', entitled: true, remainingJobs: 4, deviceHashPrefix: 'abc',
  };
  vi.spyOn(photinoBridge, 'invoke').mockResolvedValue(status);
  renderMenu();
  fireEvent.keyDown(screen.getByRole('button', { name: /account/i }), { key: 'Enter' });
  expect(await screen.findByText('pilot@reviteer.app')).toBeTruthy();
  expect(screen.getByText(/Active plan · 4 reviews left/)).toBeTruthy();
  expect(screen.getByRole('menuitem', { name: 'Sign out' })).toBeTruthy();
});
