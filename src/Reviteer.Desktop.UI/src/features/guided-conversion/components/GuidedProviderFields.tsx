import type { TFunction } from 'i18next';
import { useEffect, useState } from 'react';
import type { GuidedProvider } from '@/features/guided-conversion/api/useGuidedQuestions';
import { useAiCatalog } from '@/features/guided-conversion/api/useAiCatalog';
import { Button } from '@/shared/ui/button';
import { Label } from '@/shared/ui/label';
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from '@/shared/ui/select';

const MANAGED = 'managed';

export function GuidedProviderFields({ t, locked, pinned, onSelection }: {
  t: TFunction; locked: boolean; pinned?: GuidedProvider; onSelection: (provider: GuidedProvider | null) => void;
}) {
  const { data, isError, isFetching, refetch } = useAiCatalog();
  const [draftConnection, setConnection] = useState(MANAGED);
  const connection = pinned ? pinned.profileId ?? MANAGED : draftConnection;
  const [model, setModel] = useState('');
  const profile = data?.profiles.find((item) => item.profileId === connection);
  const provider = data?.providers.find((item) =>
    item.providerKind === (connection === MANAGED ? 'ManagedDeepSeek' : profile?.providerKind));
  const models = provider?.models.filter((item) => item.supportsToolCalling) ?? [];
  const modelId = pinned?.modelId ?? models.find((item) => item.modelId === model)?.modelId ??
    profile?.modelId ?? models.find((item) => item.isDefaultInexpensive)?.modelId ?? models[0]?.modelId;

  const providerKind = provider?.providerKind;
  const profileId = profile?.profileId;
  useEffect(() => {
    onSelection(providerKind && modelId ? { providerKind, profileId, modelId } : null);
  }, [providerKind, profileId, modelId, onSelection]);

  if (isError) {
    return (
      <Button variant="outline" onClick={() => void refetch()}>
        {t('guided.retryCatalog')}
      </Button>
    );
  }
  if (!data) return null;

  return (
    <div className="space-y-2">
      <Label htmlFor="guided-provider">{t('guided.connection')}</Label>
      <Select value={connection} onValueChange={(value) => {
        setConnection(value);
        setModel('');
      }} disabled={isFetching || locked}>
        <SelectTrigger id="guided-provider" className="w-full"><SelectValue /></SelectTrigger>
        <SelectContent>
          {data.providers.filter((item) => item.providerKind === 'ManagedDeepSeek').map((item) => (
            <SelectItem key={item.providerKind} value={MANAGED}>{item.displayName}</SelectItem>
          ))}
          {data.profiles.map((item) => (
            <SelectItem key={item.profileId} value={item.profileId}>
              <bdi>{item.name}</bdi>
            </SelectItem>
          ))}
        </SelectContent>
      </Select>
      {connection === MANAGED && !data.managedInferenceConfigured && (
        <p className="text-xs text-destructive">{t('guided.managedUnconfigured')}</p>
      )}
      {profile && <p className="text-sm text-muted-foreground"><bdi>{profile.maskedApiKey}</bdi></p>}
      <Label htmlFor="guided-model">{t('guided.model')}</Label>
      <Select value={modelId ?? ''} onValueChange={setModel} disabled={locked || models.length === 0}>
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
    </div>
  );
}
