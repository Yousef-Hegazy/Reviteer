import { useMutation } from '@tanstack/react-query';
import type { TFunction } from 'i18next';
import { useProjectImportStore } from '@/features/project-import/store/useProjectImportStore';
import { isNativeHost, photinoBridge } from '@/shared/bridge/photinoBridge';
import { Button } from '@/shared/ui/button';

export function GuidedTemplateField({ t, disabled }: { t: TFunction; disabled: boolean }) {
  const path = useProjectImportStore((s) => s.templateOverride);
  const selectTemplate = useProjectImportStore((s) => s.selectTemplate);
  const browse = useMutation({
    mutationFn: () => photinoBridge.invoke<{ path: string | null }>('files.browseTemplate', undefined, 120_000),
    onSuccess: ({ path }) => { if (path) selectTemplate(path); },
  });

  return (
    <div className="space-y-2">
      <div className="flex flex-wrap gap-2">
        <Button type="button" variant="outline" disabled={disabled || browse.isPending || !isNativeHost()}
          onClick={() => browse.mutate()}>{t('guided.chooseTemplate')}</Button>
        {path && <Button type="button" variant="ghost" disabled={disabled}
          onClick={() => selectTemplate(null)}>{t('guided.useDefaultTemplate')}</Button>}
      </div>
      {browse.isError && <p role="alert" className="text-sm text-status-red">{t('guided.templateError')}</p>}
    </div>
  );
}
