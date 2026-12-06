import { AccountSheet } from "@/features/account/components/AccountSheet";
import { EnvironmentHealthAlert } from "@/features/environment-health/components/EnvironmentHealth";
import { GuidedSlot, SidebarSlot } from "@/features/health-shell/components/WorkspacePanes";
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
  const dir = getLocaleDirection(locale);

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
                <EnvironmentHealthAlert />
                <ViewportCanvas />
              </div>
              {/* Kept mounted and hidden in Advanced so the guided conversation survives mode switches. */}
              <div
                data-testid="guided-pane"
                aria-hidden={mode !== "simplified"}
                inert={mode !== "simplified"}
                className={mode === "simplified" ? "contents" : "hidden"}
              >
                <GuidedSlot rtl={dir === "rtl"} />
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
