import { useState, type FormEvent } from 'react';
import { useTranslation } from 'react-i18next';
import { useAccountSession, useAccountSheetStore } from '@/features/account/api/useAccountSession';
import { IpcTimeoutError } from '@/shared/bridge/photinoBridge';
import { describeUserFacingError } from '@/shared/bridge/userFacingError';
import { Alert, AlertDescription } from '@/shared/ui/alert';
import { Badge } from '@/shared/ui/badge';
import { Button } from '@/shared/ui/button';
import { Input } from '@/shared/ui/input';
import { Label } from '@/shared/ui/label';
import {
  Sheet,
  SheetContent,
  SheetDescription,
  SheetHeader,
  SheetTitle,
} from '@/shared/ui/sheet';

export function AccountSheet() {
  const { t } = useTranslation();
  const open = useAccountSheetStore((s) => s.open);
  const returnToSend = useAccountSheetStore((s) => s.returnToSend);
  const setOpen = useAccountSheetStore((s) => s.setOpen);
  const finishFromSend = useAccountSheetStore((s) => s.finishFromSend);
  const account = useAccountSession();

  const [createAccount, setCreateAccount] = useState(false);
  const [email, setEmail] = useState('');
  const [password, setPassword] = useState('');
  const [name, setName] = useState('');

  const status = account.data;
  const translate = (key: string) => t(key);
  const mutationError = account.signIn.error
    ? account.signIn.error instanceof IpcTimeoutError
      ? { message: t('account.signInTimeout'), detail: null }
      : describeUserFacingError(account.signIn.error, 'account.signInFailed', translate)
    : account.signOut.error
      ? describeUserFacingError(account.signOut.error, 'account.signOutFailed', translate)
      : null;

  // Drop the typed password and the mutation variables that still hold it.
  function resetForm() {
    setEmail('');
    setPassword('');
    setName('');
    setCreateAccount(false);
    account.signIn.reset();
  }

  function handleOpenChange(nextOpen: boolean) {
    if (!nextOpen) resetForm();
    setOpen(nextOpen);
  }

  async function handleSubmit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    let result;
    try {
      result = await account.signIn.mutateAsync({
        email: email.trim(),
        password,
        name: createAccount ? (name.trim() || null) : null,
        createAccount,
      });
    } catch {
      // The failure is already exposed through signIn.error and rendered as a localized alert. Keep what the
      // user typed so a transient failure (cold gateway/database) can be retried with one click.
      return;
    }
    // Never drop what the user typed unless the host really signed them in.
    if (!result?.signedIn) return;
    resetForm();
    if (returnToSend && result?.entitled) {
      finishFromSend();
    }
  }

  return (
    <Sheet open={open} onOpenChange={handleOpenChange}>
      <SheetContent className="flex flex-col gap-5 p-6">
        <SheetHeader className="p-0 text-start">
          <SheetTitle>{t('account.title')}</SheetTitle>
          <SheetDescription>{t('account.subtitle')}</SheetDescription>
        </SheetHeader>

        {mutationError && (
          <Alert variant="destructive">
            <AlertDescription className="flex flex-col gap-1">
              <span>{mutationError.message}</span>
              {mutationError.detail && (
                <details className="text-xs">
                  <summary className="cursor-pointer">{t('account.errorDetails')}</summary>
                  <span className="mt-1 block break-words font-mono">{mutationError.detail}</span>
                </details>
              )}
            </AlertDescription>
          </Alert>
        )}

        {account.isLoading && status === undefined && (
          <p role="status" className="text-sm text-muted-foreground">
            {t('account.checkingStatus')}
          </p>
        )}

        {account.statusError && (
          <Alert variant="destructive">
            <AlertDescription className="flex flex-col items-start gap-2">
              <span>{t('account.statusUnavailable')}</span>
              <Button
                type="button"
                size="sm"
                variant="outline"
                disabled={account.isFetchingStatus}
                onClick={() => void account.refetchStatus()}
              >
                {t('account.retryStatus')}
              </Button>
            </AlertDescription>
          </Alert>
        )}

        {status?.signedIn ? (
          <div className="flex flex-col gap-4 text-start">
            <div className="flex items-center justify-between gap-2 rounded-lg border border-border bg-card p-3">
              <div className="min-w-0">
                <p className="truncate text-sm font-medium text-foreground">
                  {status.email ?? t('account.signedIn')}
                </p>
                {status.displayName && (
                  <p className="truncate text-xs text-muted-foreground">{status.displayName}</p>
                )}
              </div>
              <Badge variant={status.entitled ? 'default' : 'secondary'}>
                {status.entitled ? t('account.entitledActive') : t('account.entitlementRequired')}
              </Badge>
            </div>

            {status.statusReason && (
              <Alert variant={status.entitled ? 'default' : 'destructive'}>
                <AlertDescription>{status.statusReason}</AlertDescription>
              </Alert>
            )}

            <dl className="grid grid-cols-2 gap-3 rounded-lg border border-border bg-card p-3 text-xs">
              <div>
                <dt className="text-muted-foreground">{t('account.remainingJobs')}</dt>
                <dd className="mt-1 font-medium text-foreground">
                  {status.remainingJobs ?? '—'}
                </dd>
              </div>
              <div>
                <dt className="text-muted-foreground">{t('account.deviceId')}</dt>
                <dd className="mt-1 font-mono text-foreground">{status.deviceHashPrefix}</dd>
              </div>
            </dl>

            <Button
              type="button"
              variant="outline"
              disabled={account.signOut.isPending}
              onClick={() => void account.signOut.mutateAsync()}
            >
              {t('account.signOut')}
            </Button>
          </div>
        ) : status !== undefined && !account.statusError ? (
          <form onSubmit={(e) => void handleSubmit(e)} className="flex flex-col gap-4 text-start">
            {createAccount && (
              <div className="flex flex-col gap-1.5">
                <Label htmlFor="account-name">{t('account.name')}</Label>
                <Input
                  id="account-name"
                  type="text"
                  autoComplete="name"
                  value={name}
                  onChange={(e) => setName(e.target.value)}
                />
              </div>
            )}

            <div className="flex flex-col gap-1.5">
              <Label htmlFor="account-email">{t('account.email')}</Label>
              <Input
                id="account-email"
                type="email"
                required
                autoComplete="email"
                value={email}
                onChange={(e) => setEmail(e.target.value)}
              />
            </div>

            <div className="flex flex-col gap-1.5">
              <Label htmlFor="account-password">{t('account.password')}</Label>
              <Input
                id="account-password"
                type="password"
                required
                autoComplete={createAccount ? 'new-password' : 'current-password'}
                value={password}
                onChange={(e) => setPassword(e.target.value)}
              />
            </div>

            {status?.deviceHashPrefix && (
              <p className="text-xs text-muted-foreground">
                {t('account.deviceId')}: <span className="font-mono text-foreground">{status.deviceHashPrefix}</span>
              </p>
            )}

            <div className="flex flex-col gap-2">
              <Button type="submit" disabled={account.signIn.isPending}>
                {account.signIn.isPending
                  ? t('account.connecting')
                  : createAccount ? t('account.createAccountSubmit') : t('account.signIn')}
              </Button>
              <Button
                type="button"
                variant="ghost"
                onClick={() => setCreateAccount((prev) => !prev)}
              >
                {createAccount ? t('account.signInInstead') : t('account.createAccount')}
              </Button>
            </div>
          </form>
        ) : null}
      </SheetContent>
    </Sheet>
  );
}
