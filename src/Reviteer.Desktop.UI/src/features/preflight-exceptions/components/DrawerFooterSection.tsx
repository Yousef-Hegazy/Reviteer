import { AlertCircle, ChevronDown } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { Tier1RemapPanel } from '@/features/preflight-exceptions/components/Tier1RemapPanel';
import { Tier2TolerancePanel } from '@/features/preflight-exceptions/components/Tier2TolerancePanel';
import { Tier3WallTypePanel } from '@/features/preflight-exceptions/components/Tier3WallTypePanel';
import { usePreflightStore } from '@/features/preflight-exceptions/store/usePreflightStore';
import type { PreflightExceptionItem, TierTab } from '@/features/preflight-exceptions/types';
import { Alert, AlertDescription } from '@/shared/ui/alert';
import { Badge } from '@/shared/ui/badge';
import { Button } from '@/shared/ui/button';
import { SheetFooter } from '@/shared/ui/sheet';
import { Tabs, TabsContent, TabsList, TabsTrigger } from '@/shared/ui/tabs';

interface DrawerEditorPaneProps {
  selectedItem: PreflightExceptionItem | null;
  layerMatchCount: number;
}

export function DrawerEditorPane({ selectedItem, layerMatchCount }: DrawerEditorPaneProps) {
  const { t } = useTranslation();
  const setEditorOpen = usePreflightStore((s) => s.setEditorOpen);
  const activeTier = usePreflightStore((s) => s.activeTier);
  const setActiveTier = usePreflightStore((s) => s.setActiveTier);

  return (
    <div data-testid="mapping-editor-pane" className="max-h-[38%] shrink-0 overflow-y-auto border-t bg-muted px-4 py-2.5">
      <div className="mb-2 flex items-center justify-end">
        <Button type="button" size="xs" variant="ghost" onClick={() => setEditorOpen(false)} className="h-6 gap-1 text-xs">
          <ChevronDown className="size-3" aria-hidden="true" />
          <span>{t('preflight.hideEditor')}</span>
        </Button>
      </div>
      <Tabs value={activeTier} onValueChange={(v) => setActiveTier(v as TierTab)}>
        <TabsList className="grid w-full grid-cols-3">
          <TabsTrigger value="tier1" className="text-xs">
            {t('preflight.tiers.tier1')}
          </TabsTrigger>
          <TabsTrigger value="tier2" className="text-xs">
            {t('preflight.tiers.tier2')}
          </TabsTrigger>
          <TabsTrigger value="tier3" className="text-xs">
            {t('preflight.tiers.tier3')}
          </TabsTrigger>
        </TabsList>
        <TabsContent value="tier1" className="mt-2">
          <Tier1RemapPanel item={selectedItem} layerMatchCount={layerMatchCount} />
        </TabsContent>
        <TabsContent value="tier2" className="mt-2">
          <Tier2TolerancePanel />
        </TabsContent>
        <TabsContent value="tier3" className="mt-2">
          <Tier3WallTypePanel item={selectedItem} />
        </TabsContent>
      </Tabs>
    </div>
  );
}

interface DrawerFooterSectionProps {
  activeBlockedReason: string | null;
  isBuildSubmitting: boolean;
  isResetPending: boolean;
  isLoadingDiagnostics: boolean;
  isRefreshingDiagnostics: boolean;
  isDiagnosticsError: boolean;
  needsValidation: boolean;
  isScopeBlocked: boolean;
  isAcceptPending: boolean;
  includedLabel: string;
  buildLabel: string;
  onReset: () => void;
  onAcceptAndBuild: () => void;
}

export function DrawerFooterSection({
  activeBlockedReason,
  isBuildSubmitting,
  isResetPending,
  isLoadingDiagnostics,
  isRefreshingDiagnostics,
  isDiagnosticsError,
  needsValidation,
  isScopeBlocked,
  isAcceptPending,
  includedLabel,
  buildLabel,
  onReset,
  onAcceptAndBuild,
}: DrawerFooterSectionProps) {
  const { t } = useTranslation();
  return (
    <SheetFooter className="shrink-0 flex-col items-stretch gap-2 border-t bg-muted p-4">
      {activeBlockedReason && (
        <Alert className="border-status-amber-border bg-status-amber-bg px-2.5 py-2 text-status-amber">
          <AlertCircle className="size-3.5 shrink-0" aria-hidden="true" />
          <AlertDescription className="text-xs text-status-amber">{activeBlockedReason}</AlertDescription>
        </Alert>
      )}
      <div className="flex flex-wrap items-center gap-2">
        <Button
          type="button"
          size="sm"
          variant="outline"
          disabled={isBuildSubmitting || isResetPending}
          onClick={onReset}
          className="text-xs"
        >
          {t('preflight.resetOverrides')}
        </Button>
        {!isLoadingDiagnostics && !isDiagnosticsError && !needsValidation && (
          <Badge variant="secondary" data-testid="build-included-count" className="shrink-0 font-mono text-xs tabular-nums">
            {includedLabel}
          </Badge>
        )}
        <Button
          type="button"
          size="sm"
          variant="default"
          disabled={
            isBuildSubmitting || isLoadingDiagnostics || isRefreshingDiagnostics || isScopeBlocked || isAcceptPending
          }
          onClick={onAcceptAndBuild}
          className="flex-1 text-xs"
        >
          {buildLabel}
        </Button>
      </div>
    </SheetFooter>
  );
}
