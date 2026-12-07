import { AccountSheet } from "@/features/account/components/AccountSheet";
import { EnvironmentHealthAlert } from "@/features/environment-health/components/EnvironmentHealth";
import { GuidedConversionPanel } from "@/features/guided-conversion/components/GuidedConversionPanel";
import { SidebarSlot } from "@/features/health-shell/components/WorkspacePanes";
import { WorkspaceTabBar } from "@/features/health-shell/components/WorkspaceTabBar";
import { useWorkspaceTabStore } from "@/features/health-shell/store/useWorkspaceTabStore";
import { useConversionMode } from "@/features/guided-conversion/store/useConversionMode";
import { HealthShell } from "@/features/health-shell/components/HealthShell";
import { QaReportView } from "@/features/qa-reports/components/QaReportView";
import { SettingsView } from "@/features/settings/components/SettingsView";
import { StandardsProfileManagerView } from "@/features/standards-profiles/components/StandardsProfileManagerView";
import { ViewportCanvas } from "@/features/viewport-3d/components/ViewportCanvas";
import { getLocaleDirection, useShellStore } from "@/shared/stores/useShellStore";
import { cn } from "@/shared/ui/cn";
import { Toaster } from "@/shared/ui/sonner";
import { TooltipProvider } from "@/shared/ui/tooltip";
import { DirectionProvider } from "@radix-ui/react-direction";
import { useTranslation } from "react-i18next";

export function App() {
  const { t } = useTranslation();
  const locale = useShellStore((s) => s.locale);
  const theme = useShellStore((s) => s.theme);
  const activeView = useShellStore((s) => s.activeView);
  const mode = useConversionMode((s) => s.mode);
  const tab = useWorkspaceTabStore((s) => s.tab);
  const dir = getLocaleDirection(locale);
  const showPreview = mode === "advanced" || tab === "preview";
  const showChat = mode === "simplified" && tab === "chat";

  return (
    <DirectionProvider dir={dir}>
      <TooltipProvider>
        <div dir={dir} className="flex h-screen w-screen flex-col overflow-hidden bg-background text-foreground">
          <HealthShell />
          <main className="relative flex min-h-0 flex-1 overflow-hidden">
            <div
              data-testid="workspace-view"
              aria-hidden={activeView !== "workspace"}
              className={cn("flex min-h-0 flex-1 overflow-hidden", activeView !== "workspace" && "hidden")}
            >
              <SidebarSlot rtl={dir === "rtl"} backgroundOnly={mode === "simplified"} />
              <div className="flex min-h-0 min-w-0 flex-1 flex-col overflow-hidden">
                {mode === "simplified" && <WorkspaceTabBar />}
                <EnvironmentHealthAlert />
                <div className="relative flex min-h-0 flex-1">
                  {/* The canvas stays mounted (hidden, never unmounted) to keep its GPU buffers. */}
                  <div
                    data-testid="preview-pane"
                    aria-hidden={!showPreview}
                    inert={!showPreview}
                    className={showPreview ? "flex min-h-0 min-w-0 flex-1 flex-col" : "hidden"}
                  >
                    <ViewportCanvas />
                  </div>
                  {/* Kept mounted and hidden so the guided conversation survives mode/tab switches. */}
                  <div
                    data-testid="guided-pane"
                    aria-hidden={!showChat}
                    inert={!showChat}
                    className={showChat ? "flex min-h-0 min-w-0 flex-1" : "hidden"}
                  >
                    <GuidedConversionPanel />
                  </div>
                </div>
              </div>
            </div>

            {activeView === "standards" && <StandardsProfileManagerView />}

            {activeView === "reports" && <QaReportView />}

            {activeView === "settings" && (
              <section aria-label={t("nav.settings")} className="flex min-h-0 flex-1 overflow-y-auto bg-background p-6">
                <SettingsView />
              </section>
            )}
          </main>
        </div>
        <AccountSheet />
        <Toaster theme={theme} dir={dir} />
      </TooltipProvider>
    </DirectionProvider>
  );
}

export default App;
