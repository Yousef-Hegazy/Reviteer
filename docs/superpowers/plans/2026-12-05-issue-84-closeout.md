# Issue #84 Guided Conversion Closeout Plan

> **For agentic workers:** Use superpowers:executing-plans in one session. Steps use checkbox syntax. Keep inspection to the files and test cases named below.

**Goal:** Verify the merged Simplified workflow against issue #84 and close the issue after resolving any confirmed gaps.

**Architecture:** Keep one Workspace, local conversion pipeline, and host clarification session for both modes. Test through existing IPC and review surfaces, then patch only behavior that fails.

**Tech Stack:** .NET 10, Photino, React, TanStack Query, Zustand, shadcn/ui, xUnit and Vitest.

**Spec:** [Issue #84](https://github.com/Yousef-Hegazy/Reviteer/issues/84) and the #84 frames in `DESIGN.md`. Use the issue’s exact surgical grep for requirements.

## Global constraints

- Start from current `main`. Both the #83 Standards library and #84 Workspace are merged. Gate 1 passed after the merge.
- Keep the viewport mounted, UI work asynchronous, and file paths and credentials inside existing trusted boundaries.
- Preserve keyboard access, English and Arabic RTL, mixed-direction identifiers, and light and dark themes.
- Require explicit decisions and current-revision build approval. A disconnected Revit bridge permits local prep and blocks paid conversion dispatch.

## Review focus

- Revit drops between the estimate and Send, or between review and build.
- Reconnect repeats a streamed event or replays a batch with a dependent question.
- The user changes chat language after selecting an answer.
- A file, template, or profile changes after the user reviewed the project.
- A narrow RTL window or keyboard-only user cannot reach Send, Submit answer, or Open Revit.

### Task 1 — Pin readiness, budgets, and approval

**Files:** `src/Reviteer.Desktop/Features/AiProviders/GuidedQuestionHandler.cs`, `src/Reviteer.Desktop/Features/ScopedMcp/`, `src/Reviteer.Desktop.UI/src/features/preflight-exceptions/components/AmberExceptionDrawer.tsx`, `src/Reviteer.Desktop/Features/AiProviders/AiProviders.test`.

- [ ] Verify with existing host fakes that disconnect after estimate yields zero paid calls for both managed and personal providers, while local validation still works. Verify a build from an edited revision is rejected, including the race after clicking approval.
- [ ] For any gap, add a focused failing test. Reuse host readiness and reviewed-fingerprint checks so stale or disconnected requests fail before dispatch. Run the affected test, then commit the fix.

### Task 2 — Verify the shared question queue and language

**Files:** `src/Reviteer.Desktop/Features/AiProviders/ConversionQuestionSession.cs`, `src/Reviteer.Desktop/Features/AiProviders/ConversionQuestions.test`, `src/Reviteer.Desktop.UI/src/features/guided-conversion/api/useGuidedQuestions.ts`, `src/Reviteer.Desktop.UI/src/features/guided-conversion/components/GuidedReview.tsx`, `src/Reviteer.Desktop.UI/src/features/guided-conversion/__tests__/GuidedReview.test.tsx`.

- [ ] Verify a complete native event is actionable before the turn ends. Verify batch delivery uses the same cards and is labeled as app-managed. Replay on reconnect in both modes and assert one card per ID, preserved choices, and at most five unique questions.
- [ ] Verify an answered dependency releases only a revalidated question and that Advanced receives the same history. Switch chat language with a pending selection. Preserve IDs, source text, project state, and the selected option. Check current question wording, rationale, status, and errors against the chosen language.
- [ ] Pin confirmed gaps with focused tests, fix the host queue or its existing UI binding, rerun the affected tests, and commit.

### Task 3 — Verify the packaged flow and close

**Entry points:** `src/Reviteer.Desktop.UI/package.json`, `src/Reviteer.Desktop/Reviteer.Desktop.csproj`, `scripts/hygiene-changed.ps1`, `scripts/sync-github-state.ps1`.

- [ ] Build the current frontend and desktop together. With a compatible Revit add-in, a test DWG/DXF, and a provisioned Reviteer session, run Simplified from import through estimate, Send, clarification, explicit build approval, QA and reopening the saved RVT. Switch to Advanced mid-flow and confirm the project remains available. If live credentials or a test drawing are unavailable, record the exact missing input and still complete the mock and accessibility checks.
- [ ] Exercise one keyboard-only and screen-reader pass in English LTR and Arabic RTL. Check both themes and a narrow desktop width. Include the Recommended rationale, explicit answer submission, warning disclosure, Open Revit recovery, and mixed-direction CAD labels and units.
- [ ] Run `powershell -ExecutionPolicy Bypass -File scripts/hygiene-changed.ps1`. Record test counts, skips, and whether provider and Revit checks were live or simulated.
- [ ] After acceptance is verified or the developer explicitly accepts any remaining verification gap, push `main`. Switch GitHub CLI to `Yousef-Hegazy`, close #84 with the evidence, run `scripts/sync-github-state.ps1`, commit and push the queue. Confirm GitHub reports CLOSED.

**Execution approach:** One native session. Reuse existing tests and fixtures. Add regression cases only for uncovered behavior.
