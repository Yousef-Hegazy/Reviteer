import type {
  ComplianceAdvisoryRules,
  FirmProfile,
  FirmProfileDefaults,
  FirmProfileLayerMappings,
} from '@/shared/contracts/generated';

export type StandardsEditorTab = 'layers' | 'heights' | 'advisories' | 'families';

export type ProfileCategory = 'firm' | 'preset';

export interface StandardsProfileItem {
  readonly id: string;
  readonly category: ProfileCategory;
  readonly version: string;
  readonly isReadOnlyPreset: boolean;
  readonly profile: FirmProfile;
}

export type LayerMappingStatus = 'mapped' | 'review';

export interface LayerMappingRow {
  readonly id: string;
  readonly cadLayer: string;
  readonly categoryKey: keyof FirmProfileLayerMappings;
  readonly elementLabelKey: string;
  readonly revitType: string;
  readonly status: LayerMappingStatus;
}

export type PdfRuleTargetKind = 'layer' | 'default' | 'advisory';

export type PdfRuleConfidenceLevel = 'high' | 'review' | 'low';

export interface ExtractedPdfRule {
  readonly id: string;
  readonly selected: boolean;
  readonly pageNumber: number;
  readonly sourceLabel: string;
  readonly extractedText: string;
  readonly targetKind: PdfRuleTargetKind;
  readonly targetField: string;
  readonly targetValue: string;
  readonly confidencePercent: number;
  readonly confidenceLevel: PdfRuleConfidenceLevel;
  readonly isCloudRescanned?: boolean;
}

export interface PdfImportExtractionResult {
  readonly fileName: string;
  readonly filePath: string;
  readonly usedCloudOcr: boolean;
  readonly cloudChecksRemaining: number | null;
  readonly cloudOcrAvailable?: boolean;
  readonly rules: readonly ExtractedPdfRule[];
}

export interface SaveStandardsProfileInput {
  readonly id?: string;
  readonly name: string;
  readonly version?: string;
  readonly basePresetId?: string;
  readonly defaults?: FirmProfileDefaults;
  readonly complianceAdvisories?: ComplianceAdvisoryRules;
  readonly layerMappings?: FirmProfileLayerMappings;
  readonly familyBindings?: Record<string, string>;
  readonly fallbackFamily?: string;
}

export interface ConfirmPdfRulesInput {
  readonly profileId: string;
  readonly fileName: string;
  readonly rules: readonly ExtractedPdfRule[];
}
