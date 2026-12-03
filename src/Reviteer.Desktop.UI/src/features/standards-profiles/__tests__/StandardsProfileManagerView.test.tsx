import '@/shared/i18n/i18n';
import { DirectionProvider } from '@radix-ui/react-direction';
import { QueryClientProvider } from '@tanstack/react-query';
import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import { beforeEach, describe, expect, it } from 'vitest';
import { resetMockStandardsStore } from '@/features/standards-profiles/api/standardsIpc';
import { StandardsProfileManagerView } from '@/features/standards-profiles/components/StandardsProfileManagerView';
import { useStandardsStore } from '@/features/standards-profiles/store/useStandardsStore';
import i18n from '@/shared/i18n/i18n';
import { createQueryClient } from '@/shared/query/queryClient';
import { useShellStore } from '@/shared/stores/useShellStore';

function renderStandardsView() {
  const dir = useShellStore.getState().locale === 'ar' ? 'rtl' : 'ltr';
  return render(
    <DirectionProvider dir={dir}>
      <QueryClientProvider client={createQueryClient()}>
        <StandardsProfileManagerView />
      </QueryClientProvider>
    </DirectionProvider>,
  );
}

describe('StandardsProfileManagerView', () => {
  beforeEach(async () => {
    resetMockStandardsStore();
    useStandardsStore.getState().reset();
    useShellStore.setState({
      theme: 'light',
      locale: 'en',
      cameraMode: '3d',
      activeView: 'standards',
      arabicCadNormalization: true,
      highContrastGrid: false,
    });
    await i18n.changeLanguage('en');
  });

  it('renders firm profiles, regional presets, and layer mappings table', async () => {
    renderStandardsView();

    expect(
      await screen.findByRole('heading', { name: 'Al-Riyadh Studio 2026' }),
    ).toBeInTheDocument();
    expect(screen.getByText('Central Najdi — Traditional')).toBeInTheDocument();
    expect(screen.getByText('AIA / ISO 19650')).toBeInTheDocument();
    expect(screen.getByText('A-WALL-EXTR')).toBeInTheDocument();
    expect(screen.getByText('Najdi Insulated 280mm')).toBeInTheDocument();
  });

  it('supports profile creation, dimension editing, and deletion', async () => {
    renderStandardsView();

    await screen.findByRole('heading', { name: 'Al-Riyadh Studio 2026' });

    fireEvent.click(screen.getByRole('button', { name: /New Profile/i }));
    const nameInput = await screen.findByLabelText('Profile Name');
    fireEvent.change(nameInput, { target: { value: 'Jeddah Coastal Studio' } });
    fireEvent.click(screen.getByRole('button', { name: 'Create Profile' }));

    expect(
      await screen.findByRole('heading', { name: 'Jeddah Coastal Studio' }),
    ).toBeInTheDocument();

    fireEvent.click(screen.getByRole('button', { name: 'Delete' }));
    await waitFor(() => {
      expect(
        screen.queryByRole('heading', { name: 'Jeddah Coastal Studio' }),
      ).not.toBeInTheDocument();
    });
  });

  it('runs human-in-the-loop PDF rule confirmation and saves to profile', async () => {
    renderStandardsView();

    await screen.findByRole('heading', { name: 'Al-Riyadh Studio 2026' });

    fireEvent.click(screen.getByRole('button', { name: /Import PDF Standards/i }));

    expect(
      await screen.findByRole('heading', { name: 'Review Extracted Rules' }),
    ).toBeInTheDocument();
    expect(screen.getByText(/98%/)).toBeInTheDocument();
    expect(screen.getByText(/54% Check/)).toBeInTheDocument();

    const groundInput = screen.getByLabelText('Ground Floor Height: 3600 mm');
    fireEvent.change(groundInput, { target: { value: '3850' } });

    fireEvent.click(screen.getByRole('button', { name: 'Re-scan Low Confidence' }));
    await waitFor(() => {
      expect(screen.getByText(/4 cloud checks remaining/i)).toBeInTheDocument();
    });

    fireEvent.click(screen.getByRole('button', { name: 'Save to Profile' }));
    await waitFor(() => {
      expect(
        screen.queryByRole('heading', { name: 'Review Extracted Rules' }),
      ).not.toBeInTheDocument();
    });

    expect(screen.getByText('3850 mm')).toBeInTheDocument();
  });

  it('renders Arabic RTL localization cleanly', async () => {
    useShellStore.setState({ locale: 'ar' });
    await i18n.changeLanguage('ar');

    renderStandardsView();

    expect(
      await screen.findByRole('button', { name: /استيراد معايير PDF/i }),
    ).toBeInTheDocument();
    expect(screen.getByText('ملفات المكتب')).toBeInTheDocument();
  });
});
