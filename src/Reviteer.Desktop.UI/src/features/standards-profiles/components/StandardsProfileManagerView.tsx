import { AlertCircle, RefreshCw } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { useStandardsProfilesQuery } from '@/features/standards-profiles/api/useStandardsQueries';
import { NewProfileDialog } from '@/features/standards-profiles/components/NewProfileDialog';
import { PdfRuleReviewSheet } from '@/features/standards-profiles/components/PdfRuleReviewSheet';
import { ProfileRail } from '@/features/standards-profiles/components/ProfileRail';
import { StandardsEditor } from '@/features/standards-profiles/components/StandardsEditor';
import { useStandardsStore } from '@/features/standards-profiles/store/useStandardsStore';
import { Alert, AlertDescription, AlertTitle } from '@/shared/ui/alert';
import { Button } from '@/shared/ui/button';
import { Skeleton } from '@/shared/ui/skeleton';
import { Tabs, TabsContent, TabsList, TabsTrigger } from '@/shared/ui/tabs';
import { RevitTemplateLibraryView } from '@/features/standards-profiles/components/RevitTemplateLibraryView';

export function StandardsProfileManagerView() {
  const { t } = useTranslation();
  const { data: profiles = [], isLoading, isError, error, refetch } =
    useStandardsProfilesQuery();
  const selectedProfileId = useStandardsStore((s) => s.selectedProfileId);

  if (isLoading && profiles.length === 0) {
    return (
      <div className="flex min-h-0 flex-1 gap-6 p-6">
        <Skeleton className="h-full w-[260px]" />
        <Skeleton className="h-full flex-1" />
      </div>
    );
  }

  if (isError || profiles.length === 0) {
    return (
      <div
        data-testid="standards-view"
        className="flex min-h-0 flex-1 items-center justify-center bg-background p-8 text-start"
      >
        <Alert className="max-w-md">
          <AlertCircle className="h-4 w-4" aria-hidden="true" />
          <AlertTitle>{t('standards.error.title')}</AlertTitle>
          <AlertDescription className="mt-2 space-y-3">
            <p className="text-xs text-muted-foreground">
              {error instanceof Error
                ? error.message
                : t('standards.error.description')}
            </p>
            <Button
              type="button"
              variant="outline"
              size="sm"
              onClick={() => void refetch()}
            >
              <RefreshCw className="me-1.5 h-3.5 w-3.5" aria-hidden="true" />
              {t('standards.actions.retry')}
            </Button>
          </AlertDescription>
        </Alert>
      </div>
    );
  }

  const activeItem =
    profiles.find((p) => p.id === selectedProfileId) ?? profiles[0];

  return (
    <div
      data-testid="standards-view"
      className="flex min-h-0 flex-1 flex-col overflow-hidden bg-background"
    >
      <Tabs defaultValue="profiles" className="flex min-h-0 flex-1 flex-col gap-0">
        <TabsList className="mx-4 my-2 self-start">
          <TabsTrigger value="profiles">{t('standards.templates.profiles')}</TabsTrigger>
          <TabsTrigger value="templates">{t('standards.templates.title')}</TabsTrigger>
        </TabsList>
        <TabsContent value="profiles" className="flex min-h-0 flex-1 overflow-hidden">
          <ProfileRail profiles={profiles} />
      <StandardsEditor
        key={activeItem.id}
        item={activeItem}
        fallbackProfileId={profiles[0].id}
      />
          <NewProfileDialog profiles={profiles} />
          <PdfRuleReviewSheet />
        </TabsContent>
        <TabsContent value="templates" className="flex min-h-0 flex-1 overflow-hidden">
          <RevitTemplateLibraryView />
        </TabsContent>
      </Tabs>
    </div>
  );
}
