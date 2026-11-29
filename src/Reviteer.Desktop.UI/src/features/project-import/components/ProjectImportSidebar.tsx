import { CheckSquare, PanelLeftClose, PanelLeftOpen, Zap } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import {
  useConversionPollQuery,
  useStartConversionMutation,
  useValidateConversionMutation,
} from '@/features/project-import/api/useConversionPipeline';
import { useFirmProfilesQuery } from '@/features/project-import/api/useFirmProfilesQuery';
import { BuildProgressSection } from '@/features/project-import/components/BuildProgressSection';
import { CadIntakeSection } from '@/features/project-import/components/CadIntakeSection';
import { FirmProfileSection } from '@/features/project-import/components/FirmProfileSection';
import { ProfileRulesSheet } from '@/features/project-import/components/ProfileRulesSheet';
import { useProjectImportStore } from '@/features/project-import/store/useProjectImportStore';
import type { ConversionStartRequest, SidebarTab } from '@/features/project-import/types';
import { LayerControls } from '@/features/viewport-3d/components/LayerControls';
import { Button } from '@/shared/ui/button';
import { ScrollArea } from '@/shared/ui/scroll-area';
import { Tabs, TabsContent, TabsList, TabsTrigger } from '@/shared/ui/tabs';
import { Tooltip, TooltipContent, TooltipTrigger } from '@/shared/ui/tooltip';

export function ProjectImportSidebar() {
  const { t } = useTranslation();

  const activeTab = useProjectImportStore((s) => s.activeTab);
  const isCollapsed = useProjectImportStore((s) => s.isCollapsed);
  const files = useProjectImportStore((s) => s.files);
  const selectedProfileId = useProjectImportStore((s) => s.selectedProfileId);
  const outputPath = useProjectImportStore((s) => s.outputPath);
  const jobStatus = useProjectImportStore((s) => s.jobStatus);

  const setActiveTab = useProjectImportStore((s) => s.setActiveTab);
  const toggleCollapsed = useProjectImportStore((s) => s.toggleCollapsed);

  const { data: profiles = [] } = useFirmProfilesQuery();
  const validateMutation = useValidateConversionMutation();
  const startMutation = useStartConversionMutation();
  useConversionPollQuery();

  const selectedProfile = profiles.find((p) => p.id === selectedProfileId) ?? profiles[0];
  const isBusy = jobStatus === 'running' || jobStatus === 'validating';
  const canExecute = files.length > 0 && Boolean(selectedProfile) && !isBusy;

  const buildRequest = (): ConversionStartRequest | null => {
    if (!selectedProfile || files.length === 0) {
      return null;
    }
    return {
      cadPaths: files.map((file) => file.path),
      profilePath: selectedProfile.path,
      templatePath: selectedProfile.templatePath,
      outputPath,
    };
  };

  const handleConvert = () => {
    const request = buildRequest();
    if (request) {
      startMutation.mutate(request);
    }
  };

  const handleValidate = () => {
    const request = buildRequest();
    if (request) {
      validateMutation.mutate(request);
    }
  };

  if (isCollapsed) {
    return (
      <aside
        aria-label={t('projectImport.sidebarLabel')}
        className="flex h-full w-12 shrink-0 flex-col items-center border-e border-border bg-card py-2.5"
      >
        <Tooltip>
          <TooltipTrigger asChild>
            <Button
              type="button"
              variant="ghost"
              size="icon-sm"
              onClick={toggleCollapsed}
              aria-label={t('projectImport.expandSidebar')}
            >
              <PanelLeftOpen className="size-4 rtl:rotate-180" />
            </Button>
          </TooltipTrigger>
          <TooltipContent side="right">{t('projectImport.expandSidebar')}</TooltipContent>
        </Tooltip>
      </aside>
    );
  }

  return (
    <aside
      aria-label={t('projectImport.sidebarLabel')}
      className="flex h-full w-85 shrink-0 flex-col border-e border-border bg-card"
    >
      <Tabs
        value={activeTab}
        onValueChange={(value) => setActiveTab(value as SidebarTab)}
        className="flex min-h-0 flex-1 flex-col gap-0"
      >
        <div className="flex items-center gap-2 border-b border-border bg-muted px-2.5 py-2">
          <TabsList className="grid flex-1 grid-cols-3">
            <TabsTrigger value="import" className="text-xs">
              {t('projectImport.tabs.import')}
            </TabsTrigger>
            <TabsTrigger value="layers" className="text-xs">
              {t('projectImport.tabs.layers')}
            </TabsTrigger>
            <TabsTrigger value="audit" className="text-xs" disabled>
              {t('projectImport.tabs.audit')}
            </TabsTrigger>
          </TabsList>

          <Tooltip>
            <TooltipTrigger asChild>
              <Button
                type="button"
                variant="ghost"
                size="icon-sm"
                onClick={toggleCollapsed}
                aria-label={t('projectImport.collapseSidebar')}
              >
                <PanelLeftClose className="size-4 rtl:rotate-180" />
              </Button>
            </TooltipTrigger>
            <TooltipContent side="right">{t('projectImport.collapseSidebar')}</TooltipContent>
          </Tooltip>
        </div>

        <TabsContent value="layers" className="overflow-y-auto"><LayerControls /></TabsContent>

        <TabsContent value="import" className="flex min-h-0 flex-1 flex-col">
          <ScrollArea className="flex-1">
            <div className="space-y-3 p-3">
              <CadIntakeSection />
              <FirmProfileSection />

              <div className="flex items-center gap-2">
                <Button
                  type="button"
                  className="flex-1 text-xs"
                  disabled={!canExecute || startMutation.isPending}
                  onClick={handleConvert}
                >
                  <Zap className="size-3.5" aria-hidden="true" />
                  <span>{t('projectImport.convertAndBuild')}</span>
                </Button>

                <Button
                  type="button"
                  variant="outline"
                  className="text-xs"
                  disabled={!canExecute || validateMutation.isPending}
                  onClick={handleValidate}
                >
                  <CheckSquare className="size-3.5" aria-hidden="true" />
                  <span>{t('projectImport.validate')}</span>
                </Button>
              </div>

              <BuildProgressSection />
            </div>
          </ScrollArea>
        </TabsContent>
      </Tabs>

      <ProfileRulesSheet />
    </aside>
  );
}
