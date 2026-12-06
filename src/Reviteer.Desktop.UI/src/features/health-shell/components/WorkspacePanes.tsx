import { useEffect } from 'react';
import { useTranslation } from 'react-i18next';
import { GuidedConversionPanel } from '@/features/guided-conversion/components/GuidedConversionPanel';
import { useNarrowViewport } from '@/features/health-shell/hooks/useNarrowViewport';
import { ResizablePane } from '@/features/health-shell/components/ResizablePane';
import {
  GUIDED_WIDTH,
  SIDEBAR_WIDTH,
  usePaneLayoutStore,
} from '@/features/health-shell/store/usePaneLayoutStore';
import { ProjectImportSidebar } from '@/features/project-import/components/ProjectImportSidebar';
import { useProjectImportStore } from '@/features/project-import/store/useProjectImportStore';

interface PaneSlotProps {
  rtl: boolean;
}

/** Import sidebar: resizable on wide windows, overlay drawer below ~1100 px. */
export function SidebarSlot({ rtl, backgroundOnly }: PaneSlotProps & { backgroundOnly: boolean }) {
  const { t } = useTranslation();
  const narrow = useNarrowViewport();
  const collapsed = useProjectImportStore((s) => s.isCollapsed);
  const toggleCollapsed = useProjectImportStore((s) => s.toggleCollapsed);
  const width = usePaneLayoutStore((s) => s.sidebarWidth);
  const setWidth = usePaneLayoutStore((s) => s.setSidebarWidth);

  useEffect(() => {
    if (narrow && !collapsed && !backgroundOnly) toggleCollapsed();
    // Collapse once when the window shrinks; the user may re-open it as an overlay afterwards.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [narrow]);

  if (backgroundOnly || collapsed) return <ProjectImportSidebar backgroundOnly={backgroundOnly} />;

  if (narrow) {
    return (
      <div className="relative w-12 shrink-0" data-testid="sidebar-overlay-anchor">
        <div
          className="absolute inset-y-0 start-0 z-20 flex shadow-xl"
          style={{ width: 'min(85vw, 340px)' }}
        >
          <ProjectImportSidebar />
        </div>
      </div>
    );
  }

  return (
    <ResizablePane
      side="start"
      width={width}
      min={SIDEBAR_WIDTH.min}
      max={SIDEBAR_WIDTH.max}
      label={t('app.paneResizeSidebar')}
      rtl={rtl}
      onWidthChange={setWidth}
    >
      <ProjectImportSidebar />
    </ResizablePane>
  );
}

/** Guided assistant panel: resizable on wide windows, overlay drawer below ~1100 px. */
export function GuidedSlot({ rtl }: PaneSlotProps) {
  const { t } = useTranslation();
  const narrow = useNarrowViewport();
  const width = usePaneLayoutStore((s) => s.guidedWidth);
  const setWidth = usePaneLayoutStore((s) => s.setGuidedWidth);

  if (narrow) {
    return (
      <div
        className="absolute inset-y-0 end-0 z-20 flex shadow-xl"
        style={{ width: 'min(90vw, 420px)' }}
        data-testid="guided-overlay"
      >
        <GuidedConversionPanel />
      </div>
    );
  }

  return (
    <ResizablePane
      side="end"
      width={width}
      min={GUIDED_WIDTH.min}
      max={GUIDED_WIDTH.max}
      label={t('app.paneResizeGuided')}
      rtl={rtl}
      onWidthChange={setWidth}
    >
      <GuidedConversionPanel />
    </ResizablePane>
  );
}
