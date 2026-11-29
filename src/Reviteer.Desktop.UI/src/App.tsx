import { DirectionProvider } from '@radix-ui/react-direction';
import { EnvironmentHealth } from '@/features/environment-health/components/EnvironmentHealth';
import { HealthShell } from '@/features/health-shell/components/HealthShell';
import { ProjectImportSidebar } from '@/features/project-import/components/ProjectImportSidebar';
import { ViewportCanvas } from '@/features/viewport-3d/components/ViewportCanvas';
import { useShellStore } from '@/shared/stores/useShellStore';
import { Toaster } from '@/shared/ui/sonner';
import { TooltipProvider } from '@/shared/ui/tooltip';

export function App() {
  const locale = useShellStore((s) => s.locale);
  const theme = useShellStore((s) => s.theme);
  const dir = locale === 'ar' ? 'rtl' : 'ltr';

  return (
    <DirectionProvider dir={dir}>
      <TooltipProvider>
        <div
          dir={dir}
          className="flex h-screen w-screen flex-col overflow-hidden bg-surface text-ink"
        >
          <HealthShell />
          <EnvironmentHealth />
          <main className="flex min-h-0 flex-1 overflow-hidden">
            <ProjectImportSidebar />
            <ViewportCanvas />
          </main>
        </div>
        <Toaster theme={theme} dir={dir} />
      </TooltipProvider>
    </DirectionProvider>
  );
}

export default App;
