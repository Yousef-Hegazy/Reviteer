import type { TFunction } from 'i18next';
import { useEffect, useState } from 'react';
import type { GuidedProvider } from '@/features/guided-conversion/api/useGuidedQuestions';
import { useAiCatalog } from '@/features/guided-conversion/api/useAiCatalog';
import { useConversionMode } from '@/features/guided-conversion/store/useConversionMode';
import { Button } from '@/shared/ui/button';
import { Label } from '@/shared/ui/label';
import { Popover, PopoverContent, PopoverTrigger } from '@/shared/ui/popover';
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from '@/shared/ui/select';

const MANAGED = 'managed';

interface GuidedProviderFieldsProps {
  t: TFunction;
  /** Provider of the running review, if any. Changing it asks the owner to restart the review. */
  pinned?: GuidedProvider;
  onSelection: (provider: GuidedProvider | null) => void;
  /** Called when the user picks a different AI while a review exists, so it can restart cleanly. */
  onSwitch?: () => void;
}

/** Compact "AI: X" chip. Defaults to managed (or the last used connection); pickers live in its popover. */
export function GuidedProviderFields({ t, pinned, onSelection, onSwitch }: GuidedProviderFieldsProps) {
  const { data, isError, isFetching, refetch } = useAiCatalog();
  const lastConnection = useConversionMode((s) => s.lastConnection);
  const setLastConnection = useConversionMode((s) => s.setLastConnection);
  const [draftConnection, setConnection] = useState<string | null>(null);
  const [draftModel, setModel] = useState('');
  const wanted = draftConnection ?? lastConnection ?? MANAGED;
  const wantedProfile = data?.profiles.find((item) => item.profileId === wanted);
  const connection = pinned && !draftConnection ? pinned.profileId ?? MANAGED : wantedProfile ? wanted : MANAGED;
  const profile = data?.profiles.find((item) => item.profileId === connection);
  const provider = data?.providers.find((item) =>
    item.providerKind === (connection === MANAGED ? 'ManagedDeepSeek' : profile?.providerKind));
  const models = provider?.models.filter((item) => item.supportsToolCalling) ?? [];
  const modelId = (pinned && !draftConnection ? pinned.modelId : undefined) ??
    models.find((item) => item.modelId === draftModel)?.modelId ??
    profile?.modelId ?? models.find((item) => item.isDefaultInexpensive)?.modelId ?? models[0]?.modelId;

  const providerKind = provider?.providerKind;
  const profileId = profile?.profileId;
  useEffect(() => {
    onSelection(providerKind && modelId ? { providerKind, profileId, modelId } : null);
  }, [providerKind, profileId, modelId, onSelection]);

  if (isError) {
    return (
      <Button type="button" variant="outline" size="sm" onClick={() => void refetch()}>
        {t('guided.retryCatalog')}
      </Button>
    );
  }
  if (!data) return null;

  const chipName = connection === MANAGED
    ? (provider?.displayName ?? t('guided.aiManaged'))
    : (profile?.name ?? connection);

  return (
    <Popover>
      <PopoverTrigger asChild>
        <Button type="button" variant="outline" size="xs" className="max-w-full">
          <bdi className="truncate">{t('guided.aiChip', { name: chipName })}</bdi>
        </Button>
      </PopoverTrigger>
      <PopoverContent align="start" className="w-72 space-y-2">
        <Label htmlFor="guided-provider">{t('guided.connection')}</Label>
        <Select value={connection} onValueChange={(value) => {
          if (value === connection) return;
          if (pinned) onSwitch?.();
          setConnection(value);
          setLastConnection(value);
          setModel('');
        }} disabled={isFetching}>
          <SelectTrigger id="guided-provider" className="w-full"><SelectValue /></SelectTrigger>
          <SelectContent>
            {data.providers.filter((item) => item.providerKind === 'ManagedDeepSeek').map((item) => (
              <SelectItem key={item.providerKind} value={MANAGED}>{item.displayName}</SelectItem>
            ))}
            {data.profiles.map((item) => (
              <SelectItem key={item.profileId} value={item.profileId}><bdi>{item.name}</bdi></SelectItem>
            ))}
          </SelectContent>
        </Select>
        {connection === MANAGED && !data.managedInferenceConfigured && (
          <p className="text-xs text-destructive">{t('guided.managedUnconfigured')}</p>
        )}
        {profile && <p className="text-sm text-muted-foreground"><bdi>{profile.maskedApiKey}</bdi></p>}
        <Label htmlFor="guided-model">{t('guided.model')}</Label>
        <Select value={modelId ?? ''} onValueChange={(value) => {
          if (value === modelId) return;
          if (pinned) onSwitch?.();
          setConnection(connection);
          setModel(value);
        }} disabled={models.length === 0}>
          <SelectTrigger id="guided-model" className="w-full"><SelectValue /></SelectTrigger>
          <SelectContent>
            {models.map((item) => (
              <SelectItem key={item.modelId} value={item.modelId}>{item.displayName}</SelectItem>
            ))}
            {profile && !models.some((item) => item.modelId === profile.modelId) && (
              <SelectItem value={profile.modelId}>{profile.modelId}</SelectItem>
            )}
          </SelectContent>
        </Select>
        <p className="text-xs text-muted-foreground">{t('guided.switchAiRestarts')}</p>
      </PopoverContent>
    </Popover>
  );
}
