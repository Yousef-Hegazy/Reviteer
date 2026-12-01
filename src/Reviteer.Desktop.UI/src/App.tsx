import { DirectionProvider } from '@radix-ui/react-direction';
import { FileBarChart2, Layers3 } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { EnvironmentHealthAlert } from '@/features/environment-health/components/EnvironmentHealth';
import { HealthShell } from '@/features/health-shell/components/HealthShell';
import { ProjectImportSidebar } from '@/features/project-import/components/ProjectImportSidebar';
import { SettingsView } from '@/features/settings/components/SettingsView';
import { ViewportCanvas } from '@/features/viewport-3d/components/ViewportCanvas';
import { getLocaleDirection, useShellStore } from '@/shared/stores/useShellStore';
import { Badge } from '@/shared/ui/badge';
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from '@/shared/ui/card';
import { cn } from '@/shared/ui/cn';
import { Toaster } from '@/shared/ui/sonner';
import { TooltipProvider } from '@/shared/ui/tooltip';

interface ViewPlaceholderProps {
  title: string;
  description: string;
  milestoneTag: string;
  icon: 'standards' | 'reports';
}

function ViewPlaceholder({ title, description, milestoneTag, icon }: ViewPlaceholderProps) {
  const Icon = icon === 'standards' ? Layers3 : FileBarChart2;

  return (
    <section
      aria-label={title}
      className="flex min-h-0 flex-1 items-center justify-center overflow-y-auto bg-background p-6"
    >
      <Card className="w-full max-w-md text-start">
        <CardHeader className="space-y-2">
          <div className="flex items-center justify-between gap-2">
            <div className="flex h-9 w-9 items-center justify-center rounded-md bg-accent text-accent-foreground">
              <Icon className="h-4 w-4" aria-hidden="true" />
            </div>
            <Badge variant="secondary" className="font-mono text-[11px]">
              {milestoneTag}
            </Badge>
          </div>
          <CardTitle>{title}</CardTitle>
          <CardDescription>{description}</CardDescription>
        </CardHeader>
        <CardContent />
      </Card>
    </section>
  );
}

export function App() {
  const { t } = useTranslation();
  const locale = useShellStore((s) => s.locale);
  const theme = useShellStore((s) => s.theme);
  const activeView = useShellStore((s) => s.activeView);
  const dir = getLocaleDirection(locale);

  return (
    <DirectionProvider dir={dir}>
      <TooltipProvider>
        <div
          dir={dir}
          className="flex h-screen w-screen flex-col overflow-hidden bg-background text-foreground"
        >
          <HealthShell />
          <main className="relative flex min-h-0 flex-1 overflow-hidden">
            <div
              data-testid="workspace-view"
              aria-hidden={activeView !== 'workspace'}
              className={cn(
                'flex min-h-0 flex-1 overflow-hidden',
                activeView !== 'workspace' && 'hidden',
              )}
            >
              <ProjectImportSidebar />
              <div className="flex min-h-0 min-w-0 flex-1 flex-col overflow-hidden">
                <EnvironmentHealthAlert />
                <ViewportCanvas />
              </div>
            </div>

            {activeView === 'standards' && (
              <ViewPlaceholder
                icon="standards"
                title={t('placeholders.standards.title')}
                description={t('placeholders.standards.description')}
                milestoneTag={t('placeholders.standards.tag')}
              />
            )}

            {activeView === 'reports' && (
              <ViewPlaceholder
                icon="reports"
                title={t('placeholders.reports.title')}
                description={t('placeholders.reports.description')}
                milestoneTag={t('placeholders.reports.tag')}
              />
            )}

            {activeView === 'settings' && (
              <section
                aria-label={t('nav.settings')}
                className="flex min-h-0 flex-1 overflow-y-auto bg-background p-6"
              >
                <SettingsView />
              </section>
            )}
          </main>
        </div>
        <Toaster theme={theme} dir={dir} />
      </TooltipProvider>
    </DirectionProvider>
  );
}

export default App;
