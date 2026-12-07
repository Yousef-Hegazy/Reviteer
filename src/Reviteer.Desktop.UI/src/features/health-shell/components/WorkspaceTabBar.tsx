import { MessageSquare, Shapes } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { useWorkspaceTabStore } from '@/features/health-shell/store/useWorkspaceTabStore';
import { Tabs, TabsList, TabsTrigger } from '@/shared/ui/tabs';

/** Guided-mode switch between the full-width chat and the drawing preview. */
export function WorkspaceTabBar() {
  const { t } = useTranslation();
  const tab = useWorkspaceTabStore((s) => s.tab);
  const setTab = useWorkspaceTabStore((s) => s.setTab);

  return (
    <div className="flex shrink-0 items-center border-b border-border bg-card px-3 py-1.5">
      <Tabs
        value={tab}
        onValueChange={(value) => {
          if (value === 'chat' || value === 'preview') setTab(value);
        }}
      >
        <TabsList>
          <TabsTrigger value="chat" className="gap-1.5">
            <MessageSquare aria-hidden="true" />
            {t('workspace.tabChat')}
          </TabsTrigger>
          <TabsTrigger value="preview" className="gap-1.5">
            <Shapes aria-hidden="true" />
            {t('workspace.tabPreview')}
          </TabsTrigger>
        </TabsList>
      </Tabs>
    </div>
  );
}
