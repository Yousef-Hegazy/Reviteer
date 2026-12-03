import {
  buildMockExtractedRules,
  INITIAL_MOCK_PROFILES,
} from '@/features/standards-profiles/api/mockStandardsPresets';
import type {
  ConfirmPdfRulesInput,
  ExtractedPdfRule,
  PdfImportExtractionResult,
  SaveStandardsProfileInput,
  StandardsProfileItem,
} from '@/features/standards-profiles/types';
import { photinoBridge } from '@/shared/bridge/photinoBridge';
import type {
  FirmProfile,
  FirmProfileDefaults,
  FirmProfileLayerMappings,
} from '@/shared/contracts/generated';

let mockProfilesStore: StandardsProfileItem[] = INITIAL_MOCK_PROFILES.map((item) => ({
  ...item,
  profile: structuredClone(item.profile),
}));

let mockCloudChecksRemaining = 5;

export function resetMockStandardsStore(): void {
  mockProfilesStore = INITIAL_MOCK_PROFILES.map((item) => ({
    ...item,
    profile: structuredClone(item.profile),
  }));
  mockCloudChecksRemaining = 5;
}

function isMissingIpcMockOrHandler(error: unknown): boolean {
  if (!(error instanceof Error)) {
    return false;
  }
  return (
    error.message.includes('No browser mock registered for IPC method') ||
    error.message.includes('Unknown IPC method') ||
    error.message.includes('not registered')
  );
}

function cloneProfiles(): StandardsProfileItem[] {
  return mockProfilesStore.map((item) => ({
    ...item,
    profile: structuredClone(item.profile),
  }));
}

export async function listStandardsProfiles(): Promise<readonly StandardsProfileItem[]> {
  try {
    const result = await photinoBridge.invoke<StandardsProfileItem[]>(
      'standards.listProfiles',
    );
    return Array.isArray(result) ? result : cloneProfiles();
  } catch (error) {
    if (isMissingIpcMockOrHandler(error)) {
      return cloneProfiles();
    }
    throw error;
  }
}

export async function saveStandardsProfile(
  input: SaveStandardsProfileInput,
): Promise<StandardsProfileItem> {
  try {
    return await photinoBridge.invoke<StandardsProfileItem>('standards.saveProfile', input);
  } catch (error) {
    if (!isMissingIpcMockOrHandler(error)) {
      throw error;
    }

    const existingIndex = input.id
      ? mockProfilesStore.findIndex((p) => p.id === input.id)
      : -1;

    if (existingIndex >= 0) {
      const existing = mockProfilesStore[existingIndex];
      const updated: StandardsProfileItem = {
        ...existing,
        version: input.version ?? existing.version,
        profile: {
          ...existing.profile,
          name: input.name,
          defaults: input.defaults ?? existing.profile.defaults,
          complianceAdvisories:
            input.complianceAdvisories ?? existing.profile.complianceAdvisories,
          layerMappings: input.layerMappings ?? existing.profile.layerMappings,
          familyBindings: input.familyBindings ?? existing.profile.familyBindings,
          fallbackFamily: input.fallbackFamily ?? existing.profile.fallbackFamily,
        },
      };
      mockProfilesStore[existingIndex] = updated;
      return { ...updated, profile: structuredClone(updated.profile) };
    }

    const basePreset =
      mockProfilesStore.find((p) => p.id === input.basePresetId) ??
      mockProfilesStore[0];

    const slug = input.name
      .toLowerCase()
      .replace(/[^a-z0-9]+/g, '-')
      .replace(/(^-|-$)/g, '');
    const id = `${slug || 'firm-profile'}-${Date.now().toString(36)}`;

    const created: StandardsProfileItem = {
      id,
      category: 'firm',
      version: input.version ?? 'v1.0',
      isReadOnlyPreset: false,
      profile: {
        ...structuredClone(basePreset.profile),
        id,
        version: '1.0',
        name: input.name,
        defaults: input.defaults ?? structuredClone(basePreset.profile.defaults),
        complianceAdvisories:
          input.complianceAdvisories ??
          structuredClone(basePreset.profile.complianceAdvisories),
        layerMappings:
          input.layerMappings ?? structuredClone(basePreset.profile.layerMappings),
        familyBindings:
          input.familyBindings ?? structuredClone(basePreset.profile.familyBindings),
        fallbackFamily: input.fallbackFamily ?? basePreset.profile.fallbackFamily,
      },
    };
    mockProfilesStore = [created, ...mockProfilesStore];
    return { ...created, profile: structuredClone(created.profile) };
  }
}

export async function deleteStandardsProfile(profileId: string): Promise<void> {
  try {
    await photinoBridge.invoke<void>('standards.deleteProfile', { profileId });
  } catch (error) {
    if (!isMissingIpcMockOrHandler(error)) {
      throw error;
    }
    mockProfilesStore = mockProfilesStore.filter(
      (item) => item.id !== profileId || item.isReadOnlyPreset,
    );
  }
}

export async function importPdfStandards(
  fileName: string,
): Promise<PdfImportExtractionResult> {
  try {
    return await photinoBridge.invoke<PdfImportExtractionResult>('standards.importPdf', {
      fileName,
    });
  } catch (error) {
    if (!isMissingIpcMockOrHandler(error)) {
      throw error;
    }
    return {
      fileName,
      usedCloudOcr: false,
      cloudChecksRemaining: mockCloudChecksRemaining,
      rules: buildMockExtractedRules(fileName),
    };
  }
}

export async function rescanLowConfidencePdfRules(
  fileName: string,
  rules: readonly ExtractedPdfRule[],
): Promise<PdfImportExtractionResult> {
  try {
    return await photinoBridge.invoke<PdfImportExtractionResult>(
      'standards.recheckCloudOcr',
      { fileName, rules },
    );
  } catch (error) {
    if (!isMissingIpcMockOrHandler(error)) {
      throw error;
    }
    if (mockCloudChecksRemaining > 0) {
      mockCloudChecksRemaining -= 1;
    }
    const updatedRules = rules.map((rule) => {
      if (rule.confidenceLevel === 'high') {
        return rule;
      }
      return {
        ...rule,
        selected: true,
        confidencePercent: Math.max(rule.confidencePercent, 91),
        confidenceLevel: 'high' as const,
        isCloudRescanned: true,
      };
    });
    return {
      fileName,
      usedCloudOcr: true,
      cloudChecksRemaining: mockCloudChecksRemaining,
      rules: updatedRules,
    };
  }
}

export async function confirmPdfRulesToProfile(
  input: ConfirmPdfRulesInput,
): Promise<StandardsProfileItem> {
  try {
    return await photinoBridge.invoke<StandardsProfileItem>(
      'standards.confirmPdfRules',
      input,
    );
  } catch (error) {
    if (!isMissingIpcMockOrHandler(error)) {
      throw error;
    }

    const index = mockProfilesStore.findIndex((p) => p.id === input.profileId);
    const target = index >= 0 ? mockProfilesStore[index] : mockProfilesStore[0];
    const nextDefaults: Record<string, number> = {
      ...(target.profile.defaults as unknown as Record<string, number>),
    };
    const nextLayers: Record<string, string[]> = {
      ...(target.profile.layerMappings as unknown as Record<string, string[]>),
    };

    for (const rule of input.rules) {
      if (!rule.selected) continue;
      if (rule.targetKind === 'layer') {
        const current = nextLayers[rule.targetField] ?? [];
        if (rule.targetValue && !current.includes(rule.targetValue)) {
          nextLayers[rule.targetField] = [...current, rule.targetValue];
        }
      } else if (rule.targetKind === 'default') {
        const numericValue = Number(rule.targetValue);
        if (Number.isFinite(numericValue) && numericValue > 0) {
          nextDefaults[rule.targetField] = numericValue;
        }
      }
    }

    const updatedProfile: FirmProfile = {
      ...target.profile,
      defaults: nextDefaults as unknown as FirmProfileDefaults,
      layerMappings: nextLayers as unknown as FirmProfileLayerMappings,
    };

    const updatedItem: StandardsProfileItem = {
      ...target,
      profile: updatedProfile,
    };

    if (index >= 0) {
      mockProfilesStore[index] = updatedItem;
    }

    return { ...updatedItem, profile: structuredClone(updatedItem.profile) };
  }
}
