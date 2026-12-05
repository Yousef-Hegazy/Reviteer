import '@/shared/i18n/i18n';
import { DirectionProvider } from '@radix-ui/react-direction';
import { QueryClientProvider } from '@tanstack/react-query';
import { fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { StandardsProfileManagerView } from '@/features/standards-profiles/components/StandardsProfileManagerView';
import { useStandardsStore } from '@/features/standards-profiles/store/useStandardsStore';
import type {
  PdfImportExtractionResult,
  StandardsProfileItem,
} from '@/features/standards-profiles/types';
import { photinoBridge } from '@/shared/bridge/photinoBridge';
import i18n from '@/shared/i18n/i18n';
import { createQueryClient } from '@/shared/query/queryClient';
import { useShellStore } from '@/shared/stores/useShellStore';

function createTestProfiles(): StandardsProfileItem[] {
  return [
    {
      id: 'riyadh-office-standards',
      category: 'preset',
      version: 'SBC 1101',
      isReadOnlyPreset: true,
      profile: {
        id: 'riyadh-office-standards',
        version: '1.0',
        name: 'KSA Central Najdi (Traditional)',
        regionalStyle: {
          regionCode: 'KSA-CNJ',
          regionName: 'Central Najdi',
          buildingTypology: 'Residential Villa',
          styleTier: 'Traditional',
        },
        defaults: {
          groundFloorElevationAboveStreetMm: 450,
          floorToFloorGroundMm: 3600,
          floorToFloorTypicalMm: 3400,
          floorFinishThicknessMm: 100,
          slabThicknessMm: 200,
          wetAreaSlabDropMm: 120,
          parapetHeightMm: 1200,
          boundaryWallHeightMm: 2800,
          boundaryWallThicknessMm: 200,
          roofSlabThicknessMm: 250,
          roofInsulationBuildupMm: 150,
          roofSlopePercent: 1.5,
          doorHeadHeightMm: 2200,
          mainDoorWidthMm: 1200,
          interiorDoorWidthMm: 900,
          bathroomDoorWidthMm: 800,
          windowSillHeightMm: 1000,
          wetAreaWindowSillHeightMm: 1550,
          windowHeadHeightMm: 2200,
          curtainWallMullionSpacingMm: 1200,
          curtainWallTransomHeightMm: 2200,
          stairMaxRiserHeightMm: 175,
          stairMinTreadDepthMm: 280,
          stairMinWidthMm: 1200,
          stairLandingThicknessMm: 200,
          stairRailingHeightMm: 900,
          balconyRailingHeightMm: 1050,
          rampMaxSlopeRatio: 12,
          rampThicknessMm: 200,
          ceilingHeightHabitableMm: 3000,
          ceilingHeightWetAreasMm: 2650,
          ceilingThicknessMm: 15,
          defaultBeamDepthMm: 500,
          defaultBeamWidthMm: 200,
        },
        complianceAdvisories: {
          codeReference: 'SBC 1101',
          maxGroundFloorHeightMm: 4500,
          minBedroomAreaM2: 6.5,
          minHabitableCeilingHeightMm: 2700,
          minWetAreaCeilingHeightMm: 2400,
          maxSouthWestWwrPercent: 25,
          frontSetbackMinMm: 3000,
          sideRearSetbackMinMm: 2000,
          maxGroundCoveragePercent: 75,
          minExteriorWallThicknessMm: 280,
          requiresSteppedNajdiParapet: true,
          minParapetHeightMm: 1050,
          maxParapetHeightMm: 1800,
        },
        layerMappings: {
          wallsExterior: ['A-WALL-EXTR'],
          wallsInterior: ['A-WALL-INTR'],
        },
        familyBindings: {
          wallsExterior: 'Najdi Insulated 280mm',
        },
        fallbackFamily: 'Generic - 200mm',
      },
    },
  ];
}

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
  let profilesState: StandardsProfileItem[];

  beforeEach(async () => {
    profilesState = createTestProfiles();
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

    vi.spyOn(photinoBridge, 'invoke').mockImplementation(
      async (method: string, payload?: unknown) => {
        if (method === 'standards.listProfiles') {
          return profilesState.map((item) => ({
            ...item,
            profile: structuredClone(item.profile),
          }));
        }
        if (method === 'profiles.save') {
          const input = payload as { name: string };
          const created: StandardsProfileItem = {
            ...structuredClone(profilesState[0]),
            id: 'jeddah-coastal-studio',
            category: 'firm',
            version: 'v1.0',
            isReadOnlyPreset: false,
            profile: {
              ...structuredClone(profilesState[0].profile),
              id: 'jeddah-coastal-studio',
              name: input.name,
            },
          };
          profilesState = [created, ...profilesState];
          return created;
        }
        if (method === 'standards.deleteProfile') {
          const { profileId } = payload as { profileId: string };
          profilesState = profilesState.filter((p) => p.id !== profileId);
          return undefined;
        }
        if (method === 'standards.importPdf') {
          const extraction: PdfImportExtractionResult = {
            fileName: 'Office_Standards.pdf',
            filePath: 'C:\\Standards\\Office_Standards.pdf',
            usedCloudOcr: false,
            cloudChecksRemaining: 5,
            cloudOcrAvailable: true,
            rules: [
              {
                id: 'rule-1',
                selected: true,
                pageNumber: 3,
                sourceLabel: 'Page 3',
                extractedText: 'A-WALL-EXTR',
                targetKind: 'layer',
                targetField: 'wallsExterior',
                targetValue: 'A-WALL-EXTR',
                confidencePercent: 98,
                confidenceLevel: 'high',
              },
              {
                id: 'rule-2',
                selected: true,
                pageNumber: 7,
                sourceLabel: 'Page 7',
                extractedText: 'Ground Floor Height: 3600 mm',
                targetKind: 'default',
                targetField: 'floorToFloorGroundMm',
                targetValue: '3600',
                confidencePercent: 92,
                confidenceLevel: 'high',
              },
              {
                id: 'rule-3',
                selected: false,
                pageNumber: 14,
                sourceLabel: 'Page 14',
                extractedText: 'Wet Area Slab Drop: 120 mm',
                targetKind: 'default',
                targetField: 'wetAreaSlabDropMm',
                targetValue: '120',
                confidencePercent: 54,
                confidenceLevel: 'low',
              },
            ],
          };
          return extraction;
        }
        if (method === 'standards.recheckCloudOcr') {
          expect(payload).toMatchObject({ cloudConsent: true, pageNumbers: [14] });
          const extraction: PdfImportExtractionResult = {
            fileName: 'Office_Standards.pdf',
            filePath: 'C:\\Standards\\Office_Standards.pdf',
            usedCloudOcr: true,
            cloudChecksRemaining: 4,
            rules: [
              {
                id: 'rule-1',
                selected: true,
                pageNumber: 3,
                sourceLabel: 'Page 3',
                extractedText: 'A-WALL-EXTR',
                targetKind: 'layer',
                targetField: 'wallsExterior',
                targetValue: 'A-WALL-EXTR',
                confidencePercent: 98,
                confidenceLevel: 'high',
              },
            ],
          };
          return extraction;
        }
        if (method === 'standards.confirmPdfRules') {
          const updated: StandardsProfileItem = {
            ...structuredClone(profilesState[0]),
            profile: {
              ...structuredClone(profilesState[0].profile),
              defaults: {
                ...profilesState[0].profile.defaults,
                floorToFloorGroundMm: 3850,
              },
            },
          };
          profilesState[0] = updated;
          return updated;
        }
        throw new Error(`Unexpected IPC method in test: ${method}`);
      },
    );
  });

  afterEach(() => {
    vi.restoreAllMocks();
  });

  it('renders profiles from host IPC and layer mappings table', async () => {
    renderStandardsView();

    expect(
      await screen.findByRole('heading', { name: 'KSA Central Najdi (Traditional)' }),
    ).toBeInTheDocument();
    expect(screen.getByText('A-WALL-EXTR')).toBeInTheDocument();
    expect(screen.getByText('Najdi Insulated 280mm')).toBeInTheDocument();
  });

  it('supports profile creation and deletion via IPC', async () => {
    renderStandardsView();

    await screen.findByRole('heading', { name: 'KSA Central Najdi (Traditional)' });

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

  it('runs human-in-the-loop PDF rule confirmation and saves via IPC', async () => {
    renderStandardsView();

    await screen.findByRole('heading', { name: 'KSA Central Najdi (Traditional)' });

    fireEvent.click(screen.getByRole('button', { name: /Import PDF Standards/i }));

    expect(
      await screen.findByRole('heading', { name: 'Review Extracted Rules' }),
    ).toBeInTheDocument();
    expect(screen.getByText(/98%/)).toBeInTheDocument();
    expect(screen.getByText(/54% Check/)).toBeInTheDocument();

    const groundInput = screen.getByLabelText('Ground Floor Height: 3600 mm');
    fireEvent.change(groundInput, { target: { value: '3850' } });

    fireEvent.click(screen.getByRole('button', { name: 'Re-scan Low Confidence' }));
    const prompt = await screen.findByRole('dialog', { name: 'Re-scan Low Confidence' });
    fireEvent.click(within(prompt).getByRole('checkbox', { name: 'Page 14' }));
    fireEvent.click(within(prompt).getByRole('button', { name: 'Re-scan Low Confidence' }));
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
