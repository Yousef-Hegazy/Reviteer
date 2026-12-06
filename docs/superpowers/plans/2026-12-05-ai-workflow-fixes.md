# Reviteer AI workflow implementation plan

> Use `superpowers:executing-plans` in each implementation chat. Run each chat on GPT-6 Luna xhigh or max. The named chats are the implementers. The coordinator and release checker also use Luna xhigh or max. Each chat records its own checklist and handoff evidence.

**Goal** — Make the guided conversion advance visibly from an answer to the next decision, a verifiable review or an actionable handoff. Make Advanced manageable at the top of the sidebar, and preserve explicit Revit approval, local data custody and enforceable paid budgets end to end.

**Architecture** — One host-owned intent snapshot drives both surfaces. The model produces bounded questions, advice and read-only tool requests. Local user approval drives mutations and Revit work. The managed gateway supplies typed admission outcomes, versioned estimates and reconciliation.

**Spec** — [Audit and finding IDs](2026-12-05-ai-workflow-audit.md), [design registry](../../../DESIGN.md), and #84’s requirement references. Read only the needed anchors and narrow source matches.

## Start here

**First, open one new chat in the Reviteer repo.** Select GPT-6 Luna at xhigh or max and paste this entire block. This chat coordinates the work and prepares the shared baseline. The existing checkout contains edits that the audit relied on.

```text
You are the coordinator for the Reviteer AI workflow fixes. Read docs/superpowers/plans/2026-12-05-ai-workflow-fixes.md and the linked audit.

Do Phase 0 only. Preserve my current uncommitted changes, prepare one shared Git baseline, and set up isolated worktrees for the implementation chats. Make both plan files available from each worktree.

When Phase 0 is ready, give me the baseline commit, each worktree path, and one ready-to-paste launch prompt per chat. Tell me which chats can start immediately and exactly what the others must wait for. Stop after the setup and handoff.
```

**Then use the coordinator’s launch prompts.** Open a separate Luna xhigh/max chat in each assigned worktree. Paste one prompt per chat. This is the order to follow.

| When | Chats to open |
| --- | --- |
| Phase 0 is ready | Open A (gateway), B (guided backend), C (Revit approvals), and D (Advanced layout) in parallel. D follows its Figma gate before visual coding. |
| B publishes the generated contract | Open E (Simplified UI) when its approved design is also available. |
| A–E report their commits | Give the commit SHAs and test results to the coordinator. Open F (verification) once the coordinator provides the integrated branch. |

If a worker asks for another phase’s commit, give its chat the SHA once that phase publishes it. The coordinator handles cross-worktree integration. If you need to restart a worker chat, use its **Copy/paste prompt** below and provide its assigned worktree and baseline SHA.

## Follow-up when B and E have already run

Keep each phase’s existing commits. Reopen the original chats and give them the following follow-ups. If a phase landed in the integrated branch, have the coordinator assign an isolated follow-up worktree from that integrated commit. Use the latest version of this plan from the main workspace until those documentation edits reach the phase worktrees.

**Paste into Phase B**

```text
Do the focused Phase B follow-up from the latest Reviteer AI workflow
plan. Continue from your existing Phase B commit. Reuse the existing
host-owned answer continuation and check it for one accepted submission,
replay, and a batch of questions. Verify that all paths into
ReadyForApproval require a current, validated buildable conversion plan.
If any path only checks whether questions remain, fix that path and add
the questions-only regression. Publish the follow-up commit, generated
contract revision if it changed, and the test results for Phase E.
```

**Paste into Phase E**

```text
Do the focused Phase E follow-up from the latest Reviteer AI workflow
plan. Start from the commit that contains your completed UI work.
Keep one active question visible at a time. After one Submit answer,
replace the card with the next eligible question or the live checking,
review, or recovery state. Keep previous answers in collapsed history.
The user must never have to find and click Send again to continue.
Add the batch and questions-only regression tests. Wait for the Phase B
follow-up commit before wiring live continuation and review readiness.
Publish your follow-up commit and the test results for Phase F.
```

Give E the SHA that B publishes. If E’s assigned worktree has no completed UI commit, ask that chat for its actual branch or commit before starting the follow-up. Update the coordinator and Phase F with the incremental results.

## Coordination and shared contracts

### Release requirement for questions-only runs

The guided flow has to turn answers into a reviewable conversion. A provider can return questions, suggestions, or a terminal response. The host must use the answers to evaluate current CAD evidence, resolve or identify outstanding decisions, and prepare or revalidate the local conversion plan. A questions-only run followed by an empty or duplicate-only response must never unlock **Review conversion** by itself.

| User-visible state | Required host evidence |
| --- | --- |
| Checking conversion | An active, bounded local check or provider operation that advances the current intent. Show the current stage and allow recovery if it fails. |
| More evidence needed in Simplified | No valid buildable plan exists for the current revision. Preserve answers and show the unresolved item, why it matters, and where the user can act. |
| Review plan / Approve and build | A current-revision, host-validated conversion plan with eligible CAD-derived output, concrete mappings or existing profile rules already verified, and a summary of buildable, excluded, defaulted and unresolved items. Identify available partial export and require separate explicit consent. A valid conversion based entirely on existing rules can qualify and should say so. At this point no RVT has been created. |
| Building in Revit | The host has accepted an explicit approval for that revision and returned an actual build job ID. |
| Model saved / QA | That job has a successful or explicitly partial outcome and a confirmed saved RVT. Reopened QA has its own verified or unavailable status. |

**For a Phase E chat already in progress:** keep independent UI work. Before connecting the approval action, stop and wait for Phase B’s current-revision review-plan evidence and Phase C’s approval/build outcomes. The existing `intent.complete` flag, an empty question list, and a provider-reported job ID each fail this gate. Add the renderer regression for the current symptom even while waiting on those contracts.

### Release requirement for answering questions

- In Simplified, keep one active question card in the same place in the conversation. For both a batch and a streamed turn, show only the next eligible question. Dependent questions stay hidden until their premises are resolved and they are eligible.
- The user selects a choice and presses **Submit answer** once. The host saves that answer and advances the same intent. An eligible next question replaces the card. If tools or checks are still running, show the live stage in the same place, followed by the next question, validated review, or actionable recovery. Initial **Send** starts a new review. Answering uses **Submit answer** through the end of the queue.
- Keep the selected option visible while saving. After success, move that card into collapsed, read-only **Answered questions** history. Put keyboard focus on the next question heading or the next meaningful action, and keep the active card in view. If saving fails, keep the current question and its selected option available for retry. Replays and double clicks must not start a second paid continuation. Handoff still preserves the answers.

### Simplified recovery at the question limit

This follow-up supersedes the earlier acceptance criteria wherever a question limit, verification request, or missing buildable plan sends the user to Advanced. The current live reproduction uses four distinct questions followed by a second batch with three repeats and one new build-scope question. Choosing **Wait — resolve all layers before building** must leave the user in Simplified with their answers and full-build preference intact.

| Answer or result | Next step in Simplified |
| --- | --- |
| **Wait** or **Verify** | Check existing drawing evidence and approved rules. Show the first unresolved item and an action the user can take there, such as confirming a supported mapping, supplying verified information, or rechecking an updated drawing. Leave Build disabled while the full-build requirement cannot be met. |
| **Allow partial export** | Use the current host-validated scope to show what would be built and omitted. Keep approval separate from the answer. If there is no eligible output, show the missing prerequisite and keep the user in Simplified. |
| Five unique questions reached | Close the AI question queue and continue eligible bounded checks. Preserve the answers and decisions through local fixes and revalidation. Show an explicit blocker when the available input is insufficient. An unresolved decision alone never changes modes. |
| **Continue in Advanced** | Hand off only when the user chooses this action. Preserve project, answers, and unresolved items. |

- **Phase B** verifies the exact traced replay in a host test. Four questions plus three repeated IDs and one new build-scope question count as five. `Wait` produces a typed local blocker or current review plan. It neither sets `ReviewInAdvanced` nor dispatches extra paid questions. Use verified CAD layer names and keep element IDs as source references. Keep wait, verify, mapping, partial-export proposal, and explicit handoff semantics distinct. Apply or revalidate local evidence through the current intent and revision without clearing prior answers.
- **Phase C** verifies that the local Simplified actions use the same scoped validation and authority as Advanced. A full-build preference cannot become partial approval through a provider answer. A partial plan with eligible geometry requires explicit consent, and a plan with zero buildable geometry stays blocked.
- **Phase E** shows the host's Simplified recovery and first useful action in the active question area. Use plain EN/AR labels and omit model tool parameters such as `allowPartialExport: true` from visible choices. Leave Advanced available as a secondary deliberate action. Reuse approved states and complete the repo design gate for any new recovery layout.
- **Phase F** reruns the real five-question pattern on the integrated candidate. Verify that **Wait** shows a meaningful Simplified recovery step, **Allow partial export** leads to a clear scope and separate approval only when buildable, and **Continue in Advanced** is the only path that switches modes. Verify returning to a buildable revision preserves the earlier answers.

### Worktree rules

1. One coordinator captures a common baseline containing the existing uncommitted fixes, after accounting for each tracked path and excluding credentials. The auditor evaluated `554c5f4` plus working changes. Record the shared base SHA; a fresh branch at `554c5f4` alone omits relevant work. Preserve the active checkout and existing draft plans.
2. Each session branches from that SHA under `C:\Users\GNM\.codex\worktrees\<phase>\Reviteer` on `codex/ai-<phase>`, with its worktree attached to its chat. Use `-BaseRef <shared-SHA>` when running Gate 1 after commits. Use distinct temp fixture/output folders, local Worker/Vite ports and browser profiles. The integration session alone uses the shared live Revit process and normal gateway account during release verification. Other phases use isolated test instances or deterministic tests. Never run DB migrations, global builds, or mixed interactive Revit trials against the same mutable instance concurrently.
3. Phase B is the sole editor of guided public C# DTOs, generated TypeScript, and guided IPC event definitions. Phase C defines the local authority service in `ScopedMcp/` and owns `CadCoordinationContracts.cs` if profile identity changes the coordination transport. B regenerates TypeScript after C’s contract lands. Phase A owns managed-only provider and budget files. Phase D owns shared intake, build display and Advanced presentation. Phase E owns guided renderer and the locale JSON. Any clash goes to the coordinator before edits. Each phase uses its own new regression test file where that avoids overlap. The coordinator alone merges, resolves shared files, updates `DESIGN.md` or performs GitHub closeout if separately authorized.
4. Agree these boundaries before parallel changes. **Host snapshot** has `intentId`, monotonic `sequence`, `previewRevision`, typed `state`, `reason`, `nextAction`, delivery mode, question records with stable decision ID and card revision, unresolved decisions and optional accepted `buildJobId`. **Answer** carries `intentId`, question ID, card revision, chosen option and operation ID. It returns an authoritative snapshot and permits a single host-owned continuation when eligible. **Gateway** returns structured quote/admission/status and phase-specific failure codes, resolved model, usage/settlement and retryability for a stable intent and dispatch ID. **Local review** binds one approval to an intent, current preview revision and fingerprint, reviewed output scope, approved material decisions, and a separate partial-export choice. None of its authority data is sent to the provider.
5. Use the Stitch → developer review/export → approved local Figma node flow for visible UI layout work. Use approved nodes in `DESIGN.md` where they already cover the change. For a new layout, create the design request and wait for approval and the approved node before visual coding. Nonvisual reproduction and interface tests can progress while design is pending. Keep existing tokens, primitives, logical CSS, keyboard flows and Canvas lifetime.

| Wave | Sessions | Dependency and stop point |
| --- | --- | --- |
| 0 | Baseline and interface coordination | Complete before code branches are created. |
| 1 | A gateway, B guided state, C authority, D Advanced presentation | Start in parallel from the same SHA. B can implement state/IPC tests against the agreed boundaries. Before real paid integration or approval wiring, B stops and waits for A and C commits respectively. D can implement baseline sidebar work once approved. Before connecting the new guided state or handoff, D stops and waits for B’s contract commit. |
| 2 | E Simplified and shared renderer wiring | Start after B publishes the generated contract and after the relevant design gate. Account-only/error-flow tests can be prepared earlier in the E worktree. Stop before integration if the B contract or required approved design is missing. |
| 3 | F integration and release evidence | Stop and wait until A–E report completion and the coordinated merge is ready. Route any behavioral regression to its owning phase. |

**Cross-phase checks** — Five answers with and without outstanding verification. Lost provider response after a charged attempt. A stale approval after a mapping changes the revision. A stale snapshot arriving after newer progress. Arabic shell with preserved Latin identifiers and prior English answers. Resizing while a run is active. A clean case and a partial Advanced export.

## Phase 0 — Freeze baseline and review the interfaces

**Owner and files** — Coordinator. Source baseline, worktree records and phase handoff notes.

- [ ] Record a reproducible base SHA with the current accepted in-progress edits and the audit fixtures. Reproduce the failing cap and fifth-answer case before changing behavior. Record which local config is needed and keep it outside tracked files.
- [ ] Record the shared boundaries above as the review contract. Decide how verified, deferred and unresolved choices map onto local review and authorize mutations. Confirm rate/cap policy and the release treatment of any ledger-exempt admin route. Assign design nodes and follow-up UI story gates.
- [ ] Publish base SHA, owned files, integration order, owner of GitHub actions, design status and expected test commands in the parent chat. Mark Phase 0 done only when all implementation chats can branch from the identical state.

**Copy/paste prompt**

> You are the Reviteer AI fix coordinator on GPT-6 Luna xhigh/max. Read the audit and Phase 0. Preserve the active checkout, publish one reproducible base SHA and the interface/ownership notes, then attach one worktree per phase. Stop and report any missing approved design or product-policy decision to its dependent phase. Mark Phase 0 criteria individually and publish the base SHA.

## Phase A — Managed Worker, allowance, provider and recovery

**Findings** — API-01–05, plus the gateway/account portion of UI-06.

**Owns** — `reviteer-managed-ai-gateway/src/{index,provider,ledger,pricing,auth}.ts`, gateway config/examples, gateway tests/pilot docs, desktop `ManagedDeepSeekGatewayClient.cs`, `AiToolCallingOrchestrator.Managed.cs` and `ManagedAccountService.cs`. B owns the generic provider codecs, generic orchestration and shared DTOs. Publish outcomes to B/E using the agreed IPC vocabulary.

- [ ] Reproduce default-cap rejection and add gateway checks for an admitted normal guided envelope under approved caps, pre-dispatch denial for higher estimates, expired/mismatched devices, and zero chat after a denied quote. Test quote and reserve independently. Verify settled rates and request envelopes under longer tool transcripts. Establish what constitutes one billable attempt and one conversion.
- [ ] Add a policy-based quote path and compare quote/reserve/dispatch under the same rate revision. Ensure standard supported configuration fits the approved policy. Preserve global and per-job ceilings and conservative accounting when usage is unknown. Keep `/status` cheap and distinct from provider readiness or rate policy errors.
- [ ] Test and implement stable per-dispatch claims, accepted duplicate/replay behavior, 30-minute expiry/resume, lost close/reserve replies, concurrent close/dispatch and upstream failure after dispatch. Propagate specific, redacted codes and settlement state. Verify managed usage does not mix with personal usage. Verify allowed production routes enforce the agreed admin policy.
- [ ] Carry configured versus actual response model, finish reason and measured usage. Bring pilot smoke expectations and README in line with live behavior and keep the ordinary smoke isolated. Run gateway `npx --no-install tsc --noEmit`, gateway regression checks, relevant desktop `dotnet test`, and Gate 1. Provide one real, ordinary entitled account quote → reserve → tool turn → close trace showing no duplicate charge.

**Completion** — Mark independently: `[ ] supported defaults admit normal jobs and deny over-cap before paid dispatch` · `[ ] recovery and settlement checks pass` · `[ ] typed failure/model/usage is published` · `[ ] gateway, desktop and live smoke evidence posted`.

**Copy/paste prompt**

> GPT-6 Luna xhigh/max. Implement Phase A only in the AI gateway worktree. Fix quote, admission, per-dispatch identity and settlement under approved caps, then verify a real ordinary-account request. Own managed gateway/client files only. If a generated contract is needed, stop and wait for Phase B’s contract commit. Post the four completion checks, commit SHA and redacted test evidence.

## Phase B — Guided intent, Photino IPC and provider-neutral tool loop

**Findings** — CORE-01–09, generic provider branches of API-02/04/05, and host behavior behind UI-04/05.

**Owns** — `src/Reviteer.Contracts/ConversionQuestionContracts.cs`, guided additions to the relevant contract definitions, `src/Reviteer.Desktop.UI/src/shared/contracts/generated.ts` via ContractGen, `GuidedQuestionHandler.cs`, `ConversionQuestionSession*.cs`, `ConversionQuestionContext.cs`, `AiToolCallingOrchestrator.cs`, `AiToolCallingOrchestrator.Questions.cs`, `AiOrchestrationModels.cs`, `OpenAi*`, and only the guided cancellation/progress plumbing in `Health/IpcDispatcher.cs` and `shared/bridge/photinoBridge.ts`. Own AI test files `AiProviders.test` and `ConversionQuestions.test`. Coordinate any host registration change with C before editing.

- [ ] Add red tests around the live reproduction: four visible cards and one pending dependency, `verify` leaves its decision open, no duplicate run on a replayed answer, fifth answer transitions with no sixth question, one host continuation after valid answer, and terminal snapshot equals the run response. Add empty/duplicate/malformed batch, dangling/reordered dependency and unauthorized evidence cases. Include resolved-all and handoff-required variants.
- [ ] Add `QuestionsOnlyThenEmptyResponseDoesNotUnlockReview` at the guided service boundary. Replay questions, accepted answers and a successful empty/no-op response with zero eligible CAD-derived output and no validated plan. Assert no review payload, no `readyForApproval`, no job ID and a typed actionable recovery state. Also prove that accepted material choices or verified existing rules can produce a concrete review payload after local validation, and that a changed revision invalidates it.
- [ ] Verify one answer submission advances the intent exactly once. In a four-question batch, release the next eligible question without another user operation and withhold any dependency that still needs evidence. After the last eligible answer, advance the bounded checks or publish an actionable state. Replay the same answer operation to confirm there is no duplicate continuation or paid dispatch.
- [ ] Implement a versioned guided snapshot and phases (`preparing`, `awaitingAnswer`, `checking`, `readyForApproval`, `advancedRequired`, `building`, terminal/retryable state). The fifth unique question limits publication; evidence checks and deterministic finalization still work within existing budget and explicit semantics. The host owns exactly-once continuation and attaches it to the answer operation. Preserve previous evidence/decisions without resending unbounded raw transcripts. Use `dotnet run --project tools/Reviteer.ContractGen`, publish DTO/result examples to D/E and note expected stale/update semantics.
- [ ] Unify native events and app-managed batch delivery behind sequence monotonicity. A reconnect asks for a snapshot since the last event. Host-scoped cancellation takes effect on provider, timers and tools; start and close bookkeeping survives a lost browser reply. Recheck readiness before paid dispatch and preserve state on reconnect. Treat missing or contradictory tool results, no-change loops, `length`, missing chunks or blocked tools as distinct, observable outcomes. Build success comes from Phase C’s accepted local job, then triggers progress immediately.
- [ ] Verify per-dispatch usage and round limits in both the personal codec and managed adapter. Add bounded typed traces for intent, attempt, tool name/result code, duration and usage. Keep out provider keys, managed sessions, local paths, full model prompts and source text. Run desktop target tests and Gate 1. Exercise the old 12-round regression and a lost-reply continuation.

**Completion** — Mark independently: `[ ] contract generated and published` · `[ ] fifth question, verify/defer and dependencies covered` · `[ ] progress/cancel/reconnect preserve authoritative state` · `[ ] generic tool and provider regressions pass` · `[ ] A/C integration passes or awaiting precisely named commit`.

**Copy/paste prompt**

> GPT-6 Luna xhigh/max. Implement Phase B only. Resume after answers and do the remaining conversion checks. Reproduce questions followed by an empty response with no buildable plan. Return an actionable state there and publish review-ready evidence only for a current, validated local plan. Follow the five-question limit. Own the contract, IPC and generic tool loop. Stop before paid/approval integration until A and C arrive. Publish the generated contract SHA and report each completion check with evidence.

## Phase C — Local approvals, scope and Revit job lifecycle

**Findings** — AUTH-01–03, PIPE-01 and the scoped side of CORE-07/08/09.

**Owns** — `src/Reviteer.Desktop/Features/ScopedMcp/`, including its tests, and `Features/ConversionPipeline` host handlers for build approval/dispatch if needed. B owns guided routing and spends/continuation, D owns the preflight drawer UI. Offer a local service to bind/consume approval, apply reviewed mappings, start one approved job, read status/cancel, and collect reopened QA evidence. Pass stable identifiers and neutral outcomes across the boundary.

- [ ] Prove that provider-sharing consent and answers alone cannot apply mappings, start a build, overwrite output or authorize partial export. Test a changed revision, partial/overwrite denial, bridge loss at dispatch, parallel start and retry with changed provider call IDs. Add a regression for failed tool outcomes versus an accepted build.
- [ ] Route both Simplified and Advanced builds through host-side approval bound to the current revision and reviewed scope. Split read-only inference capabilities from mutation authority. Keep paths/tokens local and use a stable intent and revision to claim one build, with exact retry outcome and separate explicit partial-export approval.
- [ ] Reproduce PIPE-01 with the bilingual fixture under the Global AIA profile and one profile with different defaults. Pass the validated selected profile into coordination inspection and use the same resolver, profile and revision for preflight and build. Coordinate `CadCoordinationContracts.cs` with B if the request shape changes. Verify the Global AIA case reports 300, 3,600 and 6,900 mm in inspection and the saved RVT, including after a profile switch and after reopened verification. Check explicit elevation overrides still win.
- [ ] Expose the accepted job immediately, preserve applied-but-refreshing changes, and pass explicit progress/cancel and reopened-model QA outcomes to callers. Use verified layer identity and a bounded evidence catalog at the scope boundary. Test an ambiguous retry after Revit may already have saved. Run ScopedMcp/ConversionPipeline tests and Gate 1. Announce the local authority service and result shape for B/D.

**Completion** — Mark independently: `[ ] approvals and outbound minimization enforced at the host` · `[ ] concurrent/retry builds commit once` · `[ ] inspected and saved elevations agree` · `[ ] accepted job, cancel and reopen outcomes available` · `[ ] scoped/bridge tests and Gate 1 pass`.

**Copy/paste prompt**

> GPT-6 Luna xhigh/max. Implement Phase C only. Keep read-only AI separate from local mutation authority. Require explicit build and partial-export consent, guarantee one Revit job across retries, and make inspected and saved elevations agree. Own scoped MCP and the local build pipeline. Stop before changing Guided IPC or UI. Hand the service and coordination contracts to B and D. Report each completion check with SHA and evidence.

## Phase D — Advanced sidebar and shared preflight/build presentation

**Findings** — UI-01/02/05/07/08 in Advanced and shared intake/build status. Coordinate UI-09 with C for host result fields if needed.

**Owns** — `features/project-import/components/`, coordination request wiring in `features/project-import/api/`, relevant `features/project-import/__tests__/`, `features/preflight-exceptions/components/`, `features/qa-reports/` as needed for the reopened comparison, and `AdvancedClarifications.tsx`. Own the shared progress primitive if its ARIA value is involved. Use the Phase 0 snapshot boundary and Phase C build approval/reopen data. Test that boundary with fixtures while Phase E owns `QuestionCard`, the guided hook implementation, both locale files and all guided components other than `AdvancedClarifications`.

- [ ] Use the approved Figma sheet/sidebar node, or complete its design gate. Capture the empty, validated, warning-heavy, handoff, building and complete states at 1350 × 729 and a shorter window. Assert a primary action is visible without scrolling, including after five answered clarifications. Put it in a stable accessible area and use one bounded scrolling body.
- [ ] Group actionable blockers, uncertain scope, unmapped categories, and advisory/defaulted values using existing source counts. Keep the disclosure and keyboard paths to detail, link every action to its source and distinguish queued files from validated files. Preserve Advanced local operation without credentials. Make drag/drop accurately reflect supported native intake. Ensure percentage and accessible progress value agree and that completed/partial outcomes and warnings are discoverable in EN/AR. Show reopened count reconciliation or an explicit unavailable outcome in Reports and distinguish it from planned versus created build accounting.
- [ ] Wait for B’s snapshot and C’s approval and coordination boundaries before binding final handoff and build behavior. Consume unresolved decisions as a short actionable queue and keep completed cards collapsed. Route handoff to the relevant local row or drawer and preserve the preview, mappings, saved answers and scroll/focus intent. Include the selected profile in coordination query identity so a profile change refreshes the sidebar datum values. Verify handoff with 0/1/5 questions, regardless of terminal path, and test keyboard and mixed-direction identifiers. Run ProjectImportSidebar, CadCoordinationUi and PreflightExceptions checks plus Gate 1 and rendered validation.

**Completion** — Mark independently: `[ ] Figma gate satisfied` · `[ ] main action remains visible and warning details stay accessible` · `[ ] local flow and grouped handoff work with or without AI` · `[ ] Arabic, progress and keyboard checks pass` · `[ ] targeted tests, Gate 1 and rendered proof posted`.

**Copy/paste prompt**

> GPT-6 Luna xhigh/max. Implement Phase D only. Keep the Advanced next action visible, group warnings and present unresolved handoff work with completed history collapsed. Verify both with the audit DXF. Follow the approved design and stop before visual code if the node is missing. Stop before final handoff or approval wiring until B and C publish their commits. Send locale keys to E and report each completion check.

## Phase E — Simplified chat, shared actions, accessibility and account UX

**Findings** — UI-03/04/05/06/07 in guided and shared mode/account UX. Consume B’s decision/evidence states and A’s typed admission data. Own the EN/AR translations requested by D.

**Owns** — `features/guided-conversion/components/` except `AdvancedClarifications.tsx`, the guided hooks/store/tests, `features/account/` frontend, `src/shared/i18n/locales/{en,ar}.json`, and `App.tsx` or shell mode wiring only where needed for shared transition. B owns generated DTOs, transport wrapper and host sequencing.

- [ ] Complete the approved UI design checks. Write renderer regressions for an answer that continues with no extra Send, waiting for a real dependent event, question five resolving or opening Advanced, progress/error after pane remount, stale snapshot/selection, and view reopening after accepted build. Check disconnected local Validate does provide actionable errors, and upstream auth outage does not become a generic Sign in prompt.
- [ ] Add `QuestionsOnlyShowsRecoveryInsteadOfReviewConversion` to the Simplified tests. A questions-only/no-op result with no valid review plan shows a specific blocker and an action in Simplified. For a valid current plan, show what will actually be built and what will be left out, then offer explicit approval. Assert **Building** requires a host-accepted job and **Model saved** requires a saved RVT result from that job. Reuse the approved design and existing controls.
- [ ] Drive the draft, one active question, collapsed answer history, result, retry/handoff and explicit approval controls from the host snapshot. Add `BatchShowsOneQuestionAndAdvancesOnSubmit`: a four-question batch has one visible active question; each accepted answer advances in place; after the last answer the next status appears without another Send. Add keyboard focus, failure-with-selection-preserved, and out-of-order progress checks. Apply the same interaction to streaming and use message language and isolated CAD/Revit identifiers. Make both mode-switch controls share the correct state transition.
- [ ] Display estimate, allowance and remaining next action before confirming dispatch, with authenticated/signed-out, disconnected, over-cap, rate-limit and expired states. Display the Phase C explicit approval step and accepted build state. Separate the eligible outbound fields from local approval action in the UI. Test EN/AR chat with dark/light, keyboard only, mocked loss/recovery tests and real managed check. Run guided and i18n tests, Gate 1 and rendered validation.

**Completion** — Mark independently: `[ ] approved visuals and current action visible` · `[ ] answer, continuation, handoff and recovery work from host state` · `[ ] estimate and approval controls are independently actionable` · `[ ] keyboard, bilingual and theme tests pass` · `[ ] targeted tests, Gate 1 and rendered evidence posted`.

**Copy/paste prompt**

> GPT-6 Luna xhigh/max. Implement Phase E only on the B contract and approved Simplified nodes. Replace the second Send with host-driven continuation. A questions-only or empty run shows recovery when it produces no validated conversion plan. Show plan details before explicit approval, then report build and saved RVT from actual host results. Own guided UI, account UI and locales. Wait for B’s review-plan contract and C’s approval/build outcomes before wiring the approval action. Report each criterion separately.

## Phase F — Integrated release verification

**Owner and files** — One Luna verification chat. Integrated branch and verification notes. Behavioral code fixes return to their phase owners.

- [ ] Wait for A–E and review the evidence. Cherry-pick in a dependency-safe order (C and A before B’s integration commit, B’s contract before D/E integration commits). Confirm no hand edits to `generated.ts`, preserve the prior work and review merge diff by owned paths.
- [ ] On one PC session with a temporary DXF/RVT, run normal local caps and a real managed account through allowed, denied and interrupted cases. Confirm permission/estimate, first question, verification, exact five-question behavior, no surprise paid calls, no accidental mutation, one authorized build and reopened QA. Check personal-provider behavior with an authorized test profile, plus Advanced from an unconfigured/disconnected AI start. Verify build, partial/overwrite, stale revision, timeout, duplicate submit/replay, refresh/reconnect, Cancel, and fail/resume outcomes. Use controlled failures for repeatability and a live scripted or interactive check for each reachable main path.
- [ ] Treat the questions-only result as a release gate. Replay questions followed by a valid empty response on an unmapped fixture and show that the desktop identifies missing work without offering **Review conversion** or reporting a saved model. Then run a buildable fixture through review evidence, explicit approval, one host-accepted job, a real saved RVT and reopened QA. Capture the snapshot and IPC evidence for each visible transition.
- [ ] Use a four-question case to check one visible card at a time, no scroll to find the next card or Send, and one accepted submit per answer. Record the transition after the last answer and confirm there was no additional user action required to resume tools or show recovery. Verify keyboard focus and expand the compact answer history once to confirm all four answers were retained.
- [ ] Compare EN/AR light/dark, keyboard focus/order and accessible progress at the audit window and one smaller/dpi-scaled size. Record sidebar heights and check the primary action at top before and after five questions. Capture redacted per-round correlation and the real Revit/QA output. Run the combined Gate 1. If the sprint is eligible to close, run Gate 2 before any sprint action.
- [ ] Mark each finding closed once proven against its telemetry or acceptance assertion. Record untested conditions separately, including the exact missing credential or environment. Report the integrated SHA, commands, aggregate tests and live evidence.

**Completion** — Mark independently: `[ ] A–E merged with clean ownership` · `[ ] managed, personal and Advanced local paths evidenced` · `[ ] boundary and failure release checks evidenced` · `[ ] UI matrix and gates pass` · `[ ] every audit ID has verified closure or an explicit release blocker`.

**Copy/paste prompt**

> GPT-6 Luna xhigh/max. Run Phase F only. Wait for Phases A–E and use the coordinated integration branch. Verify the full desktop-to-Revit and real provider paths, then exercise the failure and RTL/dark cases in the plan. Return code regressions to their owning phase. Mark the five criteria and each audit ID separately with evidence and the final integrated SHA.

## Final completion record

Each phase chat reports its completion criteria one per line, with `[x]` and evidence for each verified result or `[ ]` and the exact dependency or failing check. Only the coordinator marks this overall record. Start with every implementation phase open.

- [ ] Phase 0 — Shared baseline and contracts published.
- [ ] Phase A — Managed admission, settlement and provider evidence accepted.
- [ ] Phase B — Guided session, IPC and tool-loop evidence accepted.
- [ ] Phase C — Local approval, build authority, datum parity and reopened QA evidence accepted.
- [ ] Phase D — Advanced sidebar, warnings and local recovery evidence accepted.
- [ ] Phase E — Simplified chat, handoff, account and bilingual UX evidence accepted.
- [ ] Phase F — Integrated build and release evidence accepted, with an outcome recorded for every audit ID.
