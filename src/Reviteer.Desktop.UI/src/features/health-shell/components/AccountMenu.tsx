import { User } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { useAccountSheetStore } from '@/features/account/api/useAccountSession';
import { type LocaleCode, useShellStore } from '@/shared/stores/useShellStore';
import { resolveEffectiveTheme } from '@/shared/theme/applyTheme';
import { Button } from '@/shared/ui/button';
import {
  DropdownMenu,
  DropdownMenuContent,
  DropdownMenuItem,
  DropdownMenuLabel,
  DropdownMenuRadioGroup,
  DropdownMenuRadioItem,
  DropdownMenuSeparator,
  DropdownMenuTrigger,
} from '@/shared/ui/dropdown-menu';

export function AccountMenu() {
  const { t } = useTranslation();
  const theme = useShellStore((s) => s.theme);
  const locale = useShellStore((s) => s.locale);
  const setTheme = useShellStore((s) => s.setTheme);
  const setLocale = useShellStore((s) => s.setLocale);
  const setAccountOpen = useAccountSheetStore((s) => s.setOpen);

  return (
    <DropdownMenu>
      <DropdownMenuTrigger asChild>
        <Button
          type="button"
          variant="default"
          size="icon-sm"
          className="rounded-xl"
          aria-label={t('app.accountSettings')}
        >
          <User className="h-3.5 w-3.5" aria-hidden="true" />
        </Button>
      </DropdownMenuTrigger>
      <DropdownMenuContent align="end" className="w-56">
        <DropdownMenuItem onSelect={() => setAccountOpen(true)}>
          {t('app.accountSettings')}
        </DropdownMenuItem>
        <DropdownMenuSeparator />
        <DropdownMenuLabel>{t('app.language')}</DropdownMenuLabel>
        <DropdownMenuRadioGroup
          value={locale}
          onValueChange={(value) => {
            if (value !== locale) setLocale(value as LocaleCode);
          }}
        >
          <DropdownMenuRadioItem value="en">{t('app.languageEnglish')}</DropdownMenuRadioItem>
          <DropdownMenuRadioItem value="ar">{t('app.languageArabic')}</DropdownMenuRadioItem>
        </DropdownMenuRadioGroup>
        <DropdownMenuSeparator />
        <DropdownMenuLabel>{t('app.theme')}</DropdownMenuLabel>
        <DropdownMenuRadioGroup
          value={resolveEffectiveTheme(theme)}
          onValueChange={(value) => setTheme(value === 'dark' ? 'dark' : 'light')}
        >
          <DropdownMenuRadioItem value="light">{t('app.themeLight')}</DropdownMenuRadioItem>
          <DropdownMenuRadioItem value="dark">{t('app.themeDark')}</DropdownMenuRadioItem>
        </DropdownMenuRadioGroup>
      </DropdownMenuContent>
    </DropdownMenu>
  );
}
