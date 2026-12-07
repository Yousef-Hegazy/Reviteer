import '@/shared/i18n/i18n';
import i18n from '@/shared/i18n/i18n';
import { DirectionProvider } from '@radix-ui/react-direction';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { act, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { afterEach, beforeEach, expect, it, vi } from 'vitest';
import { useAccountSheetStore } from '@/features/account/api/useAccountSession';
import { AccountSheet } from '@/features/account/components/AccountSheet';
import { photinoBridge } from '@/shared/bridge/photinoBridge';
import type { AccountSessionStatus } from '@/shared/contracts/generated';

function renderAccountSheet(dir: 'ltr' | 'rtl' = 'ltr') {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(
    <DirectionProvider dir={dir}>
      <QueryClientProvider client={client}>
        <AccountSheet />
      </QueryClientProvider>
    </DirectionProvider>,
  );
}

beforeEach(async () => {
  await i18n.changeLanguage('en');
  useAccountSheetStore.getState().setOpen(true);
});

afterEach(() => {
  act(() => useAccountSheetStore.getState().setOpen(false));
  vi.restoreAllMocks();
});

it('renders sign-in and create-account toggle when signed out and submits auth.signIn', async () => {
  const signedOut: AccountSessionStatus = {
    signedIn: false,
    entitled: false,
    deviceHashPrefix: 'a1b2c3d4e5f6',
  };
  const signedIn: AccountSessionStatus = {
    signedIn: true,
    email: 'pilot@reviteer.app',
    displayName: 'Pilot',
    entitled: true,
    remainingJobs: 4,
    deviceHashPrefix: 'a1b2c3d4e5f6',
  };

  const invoke = vi.spyOn(photinoBridge, 'invoke').mockImplementation(async (method) => {
    if (method === 'auth.status') return signedOut;
    if (method === 'auth.signIn') return signedIn;
    throw new Error(`Unexpected method: ${method}`);
  });

  renderAccountSheet();

  const emailInput = await screen.findByLabelText('Email');
  const passwordInput = screen.getByLabelText('Password');

  fireEvent.click(screen.getByRole('button', { name: 'Create account' }));
  expect(screen.getByLabelText('Name')).toBeInTheDocument();
  fireEvent.click(screen.getByRole('button', { name: 'Sign in instead' }));

  fireEvent.change(emailInput, { target: { value: 'pilot@reviteer.app' } });
  fireEvent.change(passwordInput, { target: { value: 'secret1234' } });
  fireEvent.click(screen.getByRole('button', { name: 'Sign in' }));

  await waitFor(() => {
    expect(invoke).toHaveBeenCalledWith('auth.signIn', {
      email: 'pilot@reviteer.app',
      password: 'secret1234',
      name: null,
      createAccount: false,
    }, 75_000);
  });

  await screen.findByText('pilot@reviteer.app');
});

it('renders entitlement badge, remaining jobs, deviceHashPrefix, and signs out', async () => {
  const signedIn: AccountSessionStatus = {
    signedIn: true,
    email: 'engineer@reviteer.app',
    displayName: 'Engineer',
    entitled: false,
    remainingJobs: 0,
    deviceHashPrefix: 'deadbeef1234',
    statusReason: 'No active Managed AI plan for this PC. Ask an admin to enable your account or upgrade your plan.',
  };
  const signedOut: AccountSessionStatus = {
    signedIn: false,
    entitled: false,
    deviceHashPrefix: 'deadbeef1234',
  };

  const invoke = vi.spyOn(photinoBridge, 'invoke').mockImplementation(async (method) => {
    if (method === 'auth.status') return signedIn;
    if (method === 'auth.signOut') return signedOut;
    throw new Error(`Unexpected method: ${method}`);
  });

  renderAccountSheet();

  await screen.findByText('engineer@reviteer.app');
  expect(screen.getByText('No active plan')).toBeInTheDocument();
  expect(screen.getByText('0')).toBeInTheDocument();
  expect(screen.getByText('deadbeef1234')).toBeInTheDocument();
  expect(screen.getByText('No active Managed AI plan for this PC. Ask an admin to enable your account or upgrade your plan.')).toBeInTheDocument();

  fireEvent.click(screen.getByRole('button', { name: 'Sign out' }));
  await waitFor(() => expect(invoke).toHaveBeenCalledWith('auth.signOut'));
});

it('renders Arabic RTL direction and localized labels', async () => {
  await i18n.changeLanguage('ar');
  vi.spyOn(photinoBridge, 'invoke').mockResolvedValue({
    signedIn: false,
    entitled: false,
    deviceHashPrefix: 'a1b2c3d4e5f6',
  } satisfies AccountSessionStatus);

  renderAccountSheet('rtl');

  const dialog = await screen.findByRole('dialog');
  expect(dialog).toHaveAttribute('dir', 'rtl');
  expect(await screen.findByLabelText('البريد الإلكتروني')).toBeInTheDocument();
});

it('auto-closes when opened from Send and sign-in succeeds with an active plan', async () => {
  useAccountSheetStore.getState().openFromSend();
  const signedOut: AccountSessionStatus = { signedIn: false, entitled: false, deviceHashPrefix: 'a1b2c3d4e5f6' };
  const signedIn: AccountSessionStatus = {
    signedIn: true,
    email: 'pilot@reviteer.app',
    entitled: true,
    remainingJobs: 5,
    deviceHashPrefix: 'a1b2c3d4e5f6',
  };
  vi.spyOn(photinoBridge, 'invoke').mockImplementation(async (method) =>
    method === 'auth.status' ? signedOut : signedIn);

  renderAccountSheet();
  fireEvent.change(await screen.findByLabelText('Email'), { target: { value: 'pilot@reviteer.app' } });
  fireEvent.change(screen.getByLabelText('Password'), { target: { value: 'secret1234' } });
  fireEvent.click(screen.getByRole('button', { name: 'Sign in' }));

  await waitFor(() => expect(useAccountSheetStore.getState().open).toBe(false));
});

it('shows an account status outage with retry instead of presenting sign-in as the status', async () => {
  let statusCalls = 0;
  const signedOut: AccountSessionStatus = {
    signedIn: false,
    entitled: false,
    deviceHashPrefix: 'a1b2c3d4e5f6',
  };
  const invoke = vi.spyOn(photinoBridge, 'invoke').mockImplementation(async (method) => {
    if (method !== 'auth.status') throw new Error(`Unexpected method: ${method}`);
    statusCalls += 1;
    if (statusCalls === 1) throw new Error('temporary auth outage');
    return signedOut;
  });

  renderAccountSheet();

  expect(await screen.findByText(
    'Account status is temporarily unavailable. Check the connection and retry.',
  )).toBeInTheDocument();
  expect(screen.queryByLabelText('Email')).not.toBeInTheDocument();

  fireEvent.click(screen.getByRole('button', { name: 'Retry account status' }));

  expect(await screen.findByLabelText('Email')).toBeInTheDocument();
  expect(invoke).toHaveBeenCalledTimes(2);
});

it('localizes the account status recovery action in Arabic RTL', async () => {
  await i18n.changeLanguage('ar');
  vi.spyOn(photinoBridge, 'invoke').mockRejectedValue(new Error('temporary auth outage'));

  renderAccountSheet('rtl');

  const dialog = await screen.findByRole('dialog');
  expect(dialog).toHaveAttribute('dir', 'rtl');
  expect(await screen.findByText(
    'تعذّر الوصول إلى حالة الحساب مؤقتًا. تحقّق من الاتصال ثم أعد المحاولة.',
  )).toBeInTheDocument();
  expect(screen.getByRole('button', { name: 'إعادة التحقق من حالة الحساب' })).toBeInTheDocument();
});

const signedOutStatus: AccountSessionStatus = {
  signedIn: false,
  entitled: false,
  deviceHashPrefix: 'a1b2c3d4e5f6',
};

it('clears the typed password when the sheet is closed', async () => {
  vi.spyOn(photinoBridge, 'invoke').mockImplementation(async (method) => {
    if (method === 'auth.status') return signedOutStatus;
    throw new Error(`Unexpected method: ${method}`);
  });

  renderAccountSheet();

  fireEvent.change(await screen.findByLabelText('Email'), { target: { value: 'pilot@reviteer.app' } });
  fireEvent.change(screen.getByLabelText('Password'), { target: { value: 'secret1234' } });

  fireEvent.click(screen.getByRole('button', { name: 'Close' }));
  await waitFor(() => expect(useAccountSheetStore.getState().open).toBe(false));

  act(() => useAccountSheetStore.getState().setOpen(true));
  expect(await screen.findByLabelText('Password')).toHaveValue('');
  expect(screen.getByLabelText('Email')).toHaveValue('');
});

it('shows a localized sign-in failure and keeps the raw server text behind a details disclosure', async () => {
  vi.spyOn(photinoBridge, 'invoke').mockImplementation(async (method) => {
    if (method === 'auth.status') return signedOutStatus;
    if (method === 'auth.signIn') throw new Error('Authentication failed (401).');
    throw new Error(`Unexpected method: ${method}`);
  });

  renderAccountSheet();

  fireEvent.change(await screen.findByLabelText('Email'), { target: { value: 'pilot@reviteer.app' } });
  fireEvent.change(screen.getByLabelText('Password'), { target: { value: 'wrong-pass' } });
  fireEvent.click(screen.getByRole('button', { name: 'Sign in' }));

  expect(
    await screen.findByText('The account request could not be completed. Check your details and try again.'),
  ).toBeInTheDocument();
  expect(screen.getByText('Authentication failed (401).').closest('details')).not.toBeNull();
});
