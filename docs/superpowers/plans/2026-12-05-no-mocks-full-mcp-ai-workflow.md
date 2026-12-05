# Remove All Mocks & Enable Full Automated MCP AI Workflow Plan

> **For agentic workers:** Each Phase below is self-contained and can be executed in its own session using `superpowers:executing-plans`. Follow RED → GREEN → Commit strictly.

**Goal:** Remove all runtime mocks from the gateway and desktop app, provide rich CAD/standards/MCP context to the LLM, increase `MaxToolRounds` to 12–16, and let the AI autonomously inspect preflight, propose/apply mappings, ask clarifications only when needed, and invoke `reviteer.build.start` via `ScopedMcpToolHost` to generate the `.rvt` file without manual "Review conversion" / "Accept & Build" clicks.

**Architecture:**
1. `reviteer-managed-ai-gateway` removes `MANAGED_AI_DEV_MOCK`, `mockEnabled`, and `mockChatCompletion`, calling real `https://api.deepseek.com/chat/completions` whenever `MANAGED_AI_LIVE_ENABLED=1` and `DEEPSEEK_API_KEY` are configured (including local `wrangler dev`).
2. `AiToolCallingOrchestrator` fixes per-round `AttemptId` uniqueness (`{attemptId}-{round}`), raises `MaxToolRounds` to `16`, and exposes `ScopedMcpToolHost` tool definitions (`reviteer.preflight.get`, `reviteer.mapping.propose`, `reviteer.mapping.apply`, `reviteer.build.start`, `reviteer.build.status`, `reviteer.standards.get`) to the LLM.
3. `GuidedQuestionHandler` registers the active `PreviewSession` + approval token in `McpScopeRegistry` upon sharing consent, enriches `ConversionQuestionContext` with CAD layers, counts, coordination units/levels, and firm profile rules, and returns `buildJobId` when the AI starts the Revit build.
4. `GuidedReview.tsx` hands `buildJobId` to `useProjectImportStore.startJob` so `BuildProgressSection` immediately tracks `.rvt` generation to completion.

**Tech Stack:** .NET 10, xUnit v3, Hono + DeepSeek API, React 19, TanStack Query, Zustand, Vitest.

## Global Constraints

- Never store or expose `DEEPSEEK_API_KEY` or Better Auth tokens in renderer state, `localStorage`, logs, or IPC payloads (`SEC-01`, `NFR-14`).
- Never read full files in `docs/`, `generated.ts`, or `en.json`/`ar.json`.
- Use `@/*` path aliases, `shadcn/ui` primitives, semantic tokens, and logical Tailwind classes.

## Review Focus

- Local `wrangler dev` with `MANAGED_AI_LIVE_ENABLED=1` and `DEEPSEEK_API_KEY` calls `api.deepseek.com` (never returns hardcoded mock strings).
- Multi-round MCP tool calling (`round > 0`) uses unique `attemptId` values so `/v1/ai/chat` never fails with `409 attempt_already_claimed`.
- AI receives actual CAD layer names, element counts, suggested categories, units/levels, firm rules, and `fileScopeId` + `approvalToken`.
- When AI calls `reviteer.build.start` and returns `questions: []`, Simplified mode immediately shows live `.rvt` build progress and `Open in Revit` without requiring the user to click `Review conversion` → `Accept & Build`.

---

## Phase 1: Remove All Gateway Runtime Mocks & Enable Live DeepSeek Locally

**Files:**
- Modify: `reviteer-managed-ai-gateway/src/index.ts`
- Modify: `reviteer-managed-ai-gateway/src/super-admin.ts`
- Modify: `reviteer-managed-ai-gateway/scripts/super-admin.test.mjs`
- Modify: `reviteer-managed-ai-gateway/.dev.vars.example`
- Modify local (untracked): `reviteer-managed-ai-gateway/.dev.vars` (remove `MANAGED_AI_DEV_MOCK=1`, set `MANAGED_AI_LIVE_ENABLED=1`)

- [ ] **Step 1: Update `super-admin.test.mjs` to test live-key resolution and remove mock tests**

Replace `mockChatCompletion` and `isDevMockEnabled` tests in `reviteer-managed-ai-gateway/scripts/super-admin.test.mjs` with `resolveLiveDeepSeekKey` tests:

```js
import assert from 'node:assert/strict'
import test from 'node:test'
import { isSuperAdminEmail, resolveLiveDeepSeekKey } from '../src/super-admin.ts'

test('isSuperAdminEmail matches configured email case-insensitively with whitespace', () => {
  const configured = ' admin@example.com , YousefAshraf14725@gmail.com '
  assert.equal(isSuperAdminEmail(configured, 'yousefashraf14725@gmail.com'), true)
  assert.equal(isSuperAdminEmail(configured, 'other@gmail.com'), false)
})

test('resolveLiveDeepSeekKey returns key in both local dev and production when live is enabled', () => {
  assert.equal(resolveLiveDeepSeekKey({ MANAGED_AI_LIVE_ENABLED: '1', DEEPSEEK_API_KEY: 'sk-test' }), 'sk-test')
  assert.equal(resolveLiveDeepSeekKey({ MANAGED_AI_LIVE_ENABLED: '0', DEEPSEEK_API_KEY: 'sk-test' }), undefined)
  assert.equal(resolveLiveDeepSeekKey({ MANAGED_AI_LIVE_ENABLED: '1', DEEPSEEK_API_KEY: '' }), undefined)
})
```

- [ ] **Step 2: Run test to verify RED**

Run: `node --test reviteer-managed-ai-gateway/scripts/super-admin.test.mjs`
Expected: FAIL (`resolveLiveDeepSeekKey` not exported).

- [ ] **Step 3: Remove `mockEnabled`, `mockChatCompletion`, `MANAGED_AI_DEV_MOCK`, and `HYPERDRIVE`/`https://` gate**

1. In `reviteer-managed-ai-gateway/src/super-admin.ts`:
   - Remove `mockChatCompletion` and `isDevMockEnabled`.
   - Export:
     ```ts
     export function resolveLiveDeepSeekKey(env: {
       MANAGED_AI_LIVE_ENABLED?: string
       DEEPSEEK_API_KEY?: string
     }): string | undefined {
       const key = env.DEEPSEEK_API_KEY?.trim()
       return env.MANAGED_AI_LIVE_ENABLED === '1' && key ? key : undefined
     }
     ```
2. In `reviteer-managed-ai-gateway/src/index.ts`:
   - Remove `MANAGED_AI_DEV_MOCK`, `mockEnabled`, and all `mock` branches.
   - Replace `allowSignUp` in `withAuth` with `env.MANAGED_AI_ALLOW_SIGNUP === '1' || new URL(env.BETTER_AUTH_URL ?? 'https://invalid.invalid').hostname === '127.0.0.1'`.
   - Use `const liveKey = resolveLiveDeepSeekKey(env)` and `if (!liveKey) return c.json({ reason: 'provider_unavailable' }, 503)`.
   - Call `await recognizePage(liveKey, image)` and `await completeDeepSeek(liveKey, outbound)` unconditionally.
3. Update `.dev.vars.example` (remove `MANAGED_AI_DEV_MOCK=1`, add `MANAGED_AI_LIVE_ENABLED=1` and `DEEPSEEK_API_KEY=`).

- [ ] **Step 4: Run gateway checks & commit Phase 1**

Run:
- `node --test reviteer-managed-ai-gateway/scripts/super-admin.test.mjs`
- `Push-Location reviteer-managed-ai-gateway; pnpm exec tsc --noEmit; Pop-Location`
Expected: PASS (exit 0).

```bash
git add reviteer-managed-ai-gateway/src/ reviteer-managed-ai-gateway/scripts/super-admin.test.mjs reviteer-managed-ai-gateway/.dev.vars.example
git commit -m "Remove all runtime mocks from gateway and enable live DeepSeek locally"
```

---

## Phase 2: Fix Multi-Round `AttemptId`, Raise `MaxToolRounds` & Expose MCP Tool Definitions

**Files:**
- Modify: `src/Reviteer.Desktop/Features/AiProviders/AiToolCallingOrchestrator.cs:189-210`
- Modify: `src/Reviteer.Desktop/Features/AiProviders/AiToolCallingOrchestrator.Questions.cs`
- Modify: `src/Reviteer.Desktop/Features/AiProviders/ConversionQuestionContext.cs`
- Modify: `src/Reviteer.Desktop/Features/AiProviders/ConversionQuestionSession.Usage.cs`
- Modify: `src/Reviteer.Desktop/Features/AiProviders/AiOrchestrationModels.cs`
- Modify: `src/Reviteer.Desktop/Features/AiProviders/GuidedQuestionHandler.cs`
- Test: `src/Reviteer.Desktop/Features/AiProviders/AiProviders.test`

**Interfaces:**
- Produces `AiToolCallingOrchestrator.BuildScopedMcpToolDefinitions(ScopedMcpToolHost? host)` returning `IReadOnlyList<AiToolDefinition>` with JSON parameter schemas for `reviteer.readiness.check`, `reviteer.standards.get`, `reviteer.preflight.get`, `reviteer.mapping.propose`, `reviteer.mapping.apply`, `reviteer.build.start`, `reviteer.build.status`.

- [ ] **Step 1: Write failing test in `AiProviders.test`**

Add `MultiRoundToolLoop_UsesUniqueAttemptIds_AndReaches12Rounds`:
- Stub `/v1/ai/chat` to track `attemptId` values across 3 tool-call rounds and reject duplicate `attemptId` with `409 attempt_already_claimed`.
- Call `orchestrator.ExecuteAsync` with `MaxToolRounds = 12` and `AttemptId = "1"`.
- Assert `result.Succeeded == true` and all 3 `attemptId` values were distinct (`"1"`, `"1-r1"`, `"1-r2"`).

- [ ] **Step 2: Run test to verify RED**

Run: `dotnet test --project src/Reviteer.Desktop/Features/ConversionPipeline/ConversionPipeline.Tests.csproj --no-restore --filter "FullyQualifiedName~MultiRoundToolLoop_UsesUniqueAttemptIds"`
Expected: FAIL (`409 attempt_already_claimed` on round 1).

- [ ] **Step 3: Implement unique per-round `AttemptId`, `MaxToolRounds = 16` cap, and `BuildScopedMcpToolDefinitions`**

1. In `AiToolCallingOrchestrator.cs`:
   - Raise `maxRounds = Math.Clamp(request.MaxToolRounds, 1, 16);`.
   - In the loop:
     ```csharp
     var attemptId = request.AttemptId is null
         ? round.ToString(System.Globalization.CultureInfo.InvariantCulture)
         : round == 0 ? request.AttemptId : $"{request.AttemptId}-r{round}";
     ```
2. In `AiToolCallingOrchestrator.Questions.cs`:
   - Add `BuildScopedMcpToolDefinitions()` mapping `ScopedMcpToolHost.ListTools()` (passed via `AiToolCallingOrchestrator`) to `AiToolDefinition` schemas for `reviteer.preflight.get`, `reviteer.standards.get`, `reviteer.mapping.propose`, `reviteer.mapping.apply`, `reviteer.build.start`, `reviteer.build.status`, and `reviteer.readiness.check`.
   - Pass `Tools = BuildScopedMcpToolDefinitions()` (when `toolExecutor is ScopedMcpAiToolExecutor`), `MaxToolRounds = 12`, and `ResponseFormat = AiResponseFormatKind.JsonObject` (note: DeepSeek supports `tools` + `json_object` or `text`; use `AiResponseFormatKind.JsonObject` when `Tools` is null/empty, and `AiResponseFormatKind.Text` when `Tools` is non-empty so tool-calling turns are never rejected, then parse the final JSON block from `result.Content`).
3. In `GuidedQuestionService`: raise `AttemptLimit` from `8` to `16`.
4. In `ConversionQuestionContext.cs` & `ConversionQuestionSession.Usage.cs`:
   - Raise `InputTokenBudget` default to `131_072` and `OutputTokenBudget` default to `65_536` (so multi-round tool calls and retries aren't blocked by an 8K cap).
   - In `AiToolCallingOrchestrator.Questions.cs` line 52, only pass `outputLimit` to `RecordUsage` when `result.Succeeded` is true (otherwise pass `0` for `outputLimit` so failed attempts with `0` completion tokens don't burn the entire output budget).

- [ ] **Step 4: Run backend tests & commit Phase 2**

Run: `dotnet test --project src/Reviteer.Desktop/Features/ConversionPipeline/ConversionPipeline.Tests.csproj --no-restore`
Expected: PASS (0 failed).

```bash
git add src/Reviteer.Desktop/Features/AiProviders/
git commit -m "Use unique attemptId per tool round, raise MaxToolRounds, and expose MCP tools"
```

---

## Phase 3: Enrich LLM Context (CAD Layers, Rules, Units/Levels, MCP Scope & Approval Token)

**Files:**
- Modify: `src/Reviteer.Desktop/Features/AiProviders/GuidedQuestionHandler.cs:102-182`
- Modify: `src/Reviteer.Desktop/Features/AiProviders/ConversionQuestionContext.cs`
- Modify: `src/Reviteer.Desktop/Features/ScopedMcp/McpScopeRegistry.cs` (only if needed to expose scope/approval helper)
- Test: `src/Reviteer.Desktop/Features/AiProviders/AiProviders.test`

- [ ] **Step 1: Write failing test in `AiProviders.test`**

Add `GuidedQuestionContext_IncludesLayerNamesRulesAndMcpScope`:
- Run `GuidedQuestionHandler` `"prepare"` then `"run"` with a `PreviewSession` containing `UNMAPPED_LAYER` diagnostics for layer `"A-WALL-INTR"` (suggested `"Walls"`, 14 elements).
- Capture the `messages` sent to the AI provider and assert the user/system prompt contains `"A-WALL-INTR"`, `"Walls"`, `"fileScopeId"`, and `"approvalToken"`.

- [ ] **Step 2: Run test to verify RED**

Run: `dotnet test --project src/Reviteer.Desktop/Features/ConversionPipeline/ConversionPipeline.Tests.csproj --no-restore --filter "FullyQualifiedName~GuidedQuestionContext_IncludesLayerNamesRulesAndMcpScope"`
Expected: FAIL (prompt only contains `"UNMAPPED_LAYER"`).

- [ ] **Step 3: Enrich `GuidedQuestionHandler.cs` and `ConversionQuestionContext.cs`**

1. In `GuidedQuestionHandler.RunAsync`:
   - Group `current.Diagnostics` by `(ReasonCode, CadLayer, SuggestedCategory)` with element counts, building rich `ConversionEvidence` facts like `"Layer 'A-WALL-INTR' (14 elements, suggested: Walls) — UNMAPPED_LAYER"`.
   - Load approved firm rules from `current.Request.ProfilePath` (if present) into `ApprovedConversionRule`s.
   - Register the active `PreviewSession` in `McpScopeRegistry` and issue a revision-bound build `approvalToken` (since the user already clicked `Allow AI review` for this revision), passing `fileScopeId`, `revision`, `fingerprint`, `approvalToken`, `outputPath`, and unit/level summary in `ConversionQuestionContext`.
2. Update `ConversionQuestionContext.BuildMessages` system prompt to instruct the AI:
   - Inspect preflight with `reviteer.preflight.get` if needed, propose & apply confident layer mappings with `reviteer.mapping.propose` + `reviteer.mapping.apply`, and **if no user clarification is needed, call `reviteer.build.start` directly** using the provided `fileScopeId`, `expectedRevision`, `expectedFingerprint`, `approvalToken`, and `allowPartialExport: true`, then return `{"version":1,"questions":[],"buildJobScopeId":"<jobScopeId>"}`.
   - Only return `questions: [...]` when material ambiguity remains.

- [ ] **Step 4: Run backend tests & commit Phase 3**

Run: `dotnet test --project src/Reviteer.Desktop/Features/ConversionPipeline/ConversionPipeline.Tests.csproj --no-restore`
Expected: PASS (0 failed).

```bash
git add src/Reviteer.Desktop/Features/AiProviders/
git commit -m "Enrich LLM context with CAD layers, firm rules, and MCP build scope"
```

---

## Phase 4: Auto-Track AI-Triggered `.rvt` Build in Simplified Mode UI

**Files:**
- Modify: `src/Reviteer.Desktop/Features/AiProviders/GuidedQuestionHandler.cs` (return `buildJobId` when `reviteer.build.start` ran)
- Modify: `src/Reviteer.Desktop.UI/src/features/guided-conversion/api/useGuidedQuestions.ts`
- Modify: `src/Reviteer.Desktop.UI/src/features/guided-conversion/components/GuidedReview.tsx`
- Modify: `src/Reviteer.Desktop.UI/src/features/guided-conversion/__tests__/GuidedReview.test.tsx`

- [ ] **Step 1: Write failing test in `GuidedReview.test.tsx`**

Add a test verifying that when `run` returns `{ ok: true, complete: true, buildJobId: 'job-ai-123' }`, `useProjectImportStore.getState().jobId` is set to `'job-ai-123'` and `jobStatus` transitions to `'running'` automatically (no `Review conversion` → `Accept & Build` click required).

- [ ] **Step 2: Run test to verify RED**

Run: `Push-Location src/Reviteer.Desktop.UI; npm test -- --run GuidedReview; Pop-Location`
Expected: FAIL (`useProjectImportStore.getState().jobId` is `null`).

- [ ] **Step 3: Wire `buildJobId` from `GuidedQuestionHandler` → `useGuidedQuestions` → `useProjectImportStore.startJob`**

1. In `GuidedQuestionHandler.cs`: read the `McpScopeRegistry` / `ConversionJobs` active job ID started during the run (if `reviteer.build.start` succeeded) and return `buildJobId` in the `run` JSON response.
2. In `useGuidedQuestions.ts`: when `action.kind === 'run'` and `response.buildJobId` is present, call `useProjectImportStore.getState().startJob(response.buildJobId, Date.now(), useProjectImportStore.getState().validatedInputKey ?? '')` so `useConversionPollQuery` in `BuildProgressSection` immediately polls and displays live `.rvt` progress + `Open in Revit`.

- [ ] **Step 4: Run full UI + backend tests & commit Phase 4**

Run:
- `dotnet test --project src/Reviteer.Desktop/Features/ConversionPipeline/ConversionPipeline.Tests.csproj --no-restore`
- `powershell -ExecutionPolicy Bypass -File scripts/hygiene-changed.ps1`
Expected: All PASS, `Gate 1 PASS`.

```bash
git add src/Reviteer.Desktop/Features/AiProviders/ src/Reviteer.Desktop.UI/src/features/guided-conversion/
git commit -m "Auto-track AI-started Revit build progress in Simplified mode"
```
