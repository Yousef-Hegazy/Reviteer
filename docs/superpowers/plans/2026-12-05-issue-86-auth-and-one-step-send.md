# Issue #86 In-App Better Auth, Device Entitlement & One-Step Simplified Send Plan

> **For agentic workers:** Use `superpowers:executing-plans` (or `superpowers:subagent-driven-development`) task-by-task. Steps use checkbox (`- [ ]`) syntax.

**Goal:** Add in-app Better Auth sign-in/sign-up and subscription/allowance status, remove manual `REVITEER_MANAGED_AI_*` env var setup for local/pilot runs, and collapse Simplified mode's `Send` button into a single-step action.

**Architecture:** The external `reviteer-managed-ai-gateway` keeps the DeepSeek API key server-side and exposes `/api/auth/*` (Better Auth) plus `/v1/ai/status` (returning entitlement and remaining monthly jobs). `Reviteer.Desktop` computes a salted Windows `MachineGuid` SHA-256 device hash, stores the Better Auth bearer token in current-user DPAPI storage, and exposes `auth.*` IPC handlers to a minimal React Account sheet and inline Managed DeepSeek prompt. `GuidedReview` merges `prepare` + `run` into one `Send` flow.

**Tech Stack:** .NET 10, Photino, DPAPI (`OcrSessionTokenProtection`), React 19, TanStack Query, Zustand, `shadcn/ui`, Hono + Better Auth, xUnit v3, Vitest.

**Spec:** [Issue #86](https://github.com/Yousef-Hegazy/Reviteer/issues/86) and `FR-24` in `docs/01_-_Reviteer_Product_&_System_Requirements_(FRD_+_NFRD).md`.

## Token Efficiency Rules (Mandatory for Implementer)

- **Never read full files** in `docs/`, `generated.ts`, or `en.json`/`ar.json`. Use `rg -n` to locate exact lines, then read ≤ 100-line slices.
- **Run targeted tests per task** (`dotnet test --project ...` or `npm test -- --run <File>`), and run `scripts/hygiene-changed.ps1` only once before closing.
- **No unrequested refactors** outside the listed files.

## Global Constraints

- Never store or expose raw DeepSeek keys or Better Auth bearer tokens in renderer state, `localStorage`, logs, or IPC payloads (`SEC-01`, `NFR-14`).
- Allow `http://127.0.0.1` gateway URLs **only** under `#if DEBUG`; Release builds require `https://`.
- Use `@/*` path aliases, `shadcn/ui` primitives from `@/shared/ui/*`, semantic tokens (`tokens.css`), and logical Tailwind classes (`ms-`, `me-`, `text-start`) for EN/AR RTL and Light/Dark themes.

## Review Focus

- User selects Managed DeepSeek while signed out: `Send` prompts sign-in inline without dispatching `/v1/ai/reserve`.
- User signs in on a machine whose `deviceHash` is not yet entitled: Account sheet and `Send` clearly show *"Subscription or device entitlement required"* instead of a generic network error.
- User has `0` remaining monthly jobs: single-click `Send` refuses cleanly before `/v1/ai/chat` with zero paid calls.
- User switches `en` <-> `ar` or Light <-> Dark inside the Account sheet: RTL direction and semantic contrast hold.
- Bearer token never appears in any `auth.*` IPC response JSON.

---

### Task 1: Gateway `/v1/ai/status` Entitlement & Remaining Jobs

**Files:**
- Modify: `reviteer-managed-ai-gateway/src/ledger.ts`
- Modify: `reviteer-managed-ai-gateway/src/index.ts:90-95`
- Modify: `reviteer-managed-ai-gateway/scripts/test-pilot.mjs:42-46`

- [ ] **Step 1: Add `status(identity)` to `Ledger` and wire `POST /v1/ai/status`**

In `reviteer-managed-ai-gateway/src/ledger.ts`, add a `status(identity: Identity)` method that queries `entitlements` and current-month `jobs` count and returns `{ entitled: boolean, remainingJobs: number, monthlyJobs: number }` without creating a job or throwing on missing entitlement (`entitled: false, remainingJobs: 0, monthlyJobs: 0`).

In `reviteer-managed-ai-gateway/src/index.ts`, replace `if (operation === 'status') return c.body(null, 204)` with a call to `ledger.status(identity)` returning `c.json(statusSummary)` (HTTP 200).

- [ ] **Step 2: Update `test-pilot.mjs` assertion and run gateway typecheck/test**

In `reviteer-managed-ai-gateway/scripts/test-pilot.mjs`, update line 44 from `status === 204` to check `status === 200` and `entitled === true`, `remainingJobs === 1`.

Run in `reviteer-managed-ai-gateway/`: `pnpm exec tsc --noEmit` (Expected: exit 0).

- [ ] **Step 3: Commit Task 1**

```bash
git add reviteer-managed-ai-gateway/src/ledger.ts reviteer-managed-ai-gateway/src/index.ts reviteer-managed-ai-gateway/scripts/test-pilot.mjs
git commit -m "Return entitlement and remainingJobs from /v1/ai/status (#86)"
```

---

### Task 2: Auth Contracts & `ContractGen`

**Files:**
- Modify: `src/Reviteer.Contracts/AiProviderContracts.cs`
- Generated: `src/Reviteer.Desktop.UI/src/shared/contracts/generated.ts` (via `ContractGen` only; never hand-edit)

- [ ] **Step 1: Add account auth DTOs to `AiProviderContracts.cs`**

```csharp
public sealed record AccountSignInRequest(string Email, string Password, string? Name = null, bool CreateAccount = false);

public sealed record AccountSessionStatus(
    bool SignedIn,
    string? Email,
    string? DisplayName,
    bool Entitled,
    int? RemainingJobs,
    string DeviceHashPrefix,
    string? StatusReason = null);
```

- [ ] **Step 2: Run ContractGen and verify build**

Run: `dotnet run --project tools/Reviteer.ContractGen`
Expected: `generated.ts` updated with `AccountSignInRequest` and `AccountSessionStatus`, exit 0.

- [ ] **Step 3: Commit Task 2**

```bash
git add src/Reviteer.Contracts/AiProviderContracts.cs src/Reviteer.Desktop.UI/src/shared/contracts/generated.ts
git commit -m "Add account auth contracts (#86)"
```

---

### Task 3: Desktop DPAPI Session Store, Device Hash, DEBUG Loopback & Auth IPC

**Files:**
- Modify: `src/Reviteer.Desktop/Features/AiProviders/ManagedDeepSeekGatewayClient.cs:30-110,418-424`
- Create: `src/Reviteer.Desktop/Features/AiProviders/ManagedAccountService.cs`
- Modify: `src/Reviteer.Desktop/Features/AiProviders/AiProvidersRegistration.cs`
- Test: `src/Reviteer.Desktop/Features/AiProviders/AiProviders.test`

**Interfaces:**
- Produces IPC methods: `auth.status`, `auth.signIn`, `auth.signOut` (all returning `AccountSessionStatus`).

- [ ] **Step 1: Write failing tests in `AiProviders.test`**

Add tests for:
1. `ManagedAccountService` signs in via `/api/auth/sign-in/email`, reads `set-auth-token` header (or JSON `token`), writes DPAPI-encrypted session to the default `%LocalAppData%\Reviteer\managed-session.bin` path, queries `/v1/ai/status`, returns `AccountSessionStatus` with **no bearer token** in the serialized IPC payload, and `auth.signOut` deletes the file.
2. In `DEBUG`, `http://127.0.0.1:8787` satisfies `ManagedDeepSeekGatewayClient.IsConfigured` when `ManagedInferenceEnabled` is true (and default `ReadOptionsFromEnvironment()` enables `http://127.0.0.1:8787` in `#if DEBUG` when env vars are unset).

Run: `dotnet test --project src/Reviteer.Desktop/Features/ConversionPipeline/ConversionPipeline.Tests.csproj --no-restore`
Expected: FAIL (compile/missing `ManagedAccountService`).

- [ ] **Step 2: Implement `ManagedAccountService.cs`, DPAPI save/clear, and `DEBUG` gateway default**

1. In `ManagedDeepSeekGatewayClient.cs`:
   - Default `sessionPath` when `REVITEER_MANAGED_AI_SESSION_FILE` is unset to `Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Reviteer", "managed-session.bin")`.
   - Add `SaveSessionAsync` / `ClearSession` using `OcrSessionTokenProtection.Protect` / `File.Delete`.
   - In `IsConfigured`, allow `http://127.0.0.1` / `http://localhost` only inside `#if DEBUG`.
   - In `ReadOptionsFromEnvironment()`, under `#if DEBUG`, default to `new ManagedAiGatewayOptions("http://127.0.0.1:8787", ManagedInferenceEnabled: true)` when env vars are unset.
2. Create `ManagedAccountService` (computes deterministic salted SHA-256 of Windows `MachineGuid` + `Environment.MachineName`, calls `/api/auth/sign-in/email` or `/api/auth/sign-up/email` with `Origin` header, calls `/v1/ai/status`, never returns token to renderer) + IPC handlers (`auth.status`, `auth.signIn`, `auth.signOut`) and register them in `AiProvidersRegistration.cs`.

- [ ] **Step 3: Run backend tests**

Run: `dotnet test --project src/Reviteer.Desktop/Features/ConversionPipeline/ConversionPipeline.Tests.csproj --no-restore`
Expected: PASS (0 failed).

- [ ] **Step 4: Commit Task 3**

```bash
git add src/Reviteer.Desktop/Features/AiProviders/ src/Reviteer.Desktop/Features/AiProviders/AiProviders.test
git commit -m "Add DPAPI Better Auth session service, IPC handlers, and DEBUG gateway default (#86)"
```

---

### Task 4: Account Sheet UI & Header User Button

**Files:**
- Create: `src/Reviteer.Desktop.UI/src/features/account/api/useAccountSession.ts`
- Create: `src/Reviteer.Desktop.UI/src/features/account/components/AccountSheet.tsx`
- Create: `src/Reviteer.Desktop.UI/src/features/account/__tests__/AccountSheet.test.tsx`
- Modify: `src/Reviteer.Desktop.UI/src/features/health-shell/components/HealthShell.tsx:182-192`
- Modify: `src/Reviteer.Desktop.UI/src/App.tsx` (render `<AccountSheet />`)
- Modify: `src/Reviteer.Desktop.UI/src/shared/i18n/locales/en.json` and `ar.json` (add `account.*` keys)

- [ ] **Step 1: Write failing test `AccountSheet.test.tsx`**

Test:
1. Signed-out state renders Email, Password, Sign in / Create account toggle, and submits `auth.signIn`.
2. Signed-in state renders email, entitlement badge (`Active` vs `Entitlement required`), remaining monthly jobs, truncated `deviceHashPrefix` (for admin provisioning), and Sign out (`auth.signOut`).
3. Arabic RTL renders `dir="rtl"` and localized labels.

Run: `Push-Location src/Reviteer.Desktop.UI; npm test -- --run AccountSheet; Pop-Location`
Expected: FAIL (file not found).

- [ ] **Step 2: Implement `useAccountSession.ts`, `AccountSheet.tsx`, i18n keys, and wire `HealthShell.tsx`**

- Use Zustand store (`open`, `setOpen`) + TanStack Query (`['account', 'status']` calling `photinoBridge.invoke('auth.status')`) + mutations (`auth.signIn`, `auth.signOut`).
- Compose strictly with `@/shared/ui/sheet`, `@/shared/ui/button`, `@/shared/ui/input`, `@/shared/ui/label`, `@/shared/ui/badge`, `@/shared/ui/alert`.
- Wire the User button in `HealthShell.tsx:187` to open `AccountSheet` instead of `setActiveView('settings')`.

- [ ] **Step 3: Run `AccountSheet` tests**

Run: `Push-Location src/Reviteer.Desktop.UI; npm test -- --run AccountSheet; Pop-Location`
Expected: PASS.

- [ ] **Step 4: Commit Task 4**

```bash
git add src/Reviteer.Desktop.UI/src/features/account/ src/Reviteer.Desktop.UI/src/features/health-shell/components/HealthShell.tsx src/Reviteer.Desktop.UI/src/App.tsx src/Reviteer.Desktop.UI/src/shared/i18n/locales/
git commit -m "Add Better Auth AccountSheet and wire header account button (#86)"
```

---

### Task 5: One-Step Simplified Send & Inline Sign-In Gate

**Files:**
- Modify: `src/Reviteer.Desktop.UI/src/features/guided-conversion/components/GuidedReview.tsx:45-165`
- Modify: `src/Reviteer.Desktop.UI/src/features/guided-conversion/__tests__/GuidedReview.test.tsx`
- Modify: `src/Reviteer.Desktop.UI/src/shared/i18n/locales/en.json` and `ar.json`

- [ ] **Step 1: Update `GuidedReview.test.tsx` for one-step Send and signed-out guard**

Write tests verifying:
1. When `ManagedDeepSeek` is selected and `account.signedIn === false`, clicking `Send` opens the Account sign-in sheet (or shows an inline sign-in CTA) and makes **zero** `ai.guidedQuestions` calls.
2. When signed in and `Allow AI review` is confirmed, `prepare` succeeds and immediately chains `run` in the **same** turn (no second `Send` click required).
3. When `prepare` returns `reason: 'budget'`, `run` is **not** called and the refusal alert is shown.

Run: `Push-Location src/Reviteer.Desktop.UI; npm test -- --run GuidedReview; Pop-Location`
Expected: FAIL (current `GuidedReview` stops after `prepare`).

- [ ] **Step 2: Implement one-step `Send` in `GuidedReview.tsx`**

In `allowReview()`:
- If `provider.providerKind === 'ManagedDeepSeek'` and `!account.data?.signedIn`, open `AccountSheet` and return.
- Otherwise `await prepare()`, `await mutation.mutateAsync({ kind: 'prepare', ... })`, and immediately `await mutation.mutateAsync({ kind: 'run', locale: language, note })`.
- Update `GuidedReview.test.tsx` existing `Send` test if it previously asserted `run` was not called after `Allow AI review`.

- [ ] **Step 3: Run targeted tests + Gate 1**

Run:
- `Push-Location src/Reviteer.Desktop.UI; npm test -- --run GuidedReview AccountSheet; Pop-Location`
- `powershell -ExecutionPolicy Bypass -File scripts/hygiene-changed.ps1`
Expected: All PASS, `Gate 1 PASS`.

- [ ] **Step 4: Commit & close `#86`**

```bash
git add src/Reviteer.Desktop.UI/src/features/guided-conversion/ src/Reviteer.Desktop.UI/src/shared/i18n/locales/
git commit -m "Collapse Simplified Send to one step with inline sign-in gate (#86)"
git push origin main
gh auth switch --user Yousef-Hegazy
gh issue close 86 --comment "Closed with Gate 1 PASS"
powershell -ExecutionPolicy Bypass -File scripts/sync-github-state.ps1
git add AGENT_QUEUE.md && git commit -m "Sync delivery queue after closing issue 86" && git push origin main
```
