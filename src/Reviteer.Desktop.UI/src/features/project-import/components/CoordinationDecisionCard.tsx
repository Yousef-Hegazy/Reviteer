import { AlertCircle, AlertTriangle, CheckCircle2, Compass, GitBranch, Loader2 } from 'lucide-react';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import {
  CoordinationEvidenceSheet,
  isUnitOk,
  useFileStatusText,
} from '@/features/project-import/components/CoordinationEvidenceSheet';
import { formatMeters } from '@/features/project-import/formatMeters';
import { useCoordinationDecision } from '@/features/project-import/api/useConversionPipeline';
import { useProjectImportStore } from '@/features/project-import/store/useProjectImportStore';
import { Alert, AlertDescription } from '@/shared/ui/alert';
import { Badge } from '@/shared/ui/badge';
import { Button } from '@/shared/ui/button';

interface CoordinationDecisionCardProps {
  isFetching?: boolean;
}

export function CoordinationDecisionCard({ isFetching = false }: CoordinationDecisionCardProps) {
  const { t, i18n } = useTranslation();
  const locale = i18n.resolvedLanguage ?? 'en';
  const files = useProjectImportStore((s) => s.files);
  const decision = useCoordinationDecision();
  const setEditingId = useProjectImportStore((s) => s.setEditingCoordinationFileId);
  const fileStatusText = useFileStatusText();
  const [detailsOpen, setDetailsOpen] = useState(false);

  if (files.length === 0) {
    return null;
  }

  if (!decision && isFetching) {
    return (
      <div className="flex items-center gap-2 rounded-md border border-border bg-muted px-2.5 py-2 text-xs text-muted-foreground">
        <Loader2 className="size-3.5 shrink-0 animate-spin" aria-hidden="true" />
        <span>{t('projectImport.coordination.inspecting')}</span>
      </div>
    );
  }

  if (!decision) {
    return null;
  }

  const totalXrefs = decision.files.reduce((sum, f) => sum + f.xrefCount, 0);
  const resolvedXrefs = decision.files.reduce((sum, f) => sum + f.resolvedXrefCount, 0);
  const hasOriginOffset =
    Math.abs(decision.sharedOriginMm.x) > 1e-3 ||
    Math.abs(decision.sharedOriginMm.y) > 1e-3 ||
    Math.abs(decision.sharedOriginMm.z) > 1e-3;
  const hasRotation = Math.abs(decision.trueNorthAngleDeg) > 1e-4;

  const uncertainRegions = (decision.regions ?? []).filter((r) => r.roleConfidence === 'Uncertain');
  const firstBlockedSummary = decision.files.find(
    (s) =>
      s.unitStatus === 'UnitlessNeedsScale' ||
      s.unitStatus === 'ContradictoryUnits' ||
      s.blockingReasons.length > 0,
  );
  const firstBlockedFile = firstBlockedSummary
    ? files.find((f) => f.path.toLowerCase() === firstBlockedSummary.path.toLowerCase()) ?? files[0]
    : files[0] ?? null;

  const statusBadgeClass = !decision.canBuild
    ? 'border-status-red-border bg-status-red-bg text-status-red'
    : decision.alignmentStatus === 'Rebased' || uncertainRegions.length > 0
      ? 'border-status-amber-border bg-status-amber-bg text-status-amber'
      : 'border-status-green-border bg-status-green-bg text-status-green';

  const statusText = !decision.canBuild
    ? t('projectImport.coordination.statusBlocked')
    : decision.alignmentStatus === 'Rebased'
      ? t('projectImport.coordination.statusRebased')
      : t('projectImport.coordination.statusVerified');

  return (
    <section
      className="min-w-0 space-y-2 rounded-md border border-border bg-muted p-2.5 text-xs"
      aria-label={t('projectImport.coordination.decisionTitle')}
      data-testid="coordination-decision-card"
    >
      <div className="flex items-center justify-between gap-2">
        <div className="flex min-w-0 items-center gap-1.5">
          <Compass className="size-3.5 shrink-0 text-primary" aria-hidden="true" />
          <h3 className="truncate text-xs font-semibold text-foreground">
            {t('projectImport.coordination.decisionTitle')}
          </h3>
        </div>
        <Badge variant="outline" className={`shrink-0 rounded-sm font-mono text-xs ${statusBadgeClass}`}>
          {statusText}
        </Badge>
      </div>

      <div className="flex items-center justify-between gap-2" data-testid="coordination-summary-line">
        <p className="min-w-0 text-sm font-medium text-foreground">
          {!decision.canBuild
            ? t('projectImport.coordination.summaryBlocked')
            : decision.alignmentStatus === 'Rebased'
              ? t('projectImport.coordination.summaryRebased')
              : uncertainRegions.length > 0
                ? t('projectImport.coordination.summaryUncertain')
                : t('projectImport.coordination.summaryOk')}
        </p>
        <Button type="button" size="xs" variant="outline" className="shrink-0" onClick={() => setDetailsOpen(true)}>
          {t('projectImport.coordination.reviewDetails')}
        </Button>
      </div>
      <CoordinationEvidenceSheet decision={decision} open={detailsOpen} onOpenChange={setDetailsOpen} />

      <ul className="space-y-1">
        {decision.files.map((summary) => {
          const queued = files.find((f) => f.path.toLowerCase() === summary.path.toLowerCase());
          const unitOk = isUnitOk(summary);
          return (
            <li
              key={summary.fileId}
              className="flex items-center justify-between gap-2 rounded-sm border border-border bg-card px-2 py-1"
            >
              <div className="min-w-0">
                <p className="truncate font-medium text-foreground">
                  {`${summary.fileName} · ${t(`projectImport.coordination.roles.${summary.role}`)}`}
                </p>
                <p className="truncate text-xs text-muted-foreground">
                  {fileStatusText(summary)}
                </p>
              </div>
              <div className="flex shrink-0 items-center gap-1">
                {unitOk ? (
                  <CheckCircle2 className="size-3.5 text-status-green" aria-hidden="true" />
                ) : (
                  queued && (
                    <Button
                      type="button"
                      size="xs"
                      variant="outline"
                      onClick={() => setEditingId(queued.id)}
                    >
                      {t('projectImport.coordination.resolveAction')}
                    </Button>
                  )
                )}
              </div>
            </li>
          );
        })}
      </ul>

      {(hasOriginOffset || hasRotation || totalXrefs > 0) && (
        <div className="space-y-0.5 font-mono text-xs text-muted-foreground tabular-nums">
          {hasOriginOffset && (
            <p className="truncate">
              {t('projectImport.coordination.sharedOrigin', {
                x: Math.round(decision.sharedOriginMm.x),
                y: Math.round(decision.sharedOriginMm.y),
                z: Math.round(decision.sharedOriginMm.z),
              })}
            </p>
          )}
          {hasRotation && (
            <p>{t('projectImport.coordination.trueNorth', { deg: decision.trueNorthAngleDeg.toFixed(2) })}</p>
          )}
          {totalXrefs > 0 && (
            <p className="flex items-center gap-1">
              <GitBranch className="size-3 shrink-0" aria-hidden="true" />
              <span>
                {t('projectImport.coordination.xrefSummary', {
                  resolved: resolvedXrefs,
                  total: totalXrefs,
                })}
              </span>
            </p>
          )}
        </div>
      )}

      {decision.levelAssignments && decision.levelAssignments.length > 0 && (
        <div className="space-y-1 border-t border-border pt-2" data-testid="level-assignments-preview">
          <p className="text-xs font-semibold text-foreground">
            {t('projectImport.coordination.levelAssignmentsTitle')}
          </p>
          <ul className="space-y-1">
            {decision.levelAssignments.map((level) => (
              <li
                key={level.levelId}
                className="flex items-center justify-between gap-2 rounded-sm border border-border bg-card px-2 py-1"
              >
                <div className="min-w-0">
                  <p className="truncate font-medium text-foreground">
                    {t('projectImport.coordination.levelSummary', {
                      name: level.levelName,
                      elevation: formatMeters(level.elevationMm, locale),
                      height: formatMeters(level.floorToFloorHeightMm, locale),
                    })}
                  </p>
                  <p className="truncate font-mono text-xs text-muted-foreground">
                    {level.datumEvidence}
                  </p>
                </div>
                <Badge
                  variant="outline"
                  className={`shrink-0 rounded-sm font-mono text-xs ${
                    level.usesProfileDefault
                      ? 'border-status-amber-border bg-status-amber-bg text-status-amber'
                      : 'border-status-green-border bg-status-green-bg text-status-green'
                  }`}
                >
                  {level.usesProfileDefault
                    ? t('projectImport.coordination.datumProfileDefault')
                    : t('projectImport.coordination.datumExtracted')}
                </Badge>
              </li>
            ))}
          </ul>
        </div>
      )}

      {uncertainRegions.length > 0 && (
        <Alert
          data-testid="uncertain-roles-alert"
          className="min-w-0 border-status-amber-border bg-status-amber-bg px-2.5 py-2 text-status-amber"
        >
          <AlertTriangle className="size-3.5 shrink-0" aria-hidden="true" />
          <AlertDescription className="min-w-0 space-y-1.5 text-xs text-status-amber">
            <p className="font-semibold">{t('projectImport.coordination.uncertainRolesTitle')}</p>
            <ul className="space-y-1.5">
              {uncertainRegions.map((region) => {
                const targetFile = files.find(
                  (f) => f.path.toLowerCase() === region.filePath.toLowerCase(),
                );
                return (
                  <li
                    key={`${region.filePath}:${region.regionId}`}
                    className="flex items-start justify-between gap-2 whitespace-normal break-words"
                  >
                    <span className="min-w-0 flex-1">
                      <span className="font-mono font-medium">{region.regionId}</span>
                      {region.sampleText ? ` (${region.sampleText})` : ''} ·{' '}
                      {t(`projectImport.coordination.regionRoles.${region.role}`)}:{' '}
                      {region.roleUncertaintyReason ?? region.roleEvidence}
                    </span>
                    {targetFile && (
                      <Button
                        type="button"
                        size="xs"
                        variant="outline"
                        className="shrink-0"
                        title={t('projectImport.coordination.configureFile', { name: targetFile.name })}
                        onClick={() => setEditingId(targetFile.id)}
                      >
                        {t('projectImport.coordination.editRoleAction')}
                      </Button>
                    )}
                  </li>
                );
              })}
            </ul>
          </AlertDescription>
        </Alert>
      )}

      {!decision.canBuild && decision.blockingReasons.length > 0 && (
        <Alert
          variant="destructive"
          className="min-w-0 border-status-red-border bg-status-red-bg px-2.5 py-2 text-status-red"
        >
          <AlertCircle className="size-3.5 shrink-0" aria-hidden="true" />
          <AlertDescription className="min-w-0 space-y-1.5 text-xs text-status-red">
            <p className="font-semibold">{t('projectImport.coordination.blockingTitle')}</p>
            <ul className="list-disc space-y-0.5 ps-4">
              {decision.blockingReasons.map((reason) => (
                <li key={reason} className="whitespace-normal break-words">
                  {reason}
                </li>
              ))}
            </ul>
            {firstBlockedFile && (
              <Button
                type="button"
                size="xs"
                variant="outline"
                onClick={() => setEditingId(firstBlockedFile.id)}
              >
                {t('projectImport.coordination.configure')}
              </Button>
            )}
          </AlertDescription>
        </Alert>
      )}
    </section>
  );
}
