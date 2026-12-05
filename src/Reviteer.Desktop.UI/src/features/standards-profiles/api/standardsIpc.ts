import type {
  ConfirmPdfRulesInput,
  PdfImportExtractionResult,
  SaveStandardsProfileInput,
  StandardsProfileItem,
} from '@/features/standards-profiles/types';
import { photinoBridge } from '@/shared/bridge/photinoBridge';

export async function listStandardsProfiles(): Promise<readonly StandardsProfileItem[]> {
  const result = await photinoBridge.invoke<StandardsProfileItem[]>(
    'standards.listProfiles',
  );
  return Array.isArray(result) ? result : [];
}

export async function saveStandardsProfile(
  input: SaveStandardsProfileInput,
): Promise<StandardsProfileItem> {
  return photinoBridge.invoke<StandardsProfileItem>('profiles.save', input);
}

export async function deleteStandardsProfile(profileId: string): Promise<void> {
  await photinoBridge.invoke<void>('standards.deleteProfile', { profileId });
}

export async function importPdfStandards(
  filePath?: string,
): Promise<PdfImportExtractionResult | null> {
  const result = await photinoBridge.invoke<PdfImportExtractionResult | null>(
    'standards.importPdf',
    filePath ? { filePath } : {},
    300_000,
  );
  return result ?? null;
}

export async function rescanLowConfidencePdfRules(
  filePath: string,
  pageNumbers: readonly number[],
): Promise<PdfImportExtractionResult> {
  return photinoBridge.invoke<PdfImportExtractionResult>(
    'standards.recheckCloudOcr',
    { filePath, pageNumbers, cloudConsent: true },
    300_000,
  );
}

export async function confirmPdfRulesToProfile(
  input: ConfirmPdfRulesInput,
): Promise<StandardsProfileItem> {
  return photinoBridge.invoke<StandardsProfileItem>(
    'standards.confirmPdfRules',
    input,
  );
}
