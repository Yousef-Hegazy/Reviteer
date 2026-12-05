import { create } from 'zustand';
import type {
  ExtractedPdfRule,
  LayerMappingStatus,
  PdfImportExtractionResult,
  StandardsEditorTab,
} from '@/features/standards-profiles/types';

export type LayerStatusFilter = 'all' | LayerMappingStatus;

interface StandardsState {
  selectedProfileId: string;
  activeTab: StandardsEditorTab;
  searchQuery: string;
  statusFilter: LayerStatusFilter;
  isNewProfileDialogOpen: boolean;
  isPdfDrawerOpen: boolean;
  pdfFileName: string;
  pdfFilePath: string;
  usedCloudOcr: boolean;
  cloudChecksRemaining: number | null;
  cloudOcrAvailable: boolean;
  extractedRules: ExtractedPdfRule[];
  setSelectedProfileId: (id: string) => void;
  setActiveTab: (tab: StandardsEditorTab) => void;
  setSearchQuery: (query: string) => void;
  setStatusFilter: (filter: LayerStatusFilter) => void;
  openNewProfileDialog: () => void;
  closeNewProfileDialog: () => void;
  openPdfDrawer: (result: PdfImportExtractionResult) => void;
  closePdfDrawer: () => void;
  toggleRuleSelected: (ruleId: string) => void;
  toggleAllRulesSelected: (selected: boolean) => void;
  updateRuleTarget: (ruleId: string, targetField: string, targetValue: string) => void;
  applyRescanResult: (result: PdfImportExtractionResult) => void;
  reset: () => void;
}

const INITIAL_STATE = {
  selectedProfileId: '',
  activeTab: 'layers' as StandardsEditorTab,
  searchQuery: '',
  statusFilter: 'all' as LayerStatusFilter,
  isNewProfileDialogOpen: false,
  isPdfDrawerOpen: false,
  pdfFileName: '',
  pdfFilePath: '',
  usedCloudOcr: false,
  cloudChecksRemaining: null,
  cloudOcrAvailable: false,
  extractedRules: [] as ExtractedPdfRule[],
};

export const useStandardsStore = create<StandardsState>((set) => ({
  ...INITIAL_STATE,
  setSelectedProfileId: (selectedProfileId) => set({ selectedProfileId }),
  setActiveTab: (activeTab) => set({ activeTab }),
  setSearchQuery: (searchQuery) => set({ searchQuery }),
  setStatusFilter: (statusFilter) => set({ statusFilter }),
  openNewProfileDialog: () => set({ isNewProfileDialogOpen: true }),
  closeNewProfileDialog: () => set({ isNewProfileDialogOpen: false }),
  openPdfDrawer: (result) =>
    set({
      isPdfDrawerOpen: true,
      pdfFileName: result.fileName,
      pdfFilePath: result.filePath,
      usedCloudOcr: result.usedCloudOcr,
      cloudChecksRemaining: result.cloudChecksRemaining,
      cloudOcrAvailable: result.cloudOcrAvailable ?? false,
      extractedRules: [...result.rules],
    }),
  closePdfDrawer: () => set({ isPdfDrawerOpen: false }),
  toggleRuleSelected: (ruleId) =>
    set((state) => ({
      extractedRules: state.extractedRules.map((rule) =>
        rule.id === ruleId ? { ...rule, selected: !rule.selected } : rule,
      ),
    })),
  toggleAllRulesSelected: (selected) =>
    set((state) => ({
      extractedRules: state.extractedRules.map((rule) => ({ ...rule, selected })),
    })),
  updateRuleTarget: (ruleId, targetField, targetValue) =>
    set((state) => ({
      extractedRules: state.extractedRules.map((rule) =>
        rule.id === ruleId
          ? {
              ...rule,
              targetField,
              targetValue,
              selected: false,
            }
          : rule,
      ),
    })),
  applyRescanResult: (result) =>
    set({
      usedCloudOcr: result.usedCloudOcr,
      cloudChecksRemaining: result.cloudChecksRemaining,
      cloudOcrAvailable: result.cloudOcrAvailable ?? false,
      extractedRules: [...result.rules],
    }),
  reset: () => set(INITIAL_STATE),
}));
