# Guided Send, Account UX & Gateway Workflow Fixes Plan

> **For agentic workers:** Each Phase below is designed to be executed in a separate session by a lightweight model (`Hydrogen Low`) using `superpowers:executing-plans`. Execute one Phase per session, following RED → GREEN → Commit strictly.

**Goal:** Eliminate silent `Send` failures, surface clear disabled/completion/error states across Simplified mode and `AccountSheet`, deduplicate `/v1/ai/reserve` during guided runs, and fix `dev:neon` mock detection.

**Architecture:** `GuidedConversionPanel` returns a typed `PrepareResult` (`{ revision } | { error }`) to `GuidedReview` instead of `null`; `GuidedReview` waits for `auth.status` before gating on sign-in, displays disabled hints and an AI completion banner when `intent.complete` is `true`, and `AccountSheet` auto-closes when opened inline from `Send` after an entitled sign-in. On the backend, `AiToolCallingOrchestrator` caches the `PrepareGuidedBudgetAsync` reservation per `intentId` so `RunManagedJobAsync` skips the duplicate `/v1/ai/reserve` call.

**Tech Stack:** .NET 10, xUnit v3, React 19, TanStack Query, Zustand, `shadcn/ui`, Vitest, Hono.

**Spec:** End-to-end audit findings from Issue #86 follow-up (`FR-24`).

## Global Constraints

- Never read full files in `docs/`, `generated.ts`, or `en.json`/`ar.json`. Use `rg -n` to locate exact lines, then read ≤ 100-line slices.
- Use `@/*` path aliases, `shadcn/ui` primitives from `@/shared/ui/*`, semantic tokens (`tokens.css`), and logical Tailwind classes (`ms-`, `me-`, `text-start`) for EN/AR RTL and Light/Dark themes.
- Run `powershell -ExecutionPolicy Bypass -File scripts/hygiene-changed.ps1` before closing each Phase (when `Reviteer.Desktop.exe` is not running).

## Review Focus

- User clicks `Send` while `validate.mutateAsync` fails or coordination is incomplete: `GuidedReview` renders an explicit error alert instead of doing nothing.
- User clicks `Send` while `auth.status` is still loading: `Send` stays disabled until `auth.status` resolves, never falsely opening `AccountSheet` for a signed-in user.
- User clicks `Send` when signed out, signs in inside `AccountSheet` with an active plan: `AccountSheet` closes automatically so the user is back at `Send`.
- AI review finishes with 0 follow-up questions (`intent.complete === true`): a clear completion banner tells the user to click `Review conversion`.
- `Send` with `ManagedDeepSeek` calls `/v1/ai/reserve` at most once per intent.

---

## Phase 1: Surface `prepare()` Failures, Disabled `Send` Hints & `auth.status` Guard

**Files:**
- Modify: `src/Reviteer.Desktop.UI/src/features/guided-conversion/components/GuidedConversionPanel.tsx:51-65,114-116`
- Modify: `src/Reviteer.Desktop.UI/src/features/guided-conversion/components/GuidedReview.tsx:16-86,146-188`
- Modify: `src/Reviteer.Desktop.UI/src/features/guided-conversion/__tests__/GuidedReview.test.tsx`
- Modify: `src/Reviteer.Desktop.UI/src/shared/i18n/locales/en.json` and `ar.json`

**Interfaces:**
- Produces `PrepareResult`: `{ ok: true; revision: number } | { ok: false; error?: string }` passed as `prepare: () => Promise<PrepareResult>` to `GuidedReview`.

- [ ] **Step 1: Write failing tests in `GuidedReview.test.tsx`**

Update `renderReview` in `GuidedReview.test.tsx` to accept `prepare: () => Promise<{ ok: true; revision: number } | { ok: false; error?: string }>` (wrapping existing `mockResolvedValue(4)` calls as `mockResolvedValue({ ok: true, revision: 4 })`), and add two new tests:

```tsx
it('surfaces an error alert when prepare() fails instead of failing silently', async () => {
  const prepare = vi.fn().mockResolvedValue({ ok: false, error: 'Coordination decision required before AI review.' });
  vi.spyOn(photinoBridge, 'invoke').mockImplementation(async (method) => {
    if (method === 'auth.status') {
      return { signedIn: true, entitled: true, remainingJobs: 2, deviceHashPrefix: 'a1b2c3d4e5f6' };
    }
    return { ok: true };
  });
  renderReview(true, prepare);

  await waitFor(() => {
    fireEvent.click(screen.getByRole('button', { name: 'Send' }));
    expect(screen.getByRole('dialog')).toBeInTheDocument();
  });
  fireEvent.click(screen.getByRole('button', { name: 'Allow AI review' }));

  const alert = await screen.findByRole('alert');
  expect(alert).toHaveTextContent('Coordination decision required before AI review.');
});

it('keeps Send disabled while auth.status is still loading for ManagedDeepSeek', () => {
  const prepare = vi.fn().mockResolvedValue({ ok: true, revision: 4 });
  vi.spyOn(photinoBridge, 'invoke').mockImplementation(() => new Promise(() => {}));
  renderReview(true, prepare);

  expect(screen.getByRole('button', { name: 'Send' })).toBeDisabled();
  expect(useAccountSheetStore.getState().open).toBe(false);
});
```

- [ ] **Step 2: Run `GuidedReview` test to verify RED**

Run: `Push-Location src/Reviteer.Desktop.UI; npm test -- --run GuidedReview; Pop-Location`
Expected: FAIL (the two new tests fail).

- [ ] **Step 3: Implement `PrepareResult`, `prepareError` alert, `auth.status` loading guard, and disabled `Send` hint**

1. Add i18n keys under `"guided"` in `en.json` and `ar.json`:
   - `en.json`:
     - `"prepareFailed": "Could not prepare the drawing for AI review. Check your drawing inputs and try again."`
     - `"selectProfileOrOutput": "Select a firm profile and output path to enable Send."`
   - `ar.json`:
     - `"prepareFailed": "تعذّر تجهيز المخطط للمراجعة بالذكاء الاصطناعي. تحقّق من المدخلات وحاول مجدداً."`
     - `"selectProfileOrOutput": "اختر ملف المكتب ومسار الحفظ لتفعيل الإرسال."`
2. In `GuidedConversionPanel.tsx`:
   - Change `prepare()` to return `Promise<{ ok: true; revision: number } | { ok: false; error?: string }>`:
     - If `!request || !canValidate`: return `{ ok: false, error: t('guided.selectProfileOrOutput') }`.
     - If `hasValidatedCurrentInputs`: return `{ ok: true, revision }`.
     - Inside `try`: `const result = await validate.mutateAsync(request);` and if valid + revision matches, return `{ ok: true, revision: state.validationRevision }`; otherwise return `{ ok: false, error: result.error ?? t('guided.prepareFailed') }`.
     - In `catch (err)`: return `{ ok: false, error: err instanceof Error ? err.message : t('guided.prepareFailed') }`.
3. In `useAccountSession.ts`:
   - Expose `isLoading: statusQuery.isLoading` alongside `data`, `signIn`, `signOut`.
4. In `GuidedReview.tsx`:
   - Update `prepare: () => Promise<{ ok: true; revision: number } | { ok: false; error?: string }>`.
   - Add `const [prepareError, setPrepareError] = useState<string | null>(null);`.
   - Update `authPending = provider?.providerKind === 'ManagedDeepSeek' && account.isLoading && account.data === undefined`.
   - Update `canSend = intent ? canRun : canPrepare && (connected ? Boolean(provider) && !authPending : !ready)`.
   - In `allowReview()`: clear `setPrepareError(null)`, call `const prep = await prepare();`, and if `!prep.ok`, call `setPrepareError(prep.error ?? t('guided.prepareFailed')); return;`.
   - Render `prepareError` in the `<Alert>` block and render `{hasDrawing && connected && provider && !canPrepare && <p className="text-xs text-muted-foreground">{t('guided.selectProfileOrOutput')}</p>}`.

- [ ] **Step 4: Run tests & commit Phase 1**

Run: `Push-Location src/Reviteer.Desktop.UI; npx tsc --noEmit; npm test -- --run GuidedReview; Pop-Location`
Expected: PASS (0 failed).

```bash
git add src/Reviteer.Desktop.UI/src/features/account/api/useAccountSession.ts src/Reviteer.Desktop.UI/src/features/guided-conversion/ src/Reviteer.Desktop.UI/src/shared/i18n/locales/
git commit -m "Surface prepare failures, auth loading guard, and Send hints"
```

---

## Phase 2: AI Review Completion Banner & Inline `AccountSheet` Auto-Close

**Files:**
- Modify: `src/Reviteer.Desktop.UI/src/features/account/api/useAccountSession.ts`
- Modify: `src/Reviteer.Desktop.UI/src/features/account/components/AccountSheet.tsx`
- Modify: `src/Reviteer.Desktop.UI/src/features/account/__tests__/AccountSheet.test.tsx`
- Modify: `src/Reviteer.Desktop.UI/src/features/guided-conversion/components/GuidedReview.tsx`
- Modify: `src/Reviteer.Desktop.UI/src/features/guided-conversion/__tests__/GuidedReview.test.tsx`
- Modify: `src/Reviteer.Desktop.UI/src/shared/i18n/locales/en.json` and `ar.json`

**Interfaces:**
- Produces `useAccountSheetStore.openFromSend: () => void` which sets `{ open: true, returnToSend: true }`.

- [ ] **Step 1: Write failing tests in `AccountSheet.test.tsx` and `GuidedReview.test.tsx`**

1. In `AccountSheet.test.tsx`, add:
```tsx
it('auto-closes when opened from Send and sign-in succeeds with an active plan', async () => {
  useAccountSheetStore.getState().openFromSend();
  const signedOut: AccountSessionStatus = { signedIn: false, entitled: false, deviceHashPrefix: 'a1b2c3d4e5f6' };
  const signedIn: AccountSessionStatus = {
    signedIn: true,
    email: 'pilot@reviteer.app',
    entitled: true,
    remainingJobs: 5,
    deviceHashPrefix: 'a1b2c3d4e5f6',
  };
  vi.spyOn(photinoBridge, 'invoke').mockImplementation(async (method) =>
    method === 'auth.status' ? signedOut : signedIn);

  renderAccountSheet();
  fireEvent.change(await screen.findByLabelText('Email'), { target: { value: 'pilot@reviteer.app' } });
  fireEvent.change(screen.getByLabelText('Password'), { target: { value: 'secret1234' } });
  fireEvent.click(screen.getByRole('button', { name: 'Sign in' }));

  await waitFor(() => expect(useAccountSheetStore.getState().open).toBe(false));
});
```
2. In `GuidedReview.test.tsx`, add:
```tsx
it('shows a clear completion banner when AI review finishes with no follow-up questions', async () => {
  useGuidedSession.getState().setIntent({
    id: 'intent-done-1',
    revision: 4,
    provider: { providerKind: 'ManagedDeepSeek', modelId: 'deepseek-chat' },
    complete: true,
  });
  vi.spyOn(photinoBridge, 'invoke').mockResolvedValue({ current: true, questions: [], answers: {} });
  renderReview(true, vi.fn().mockResolvedValue({ ok: true, revision: 4 }), true);

  expect(await screen.findByText(/AI review complete/i)).toBeInTheDocument();
  expect(screen.getByRole('button', { name: 'Review conversion' })).toBeEnabled();
});
```

- [ ] **Step 2: Run tests to verify RED**

Run: `Push-Location src/Reviteer.Desktop.UI; npm test -- --run AccountSheet GuidedReview; Pop-Location`
Expected: FAIL (`openFromSend` is not a function; completion banner not rendered).

- [ ] **Step 3: Implement `openFromSend` auto-close and completion banner**

1. Add i18n keys under `"guided"` in `en.json` and `ar.json`:
   - `en.json`: `"reviewCompleteNoQuestions": "AI review complete — no follow-up questions needed. Click Review conversion to inspect and build."`
   - `ar.json`: `"reviewCompleteNoQuestions": "اكتملت مراجعة الذكاء الاصطناعي — لا توجد أسئلة إضافية. انقر فوق مراجعة التحويل للمتابعة والبناء."`
2. In `useAccountSession.ts`:
   - Add `returnToSend: boolean`, `openFromSend: () => set({ open: true, returnToSend: true })`, and update `setOpen: (open) => set((state) => ({ open, returnToSend: open ? state.returnToSend : false }))`.
3. In `AccountSheet.tsx`:
   - Read `returnToSend` from `useAccountSheetStore`.
   - In `handleSubmit`: `const result = await account.signIn.mutateAsync(...); setPassword(''); if (returnToSend && result.entitled) setOpen(false);`.
4. In `GuidedReview.tsx`:
   - Replace `setAccountOpen(true)` with `openAccountFromSend()` (`useAccountSheetStore((s) => s.openFromSend)`).
   - Above `{intent.complete && <Button ...>{t('guided.review')}</Button>}`, render:
     ```tsx
     {intent.complete && questions.length === 0 && (
       <p className="text-sm text-muted-foreground" role="status">
         {t('guided.reviewCompleteNoQuestions')}
       </p>
     )}
     ```

- [ ] **Step 4: Run tests & commit Phase 2**

Run: `Push-Location src/Reviteer.Desktop.UI; npx tsc --noEmit; npm test -- --run AccountSheet GuidedReview; Pop-Location`
Expected: PASS (0 failed).

```bash
git add src/Reviteer.Desktop.UI/src/features/account/ src/Reviteer.Desktop.UI/src/features/guided-conversion/ src/Reviteer.Desktop.UI/src/shared/i18n/locales/
git commit -m "Add AI completion banner and auto-close AccountSheet after inline sign-in"
```

---

## Phase 3: Deduplicate `/v1/ai/reserve` for Guided Runs

**Files:**
- Modify: `src/Reviteer.Desktop/Features/AiProviders/AiToolCallingOrchestrator.Managed.cs:11-85`
- Test: `src/Reviteer.Desktop/Features/AiProviders/AiProviders.test`

- [ ] **Step 1: Write failing test in `AiProviders.test`**

Add a test `PrepareGuidedBudget_ThenExecute_ReservesOnlyOnce`:
- Configure `StubHttpMessageHandler` to count `/v1/ai/reserve` calls and return `{"estimatedMicroUsd":1200,"remainingJobs":4}` for `reserve`, `{"version":1,"questions":[]}` wrapped in chat completion for `chat`, and `204` for `close`.
- Call `GuidedQuestionHandler` `"prepare"` then `"run"` for `ManagedDeepSeek`.
- Assert `reserveCalls == 1` (not `2`).

- [ ] **Step 2: Run backend test to verify RED**

Run: `dotnet test --project src/Reviteer.Desktop/Features/ConversionPipeline/ConversionPipeline.Tests.csproj --no-restore --filter "FullyQualifiedName~PrepareGuidedBudget_ThenExecute_ReservesOnlyOnce"`
Expected: FAIL (`Expected: 1, Actual: 2`).

- [ ] **Step 3: Cache reserved `ManagedBudgetSummary` per `intentId` in `AiToolCallingOrchestrator.Managed.cs`**

- Add `private readonly System.Collections.Concurrent.ConcurrentDictionary<string, ManagedBudgetSummary> guidedReservations = new(StringComparer.Ordinal);`.
- In `PrepareGuidedBudgetAsync`:
  - When `close == true`, `guidedReservations.TryRemove(intentId, out _)`.
  - When `close == false` and `result.Succeeded`, store `guidedReservations[intentId] = result.Summary`.
- In `RunManagedJobAsync`:
  - If `request.ConversionQuestions is not null && guidedReservations.TryGetValue(request.JobId, out var existing)`, use `(Succeeded: true, Summary: existing)` instead of calling `gateway.SendBudgetAsync("reserve", ...)` a second time.

- [ ] **Step 4: Run backend tests & commit Phase 3**

Run: `dotnet test --project src/Reviteer.Desktop/Features/ConversionPipeline/ConversionPipeline.Tests.csproj --no-restore`
Expected: PASS (0 failed).

```bash
git add src/Reviteer.Desktop/Features/AiProviders/AiToolCallingOrchestrator.Managed.cs src/Reviteer.Desktop/Features/AiProviders/AiProviders.test
git commit -m "Avoid duplicate /v1/ai/reserve call during guided runs"
```

---

## Phase 4: Surface `ManagedInferenceConfigured` in UI & Fix `dev:neon` Mock Guard

**Files:**
- Modify: `reviteer-managed-ai-gateway/src/index.ts:34-39`
- Modify: `reviteer-managed-ai-gateway/scripts/super-admin.test.mjs`
- Modify: `src/Reviteer.Desktop.UI/src/features/guided-conversion/components/GuidedProviderFields.tsx:40-73`
- Modify: `src/Reviteer.Desktop.UI/src/shared/i18n/locales/en.json` and `ar.json`

- [ ] **Step 1: Write failing test for `mockEnabled` with `dev:neon` in `super-admin.test.mjs`**

Extract `isDevMockEnabled(env)` into `reviteer-managed-ai-gateway/src/super-admin.ts` and test that `MANAGED_AI_DEV_MOCK === '1'` with `BETTER_AUTH_URL = 'http://127.0.0.1:8787'` and a Neon `DATABASE_URL` (`postgres://user:pass@ep-demo.us-east-2.aws.neon.tech/neondb`) returns `true` when `HYPERDRIVE` is unset, and `false` when `HYPERDRIVE` is set or `BETTER_AUTH_URL` is non-loopback.

- [ ] **Step 2: Run gateway test to verify RED**

Run: `node --test reviteer-managed-ai-gateway/scripts/super-admin.test.mjs`
Expected: FAIL (`isDevMockEnabled` not exported).

- [ ] **Step 3: Implement `isDevMockEnabled` and `ManagedInferenceConfigured` warning**

1. In `reviteer-managed-ai-gateway/src/super-admin.ts` & `src/index.ts`:
   ```ts
   export function isDevMockEnabled(env: {
     MANAGED_AI_DEV_MOCK?: string
     BETTER_AUTH_URL?: string
     HYPERDRIVE?: unknown
   }): boolean {
     return env.MANAGED_AI_DEV_MOCK === '1'
       && new URL(env.BETTER_AUTH_URL ?? 'https://invalid.invalid').hostname === '127.0.0.1'
       && !env.HYPERDRIVE
   }
   ```
   Use `isDevMockEnabled(env)` in `index.ts`.
2. In `en.json` / `ar.json` under `"guided"`:
   - `en.json`: `"managedUnconfigured": "Managed DeepSeek is not configured in this build. Choose a personal API key profile or run a DEBUG build."`
   - `ar.json`: `"managedUnconfigured": "خدمة DeepSeek المُدارة غير مهيأة في هذا الإصدار. اختر ملف مفتاح API شخصي."`
3. In `GuidedProviderFields.tsx`:
   - When `connection === MANAGED && !data.managedInferenceConfigured`, render `<p className="text-xs text-destructive">{t('guided.managedUnconfigured')}</p>`.

- [ ] **Step 4: Run gateway & UI tests, then commit Phase 4**

Run:
- `node --test reviteer-managed-ai-gateway/scripts/super-admin.test.mjs`
- `Push-Location reviteer-managed-ai-gateway; pnpm exec tsc --noEmit; Pop-Location`
- `Push-Location src/Reviteer.Desktop.UI; npx tsc --noEmit; npm test -- --run GuidedReview AccountSheet; Pop-Location`
Expected: All PASS.

```bash
git add reviteer-managed-ai-gateway/ src/Reviteer.Desktop.UI/src/features/guided-conversion/ src/Reviteer.Desktop.UI/src/shared/i18n/locales/
git commit -m "Allow dev:neon mock mode on loopback and warn when Managed AI is unconfigured"
```
