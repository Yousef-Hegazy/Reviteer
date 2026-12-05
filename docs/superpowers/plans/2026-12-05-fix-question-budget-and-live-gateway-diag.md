# Fix Question Budget Exhaustion & Live Gateway 503 Diagnostics Plan

> **For agentic workers:** Each Phase below is self-contained and can be executed in a separate session using `superpowers:executing-plans`. Follow RED → GREEN → Commit strictly.

**Goal:** Prevent failed guided AI turns from exhausting the local `ConversionQuestionSession` output budget and make gateway `503` responses distinguish missing `DEEPSEEK_API_KEY` from disabled `MANAGED_AI_LIVE_ENABLED`.

**Architecture:** `ConversionQuestionContext` raises its default `InputTokenBudget` / `OutputTokenBudget` to accommodate 12–16 MCP tool rounds and `AiToolCallingOrchestrator.Questions.cs` stops charging `outputLimit` when a turn fails with `0` completion tokens. On the gateway, `/v1/ai/chat` and `/v1/ai/ocr` report `provider_key_missing` vs `provider_disabled` instead of a generic `provider_unavailable`, and `ManagedDeepSeekGatewayClient` surfaces those exact messages.

**Tech Stack:** .NET 10, xUnit v3, Hono + TypeScript.

**Spec:** Follow-up root-cause fixes after `554c5f4`.

## Global Constraints

- Never store or log `DEEPSEEK_API_KEY` values (`SEC-01`).
- Never read full files in `docs/`, `generated.ts`, or `en.json`/`ar.json`.

## Review Focus

- Two failed `Send` attempts with `0` completion tokens do NOT trigger `"Conversion question budget exhausted."` on the third attempt.
- A gateway missing `DEEPSEEK_API_KEY` returns `503 provider_key_missing` and displays `"Gateway DEEPSEEK_API_KEY is not configured."` in the UI instead of `"Managed inference is unavailable."`.

---

## Phase 1: Fix `ConversionQuestionSession` Output Budget Exhaustion

**Files:**
- Modify: `src/Reviteer.Desktop/Features/AiProviders/ConversionQuestionContext.cs:17-18`
- Modify: `src/Reviteer.Desktop/Features/AiProviders/AiToolCallingOrchestrator.Questions.cs:50-55`
- Test: `src/Reviteer.Desktop/Features/AiProviders/AiProviders.test`

- [ ] **Step 1: Write failing test in `AiProviders.test`**

Add `FailedQuestionTurns_DoNotExhaustOutputBudget`:
- Create a `ConversionQuestionSession` and `ConversionQuestionContext` (default budgets) with a stubbed provider that fails (`NetworkError`, `0` completion tokens) 3 times, then succeeds on the 4th attempt.
- Assert the 4th attempt does NOT return `"Conversion question budget exhausted."` and succeeds.

- [ ] **Step 2: Run test to verify RED**

Run: `dotnet test --project src/Reviteer.Desktop/Features/ConversionPipeline/ConversionPipeline.Tests.csproj --no-restore --filter "FullyQualifiedName~FailedQuestionTurns_DoNotExhaustOutputBudget"`
Expected: FAIL (`"Conversion question budget exhausted."` on attempt 3).

- [ ] **Step 3: Raise default budgets and stop charging `outputLimit` on failed turns**

1. In `ConversionQuestionContext.cs` lines 17-18:
   ```csharp
   int InputTokenBudget = 131072,
   int OutputTokenBudget = 65536,
   ```
2. In `AiToolCallingOrchestrator.Questions.cs` line 52:
   ```csharp
   session.RecordUsage(questions.Locale, stream ? "stream" : "batch", result.Usage, estimate, result.Succeeded ? maxOutput : 0);
   ```

- [ ] **Step 4: Run backend tests & commit Phase 1**

Run: `dotnet test --project src/Reviteer.Desktop/Features/ConversionPipeline/ConversionPipeline.Tests.csproj --no-restore`
Expected: PASS (0 failed).

```bash
git add src/Reviteer.Desktop/Features/AiProviders/ConversionQuestionContext.cs src/Reviteer.Desktop/Features/AiProviders/AiToolCallingOrchestrator.Questions.cs src/Reviteer.Desktop/Features/AiProviders/AiProviders.test
git commit -m "Prevent failed guided turns from exhausting local output budget"
```

---

## Phase 2: Distinguish `provider_key_missing` vs `provider_disabled` on Gateway 503

**Files:**
- Modify: `reviteer-managed-ai-gateway/src/index.ts`
- Modify: `src/Reviteer.Desktop/Features/AiProviders/ManagedDeepSeekGatewayClient.cs:390-405`
- Test: `src/Reviteer.Desktop/Features/AiProviders/AiProviders.test`

- [ ] **Step 1: Write failing test in `AiProviders.test`**

Add `ManagedDeepSeekGatewayClient_MapsProviderKeyMissing_ToActionableMessage`:
- Stub `/v1/ai/chat` to return `503` with `{"reason":"provider_key_missing"}`.
- Assert `CompleteAsync` returns `ErrorMessage == "Gateway DEEPSEEK_API_KEY is not configured."`.

- [ ] **Step 2: Run test to verify RED**

Run: `dotnet test --project src/Reviteer.Desktop/Features/ConversionPipeline/ConversionPipeline.Tests.csproj --no-restore --filter "FullyQualifiedName~MapsProviderKeyMissing"`
Expected: FAIL (returns generic fallback message).

- [ ] **Step 3: Update gateway 503 reasons and desktop mapping**

1. In `reviteer-managed-ai-gateway/src/index.ts`:
   ```ts
   const liveKey = resolveLiveDeepSeekKey(env)
   if (!liveKey) {
     const reason = env.MANAGED_AI_LIVE_ENABLED === '1' ? 'provider_key_missing' : 'provider_disabled'
     return c.json({ reason }, 503)
   }
   ```
2. In `ManagedDeepSeekGatewayClient.cs` (`ReadGatewayError` switch):
   ```csharp
   "provider_key_missing" => "Gateway DEEPSEEK_API_KEY is not configured.",
   "provider_disabled" => "Managed inference is disabled on the gateway (MANAGED_AI_LIVE_ENABLED != 1).",
   ```

- [ ] **Step 4: Run gateway & backend tests, then commit Phase 2**

Run:
- `Push-Location reviteer-managed-ai-gateway; pnpm exec tsc --noEmit; Pop-Location`
- `dotnet test --project src/Reviteer.Desktop/Features/ConversionPipeline/ConversionPipeline.Tests.csproj --no-restore`
Expected: All PASS.

```bash
git add reviteer-managed-ai-gateway/src/index.ts src/Reviteer.Desktop/Features/AiProviders/ManagedDeepSeekGatewayClient.cs src/Reviteer.Desktop/Features/AiProviders/AiProviders.test
git commit -m "Surface actionable gateway 503 reasons for missing key vs disabled live mode"
```
