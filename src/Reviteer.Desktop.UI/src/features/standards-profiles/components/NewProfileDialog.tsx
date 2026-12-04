import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { toast } from 'sonner';
import { useSaveStandardsProfileMutation } from '@/features/standards-profiles/api/useStandardsQueries';
import { useStandardsStore } from '@/features/standards-profiles/store/useStandardsStore';
import type { StandardsProfileItem } from '@/features/standards-profiles/types';
import { Button } from '@/shared/ui/button';
import {
  Dialog,
  DialogContent,
  DialogDescription,
  DialogFooter,
  DialogHeader,
  DialogTitle,
} from '@/shared/ui/dialog';
import { Input } from '@/shared/ui/input';
import { Label } from '@/shared/ui/label';
import {
  Select,
  SelectContent,
  SelectItem,
  SelectTrigger,
  SelectValue,
} from '@/shared/ui/select';

interface NewProfileDialogProps {
  profiles: readonly StandardsProfileItem[];
}

export function NewProfileDialog({ profiles }: NewProfileDialogProps) {
  const { t } = useTranslation();
  const isOpen = useStandardsStore((s) => s.isNewProfileDialogOpen);
  const closeDialog = useStandardsStore((s) => s.closeNewProfileDialog);
  const setSelectedProfileId = useStandardsStore((s) => s.setSelectedProfileId);
  const saveMutation = useSaveStandardsProfileMutation();

  const [name, setName] = useState('');
  const [selectedBaseId, setSelectedBaseId] = useState('');
  const basePresetId =
    profiles.some((p) => p.id === selectedBaseId)
      ? selectedBaseId
      : (profiles[0]?.id ?? '');

  const handleCreate = async (event: React.FormEvent) => {
    event.preventDefault();
    const trimmed = name.trim();
    if (!trimmed) {
      return;
    }

    try {
      const created = await saveMutation.mutateAsync({
        name: trimmed,
        basePresetId,
        version: 'v1.0',
      });
      setSelectedProfileId(created.id);
      setName('');
      closeDialog();
      toast.success(t('standards.toasts.profileCreated', { name: created.profile.name }));
    } catch (error) {
      toast.error(
        error instanceof Error ? error.message : t('standards.toasts.saveFailed'),
      );
    }
  };

  return (
    <Dialog open={isOpen} onOpenChange={(open) => !open && closeDialog()}>
      <DialogContent className="sm:max-w-md text-start">
        <DialogHeader>
          <DialogTitle>{t('standards.newDialog.title')}</DialogTitle>
          <DialogDescription>{t('standards.newDialog.description')}</DialogDescription>
        </DialogHeader>

        <form onSubmit={handleCreate} className="space-y-4">
          <div className="space-y-2">
            <Label htmlFor="new-profile-name">{t('standards.newDialog.nameLabel')}</Label>
            <Input
              id="new-profile-name"
              value={name}
              onChange={(e) => setName(e.target.value)}
              placeholder={t('standards.newDialog.namePlaceholder')}
              required
            />
          </div>

          <div className="space-y-2">
            <Label htmlFor="base-preset-select">
              {t('standards.newDialog.basePresetLabel')}
            </Label>
            <Select value={basePresetId} onValueChange={setSelectedBaseId}>
              <SelectTrigger id="base-preset-select">
                <SelectValue />
              </SelectTrigger>
              <SelectContent>
                {profiles.map((item) => (
                  <SelectItem key={item.id} value={item.id}>
                    {item.isReadOnlyPreset
                      ? t(`standards.presets.${item.id}`, { defaultValue: item.profile.name })
                      : item.profile.name}
                  </SelectItem>
                ))}
              </SelectContent>
            </Select>
          </div>

          <DialogFooter className="gap-2 sm:justify-end">
            <Button type="button" variant="ghost" onClick={closeDialog}>
              {t('standards.actions.cancel')}
            </Button>
            <Button type="submit" disabled={!name.trim() || saveMutation.isPending}>
              {t('standards.actions.createProfile')}
            </Button>
          </DialogFooter>
        </form>
      </DialogContent>
    </Dialog>
  );
}
