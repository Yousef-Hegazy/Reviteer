import { SunMoon } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { useShellStore } from '@/shared/stores/useShellStore';
import { type ThemeMode } from '@/shared/theme/applyTheme';
import { Badge } from '@/shared/ui/badge';
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from '@/shared/ui/card';
import { cn } from '@/shared/ui/cn';
import { Label } from '@/shared/ui/label';
import { Separator } from '@/shared/ui/separator';
import { Switch } from '@/shared/ui/switch';

const THEME_OPTIONS: readonly {
  mode: ThemeMode;
  titleKey: string;
  descKey: string;
  previewClass: string;
}[] = [
  {
    mode: 'light',
    titleKey: 'settings.themeCard.lightTitle',
    descKey: 'settings.themeCard.lightDesc',
    previewClass: 'bg-background border-border',
  },
  {
    mode: 'dark',
    titleKey: 'settings.themeCard.darkTitle',
    descKey: 'settings.themeCard.darkDesc',
    previewClass: 'bg-foreground border-border',
  },
  {
    mode: 'system',
    titleKey: 'settings.themeCard.systemTitle',
    descKey: 'settings.themeCard.systemDesc',
    previewClass: 'bg-muted border-border',
  },
];

export function ThemeSettingsCard() {
  const { t } = useTranslation();
  const theme = useShellStore((s) => s.theme);
  const highContrastGrid = useShellStore((s) => s.highContrastGrid);
  const setTheme = useShellStore((s) => s.setTheme);
  const setHighContrastGrid = useShellStore((s) => s.setHighContrastGrid);

  return (
  <Card>
    <CardHeader className="space-y-2">
      <div className="flex flex-wrap items-start justify-between gap-2">
        <div className="flex items-start gap-3">
          <div className="flex h-9 w-9 shrink-0 items-center justify-center rounded-md bg-accent text-accent-foreground">
            <SunMoon className="h-4 w-4" aria-hidden="true" />
          </div>
          <div className="space-y-0.5">
            <CardTitle className="text-base">{t('settings.themeCard.title')}</CardTitle>
            <CardDescription>{t('settings.themeCard.subtitle')}</CardDescription>
          </div>
        </div>
        <Badge variant="outline" className="font-mono">
          {t('settings.themeCard.contrastBadge')}
        </Badge>
      </div>
    </CardHeader>

    <CardContent className="space-y-4">
      <div
        role="radiogroup"
        aria-label={t('settings.themeCard.title')}
        className="grid grid-cols-1 gap-3 sm:grid-cols-3"
      >
        {THEME_OPTIONS.map((option) => {
          const isActive = theme === option.mode;
          return (
            <button
              key={option.mode}
              type="button"
              role="radio"
              aria-checked={isActive}
              onClick={() => setTheme(option.mode)}
              className={cn(
                'flex flex-col items-start gap-2 rounded-lg border p-3 text-start transition-colors',
                isActive
                  ? 'border-primary bg-accent/40'
                  : 'border-border bg-card hover:bg-muted/50',
              )}
            >
              <div className="flex w-full items-center justify-between gap-2">
                <span className="text-xs font-semibold text-foreground">
                  {t(option.titleKey)}
                </span>
                {isActive && (
                  <Badge variant="default" className="text-xs">
                    {t('settings.themeCard.activeTag')}
                  </Badge>
                )}
              </div>
              <div
                className={cn(
                  'h-8 w-full rounded border',
                  option.previewClass,
                )}
                aria-hidden="true"
              />
              <span className="text-xs text-muted-foreground">{t(option.descKey)}</span>
            </button>
          );
        })}
      </div>

      <Separator />

      <div className="flex items-start justify-between gap-4">
        <div className="space-y-1">
          <Label
            htmlFor="high-contrast-grid"
            className="text-sm font-medium text-foreground"
          >
            {t('settings.themeCard.highContrastTitle')}
          </Label>
          <p className="text-xs text-muted-foreground">
            {t('settings.themeCard.highContrastDesc')}
          </p>
        </div>
        <Switch
          id="high-contrast-grid"
          checked={highContrastGrid}
          onCheckedChange={setHighContrastGrid}
          aria-label={t('settings.themeCard.highContrastTitle')}
        />
      </div>
    </CardContent>
  </Card>
  );
}
