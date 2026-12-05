import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { photinoBridge } from '@/shared/bridge/photinoBridge';
import { queryKeys } from '@/shared/query/queryClient';
import { Alert, AlertDescription } from '@/shared/ui/alert';
import { Button } from '@/shared/ui/button';
import { Table, TableBody, TableCell, TableHead, TableHeader, TableRow } from '@/shared/ui/table';

interface TemplateItem {
  id: string;
  name: string;
  selected: boolean;
}

const templateKey = ['standards', 'templates'];

export function RevitTemplateLibraryView() {
  const { t } = useTranslation();
  const cache = useQueryClient();
  const templates = useQuery({
    queryKey: templateKey,
    queryFn: () => photinoBridge.invoke<TemplateItem[]>('standards.templates', { operation: 'list' }),
  });
  const update = useMutation({
    mutationFn: (input: { operation: 'import' } | { operation: 'select'; id: string }) =>
      photinoBridge.invoke<TemplateItem[]>('standards.templates', input, 120_000),
    onSuccess: (items) => {
      cache.setQueryData(templateKey, items);
      void cache.invalidateQueries({ queryKey: queryKeys.projectImport.profiles() });
    },
  });

  return (
    <section className="min-h-0 flex-1 space-y-4 overflow-y-auto p-6">
      <div className="flex flex-wrap items-center justify-between gap-3">
        <h2 className="font-semibold">{t('standards.templates.title')}</h2>
        <Button type="button" disabled={update.isPending} onClick={() => update.mutate({ operation: 'import' })}>
          {t('standards.templates.import')}
        </Button>
      </div>
      {(templates.isError || update.isError) && (
        <Alert variant="destructive"><AlertDescription>
          {t(update.isError ? 'standards.templates.updateFailed' : 'standards.templates.loadFailed')}
        </AlertDescription></Alert>
      )}
      {templates.isPending && <p role="status">{t('standards.templates.loading')}</p>}
      {templates.data?.length === 0 && <p>{t('standards.templates.empty')}</p>}
      {Boolean(templates.data?.length) && (
        <Table>
          <TableHeader>
            <TableRow>
              <TableHead>{t('standards.templates.file')}</TableHead>
              <TableHead className="text-end">{t('standards.templates.useColumn')}</TableHead>
            </TableRow>
          </TableHeader>
          <TableBody>
            {templates.data?.map((template) => (
              <TableRow key={template.id}>
                <TableCell><bdi>{template.name}</bdi></TableCell>
                <TableCell className="text-end">
                  {template.selected ? t('standards.templates.inUse') : (
                    <Button type="button" variant="outline" size="sm" disabled={update.isPending}
                      onClick={() => update.mutate({ operation: 'select', id: template.id })}>
                      {t('standards.templates.use')}
                    </Button>
                  )}
                </TableCell>
              </TableRow>
            ))}
          </TableBody>
        </Table>
      )}
    </section>
  );
}
