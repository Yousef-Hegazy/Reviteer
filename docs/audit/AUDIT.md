# Reviteer audit — December 2026

201 problems found across the desktop UI, AI pipeline, Revit bridge, conversion engine, gateway, installer and toolchain.
Critical **18** · High **57** · Medium **87** · Low **39**.

## Why the AI "does not work"

1. **The guided review marks itself out of date the moment it starts (AI-01).** The screen compares two different counters that never match, so you always see "Conversion inputs changed. Restart the guided review." and the AI is never asked anything.
2. **When it does get asked, the answer is cut off (AI-03).** Managed AI replies are limited to 1,024 tokens, too short for a batch of questions, so the reply is rejected as "invalid conversion questions".
3. **Drawings with many warnings crash the request before sending (AI-02).** More than 32 pieces of evidence makes the app throw.
4. **The admin account can never chat (AI-05),** and Managed mode offers a model the server refuses (AI-06).
5. **Even when questions worked, nothing happened afterwards (FLOW-01/02/04/06).** Your answers were recorded but never applied, the AI was only allowed to read (never propose a plan), it was never called again after the questions, and the leftover warnings dropped you into a recovery state the screen cannot show, so "Continue in Advanced" was the only way out. WP32–WP34 make answers change the conversion, add an AI plan/summary phase, and keep you in Guided with real next actions.

Fix order: WP01 → WP02/WP03 → WP04/WP05 → WP07. After WP01–WP05 the guided review reaches real questions; after WP32–WP34 it carries through to an approved build without leaving Guided.

## How the fixes are organised

- Every problem below is its own GitHub issue (label `audit:2026-12`, milestone *Sprint 7: Production Hardening & UX Overhaul*).
- Problems touching the same files are grouped into a **work package** (WP) with one fix prompt in `docs/audit/prompts/WPxx.md`. The orchestrator skill (`/reviteer-fix-orchestrator`) runs at most 2 packages in parallel and closes each issue individually.
- Each package runs on **Haiku 5.5** (mechanical) or **Sonnet 5.5** (new logic, concurrency, UI design work).
- Wave 3 UI packages wait for the redesign (**DESIGN-01**): Stitch → your approval → Figma → links in `DESIGN.md`. Prompts: `docs/audit/design/stitch-prompts.md`.

## Run the fixes

1. Design first (wave 3 only): follow `docs/audit/design/stitch-prompts.md`, then close DESIGN-01.
2. Open Claude Code in the repo root, switch to Sonnet (`/model sonnet`), and type `/reviteer-fix-orchestrator`. Headless: `claude -p "/reviteer-fix-orchestrator" --model sonnet`.
3. It runs waves 1–2 right away (no design needed), 2 packages at a time in isolated worktrees, verifies, merges and closes issues one by one. Stop any time; re-running resumes from GitHub state.
4. Check progress: `node scripts/audit/next-ready.mjs --status`.

## Work packages

| WP | Wave | Model | Items | Title | Depends on |
| --- | --- | --- | --- | --- | --- |
| WP01 | 1 | sonnet | 3 | Fix guided review always reporting "Conversion inputs changed" | — |
| WP02 | 1 | sonnet | 4 | Fit the AI question request inside evidence, token and body limits | — |
| WP03 | 1 | sonnet | 6 | Make AI question parsing tolerant instead of all-or-nothing | — |
| WP04 | 1 | sonnet | 5 | Let the AI orchestrator recover from one bad turn or tool error | WP02, WP03 |
| WP05 | 1 | sonnet | 6 | Align the desktop and managed gateway contract (admin, models, URL, errors) | WP02 |
| WP06 | 1 | haiku | 3 | Make the account session match the server and survive crashes | WP05 |
| WP07 | 1 | sonnet | 7 | Surface guided-review errors and recovery instead of silent dead ends | WP01, WP04 |
| WP08 | 1 | sonnet | 4 | Release AI budget reservations correctly and never wedge a job | WP07 |
| WP09 | 1 | sonnet | 7 | Harden the managed AI gateway (rate limits, pooling, validation, deploy config) | WP05, WP06, WP08 |
| WP10 | 1 | haiku | 6 | Green the toolchain: vulnerable deps, flaky UI tests, analyzer warnings | — |
| WP32 | 1 | sonnet | 6 | Apply guided answers to the conversion and finish the flow in Simplified | WP07, WP08 |
| WP33 | 1 | sonnet | 4 | Give the AI a plan phase: proposals, post-answer summary, build status | WP32, WP04 |
| WP34 | 1 | sonnet | 2 | Guided recovery: real next actions instead of "Continue in Advanced" | WP32 |
| WP11 | 2 | sonnet | 6 | Harden the Revit named-pipe server and add bridge logging | — |
| WP12 | 2 | sonnet | 5 | Fix long Revit builds: heartbeat, timeouts, duplicate builds, cancel | WP11 |
| WP13 | 2 | sonnet | 5 | Make Revit transactions and documentation passes safe and complete | WP12 |
| WP14 | 2 | sonnet | 8 | Desktop host crash safety, IPC worker resilience, clean shutdown | — |
| WP15 | 2 | sonnet | 10 | Desktop security hardening (CSP, path guard, SSRF, add-in registration) | WP14, WP05, WP12 |
| WP16 | 2 | sonnet | 4 | Make the DWG fallback chain trigger reliably and clean up after itself | — |
| WP17 | 2 | sonnet | 3 | Stop silent _reviteer_N output renames and keep overrides per drawing | WP12, WP15 |
| WP18 | 2 | sonnet | 1 | Use the project datum (0) for Level 1 instead of the street offset | — |
| WP19 | 2 | sonnet | 6 | Speed up conversion stages and make outputs culture-invariant | WP18, WP13, WP17 |
| WP20 | 2 | sonnet | 5 | Remove O(n^2) hot spots from the geometry engine | — |
| WP21 | 2 | sonnet | 2 | Parallel multi-file ingestion and streaming PDF extraction | WP16 |
| WP22 | 2 | sonnet | 3 | Production installer: runtime check, signing hook, upgrade safety | — |
| WP23 | 2 | sonnet | 9 | Keep the 2D/3D viewport at 60 fps on large drawings | — |
| WP00 | 0 | manual | 1 | Redesign via Stitch -> Figma (developer step) | — |
| WP24 | 3 | sonnet | 5 | New app shell: calm header, status popover, mode switch, responsive panes | WP00, WP10 |
| WP25 | 3 | sonnet | 9 | Guided mode becomes a real chat: transcript, composer, empty state, Model tab | WP00, WP24, WP07, WP23, WP33, WP34 |
| WP26 | 3 | sonnet | 4 | Clarification questions as one-click chat cards with clear reasons | WP25 |
| WP27 | 3 | haiku | 7 | Advanced mode quick fixes: disabled reasons, fake layers, friendly errors, drop | WP17, WP23 |
| WP28 | 3 | sonnet | 4 | Advanced mode layout: warnings summary, viewport chrome, coordination card | WP00, WP27, WP25, WP19 |
| WP29 | 4 | haiku | 6 | Finish Arabic/RTL, readable text sizes, dead keys, account form | WP26, WP28 |
| WP30 | 4 | sonnet | 3 | Split oversized files and remove store side effects | WP29 |
| WP31 | 4 | haiku | 1 | Test coverage and accessibility (axe) smoke tests, EN + AR | WP30 |
| WP35 | 5 | sonnet | 3 | Stop the "inputs changed" loop after answers are applied | — |
| WP36 | 5 | sonnet | 8 | Real answer options with targets, free-text answers, applied choices | WP35 |
| WP37 | 5 | sonnet | 6 | Recognise layers by content and give the AI raw layer facts | WP36 |
| WP38 | 5 | sonnet | 4 | Sign-in back in the account menu and no first-try timeout | — |
| WP39 | 5 | sonnet | 6 | Simplified never sends you to Advanced; no rejected answers | — |
| WP40 | 5 | sonnet | 4 | AI can analyse the whole drawing through MCP tools | WP39 |

## All problems, in plain terms

### WP01 — Fix guided review always reporting "Conversion inputs changed"

| ID | Severity | Problem | What the fix does | Issue |
| --- | --- | --- | --- | --- |
| AI-01 | critical | **Guided review compares two unrelated revision counters, so every review is instantly "stale".** Pressing Send always ends in "Conversion inputs changed. Restart the guided review." The screen compares the app's own validation counter with the host's preview counter, which never match. This is the main reason the AI "doesn't work". | Use the store's hostPreviewRevision as the guided `revision` (prepare() returns it); compare intent.revision and snapshot.previewRevision only against host values. Regression from commit 08be3f6. | #88 |
| AI-34 | medium | **Tests hide the revision bug because both counters are always 4.** Every test uses the same number for both counters, so the bug above could never fail a test. | Add a GuidedConversionPanel-level test where validationRevision != host previewRevision and assert the review is current and runnable. | #89 |
| FE-02 | critical | **Adding or removing drawings does not reset the guided session, leaving locked controls.** If you change the drawings after starting a review, the AI choices stay locked and the only way out is a confusing restart button. | Subscribe guided session to import/host revision changes: auto-reset intent and unlock provider/model; offer inline "Re-check drawing". | #90 |

### WP02 — Fit the AI question request inside evidence, token and body limits

| ID | Severity | Problem | What the fix does | Issue |
| --- | --- | --- | --- | --- |
| AI-02 | critical | **AI request crashes before sending when the drawing has many warnings (evidence > 32 items).** Drawings with lots of warnings (like the 72-warning example) produce too much "evidence", and the app gives up before even asking the AI. | Cap combined evidence at 32 before building the context: prioritise profile-map, then preflight by severity, add a truncation marker item. | #91 |
| AI-03 | critical | **Managed AI answers are cut off at 1,024 tokens, breaking 5-question batches.** The AI is only allowed a very short answer, so its list of questions gets chopped mid-sentence and is rejected as "invalid conversion questions" (worse in Arabic). | Raise MaximumManagedOutputTokens to 4096 (gateway allows 16384), re-price the reservation estimate, ask for at most 3 questions per turn; add an Arabic 5-question test. | #92 |
| AI-21 | medium | **Tool results pile up until the gateway rejects the request as too large (413).** Each AI tool step adds more text; after a few steps the request exceeds the server size limit and fails. | Truncate each tool result (~8 KB) and enforce a total payload budget below 131072 bytes before dispatch. | #93 |
| AI-33 | low | **Arabic questions use character limits, not token-aware limits.** Arabic text costs more tokens per character, so Arabic reviews hit limits sooner and cost more. | Lower rationale limits for AR, add AR fixture tests covering limits. | #94 |

### WP03 — Make AI question parsing tolerant instead of all-or-nothing

| ID | Severity | Problem | What the fix does | Issue |
| --- | --- | --- | --- | --- |
| AI-09 | high | **One small mistake in the AI answer throws away every question.** If the AI forgets one list or cites an unknown piece of evidence, the whole batch is rejected instead of keeping the good questions. | Default missing arrays to [], drop unknown evidence ids, skip only invalid questions, keep valid ones; trace what was dropped. | #95 |
| AI-10 | medium | **JSON extraction grabs first "{" to last "}" and breaks on trailing text.** If the AI adds anything after its answer, the app cannot read it. | Use Utf8JsonReader to read the first complete JSON value and ignore trailing content. | #96 |
| AI-12 | medium | **Streaming needs one compact JSON object per line; code fences or pretty JSON fail.** Normal formatting by the AI makes live streaming fail, and the real reason is lost. | Buffer per event, fall back to the tolerant extractor, keep the parse error detail in the trace. | #97 |
| AI-11 | medium | **An empty "no more questions" answer is treated as a failure.** When the AI correctly has nothing to ask, the app reports an error instead of moving on to the build plan. | Treat empty/zero-question responses as "no new questions" and continue to the local plan. | #98 |
| AI-28 | low | **Questions over the 5 limit are dropped silently.** Extra questions vanish without a trace, making behaviour hard to debug. | Keep the limit; record the overflow in the trace and tell the model how many questions remain. | #99 |
| AI-29 | low | **Some parse exceptions bypass the invalid-answer handler.** Certain malformed answers crash the review instead of being handled. | Also catch InvalidOperationException and KeyNotFoundException and map them to the validation path. | #100 |

### WP04 — Let the AI orchestrator recover from one bad turn or tool error

| ID | Severity | Problem | What the fix does | Issue |
| --- | --- | --- | --- | --- |
| AI-08 | high | **A single malformed AI answer ends the whole review with no retry.** AI models occasionally slip; the app gives up on the first slip instead of asking again. | Auto-retry once with a repair prompt (within the 16-dispatch cap); mark validation/malformed/incomplete as retryable once. | #101 |
| AI-18 | medium | **JSON response mode is sent together with tools, which DeepSeek handles poorly.** The request asks the AI to both call tools and reply in strict JSON at once, which often yields empty answers. | Use response_format json only on the final no-tool turn (tool_choice none), never together with tools. | #102 |
| AI-19 | medium | **Reasoner model tool loop drops reasoning_content.** Choosing the "reasoner" model breaks multi-step tool use. | Disable reasoner for guided questions (or implement reasoning_content passthrough and max-token headroom). | #103 |
| AI-20 | medium | **Any tool error aborts the whole AI run.** If one lookup tool fails, the AI is not given a chance to work around it. | Return the error as a tool message and allow one self-correction round. | #104 |
| AI-22 | medium | **Running out of AI steps is shown as "monthly reviews used up".** Users are told their plan is exhausted when really one review just took too many steps. | Add a distinct AttemptLimitReached code with its own localized message. | #105 |

### WP05 — Align the desktop and managed gateway contract (admin, models, URL, errors)

| ID | Severity | Problem | What the fix does | Issue |
| --- | --- | --- | --- | --- |
| AI-05 | high | **Admin account chat always fails: desktop rejects the gateway's "bypassed" settlement.** The admin account (kept on purpose) can never get AI answers because the desktop treats its free-of-charge receipt as an error. | Accept settlement "bypassed" for admin/bypass accounts (or gateway returns settled with microUsd 0). Do NOT remove the admin account. | #106 |
| AI-06 | high | **Managed mode offers models the gateway refuses.** Picking "DeepSeek Reasoner" under Managed always fails with an invalid request. | Expose only the gateway-configured model for Managed (read it from status/quote) or map server-side. | #107 |
| AI-13 | high | **Release builds have no default gateway URL, so managed AI is unconfigured.** A packaged app cannot reach the managed AI at all unless the user sets environment variables. | Ship a default https gateway URL via build-time config (Directory.Build.props/appsettings); clear setup error when missing. | #108 |
| HS-13 | low | **Gateway URL can be redirected by environment variables in Release (token leak).** Anyone who can set an environment variable could send the user's login token to another server. | Pin the gateway host allowlist in Release; honour env overrides only in DEBUG. | #109 |
| AI-16 | medium | **All gateway errors show as "service unreachable".** A missing key, disabled provider or bad request all look like a network outage, so nobody knows what to fix. | Map gateway reason codes (provider_disabled, provider_key_missing, invalid_chat_request, 401, 429) to distinct codes and messages. | #110 |
| AI-27 | medium | **Budget calls time out after 8 s on a cold database, reported as unreachable.** The first AI request of the day often fails just because the database is waking up. | Raise the budget timeout to ~15 s and merge quote+claim into one round trip (gateway side in WP09). | #111 |

### WP06 — Make the account session match the server and survive crashes

| ID | Severity | Problem | What the fix does | Issue |
| --- | --- | --- | --- | --- |
| AI-14 | medium | **App thinks you are signed in for 7 days; the server session ends after 1 hour.** After an hour the app still shows you signed in, but every AI request fails. | Store the server-provided expiry, re-verify on status, on 401 clear the session and prompt sign-in (or enable refresh). | #112 |
| AI-30 | low | **Session file written non-atomically; a crash corrupts it.** If the app crashes while saving, you are silently signed out. | Write to a temp file then File.Move(overwrite: true), like DesktopSettingsStore. | #113 |
| AI-31 | low | **Sign-out does not revoke the server session.** Signing out only forgets the token locally; it stays valid on the server. | Call /api/auth/sign-out before clearing the local session (best effort, bounded timeout). | #114 |

### WP07 — Surface guided-review errors and recovery instead of silent dead ends

| ID | Severity | Problem | What the fix does | Issue |
| --- | --- | --- | --- | --- |
| AI-04 | high | **The app never shows the host's "SimplifiedRecovery" state, so the panel goes blank.** When the host knows exactly what is wrong (e.g. an unmapped layer), the screen just shows nothing. | Treat SimplifiedRecovery as needsRecovery and render a recovery card per blocker kind with its action. | #115 |
| AI-07 | high | **A failed "prepare" step (Revit, scope, provider) is silent.** Pressing Send sometimes does nothing at all, with no message. | When response.current is false, surface snapshot.reason/errorCode as a localized prepare error with an action. | #116 |
| AI-17 | medium | **Host error details never reach the screen.** Every failure falls back to a generic "needs Advanced" message. | Add a bounded, redacted errorDetail to the snapshot contract (regen contracts) and show it behind "Details". | #117 |
| AI-24 | low | **Managed Send needs a second "Run review" click.** Users must click twice to start, and many stop after the first. | Auto-run after an admitted quote when consent is already granted. | #118 |
| AI-25 | medium | **Follow-up questions check dependencies against the wrong ids.** Questions that depend on earlier answers may never become available. | Build completedIds from record.decisionId (host uses decision ids). | #119 |
| AI-35 | medium | **No tests cover the recovery state.** The blank-panel bug could return unnoticed. | Add render/interaction tests per SimplifiedRecovery blocker kind. | #120 |
| AI-36 | medium | **No C# tests for evidence overflow, 1024 cap, trailing text, admin bypass.** The AI failure modes found in this audit have no regression tests. | Add xunit cases for evidence>32, 5 EN/AR questions under the cap, trailing-text extraction, "bypassed" settlement, Release default gateway. | #121 |

### WP08 — Release AI budget reservations correctly and never wedge a job

| ID | Severity | Problem | What the fix does | Issue |
| --- | --- | --- | --- | --- |
| AI-23 | medium | **Failed reviews keep their budget reservation for 30 minutes.** A failed attempt still eats into your monthly allowance for a while. | Close the reservation on terminal failure, or reserve lazily at Run instead of Prepare. | #122 |
| AI-26 | low | **Retrying after cancel hits a job_conflict error.** After cancelling, trying again fails. | Create a new intent/job id on retry after the budget was closed. | #123 |
| GW-04 | medium | **A crash between claim and settle blocks a job forever.** If the server crashes mid-request, that conversion can never be retried. | Expire stale unsettled claims (settle at ceiling) and settle in waitUntil/finally. | #124 |
| GW-03 | medium | **One global database lock serializes every user, even status reads.** With several users, everyone waits in one queue. | Skip the lock for read-only status; per-account locks plus an atomic global-cap counter row. | #125 |

### WP09 — Harden the managed AI gateway (rate limits, pooling, validation, deploy config)

| ID | Severity | Problem | What the fix does | Issue |
| --- | --- | --- | --- | --- |
| GW-01 | high | **No rate limiting; unauthenticated calls open database connections.** Anyone can flood the server and run up database cost. | Cloudflare rate-limit binding per IP; cheap bearer check before DB; Hyperdrive pooling. | #126 |
| GW-02 | medium | **Sign-in/sign-up have no effective rate limit on Workers.** Password guessing is not slowed down. | Configure better-auth rateLimit with KV/DB secondary storage and strict /sign-in limits. | #127 |
| GW-05 | medium | **OCR base64 decoding can exceed Worker CPU limits.** Large scanned pages can crash the OCR endpoint. | Validate size first, decode with Uint8Array.fromBase64, run after auth. | #128 |
| GW-06 | low | **Chat messages forwarded without role/size validation.** Malformed requests reach the paid AI provider. | Validate roles, content types and tool schema size before forwarding. | #129 |
| GW-07 | low | **Two database connections per request.** Every request is slower and costlier than needed. | One Hyperdrive-backed connection shared by auth and ledger. | #130 |
| GW-08 | low | **Device hash is client-asserted and spoofable.** Device limits can be bypassed by copying a hash. | Server-issued device enrollment secret stored with DPAPI, sent as a signed header. | #131 |
| AI-15 | medium | **wrangler.jsonc lacks nodejs_compat and Hyperdrive binding.** The gateway may not deploy or run correctly in production. | Enable nodejs_compat, declare Hyperdrive binding, document secrets, verify `wrangler deploy --dry-run`. | #132 |

### WP10 — Green the toolchain: vulnerable deps, flaky UI tests, analyzer warnings

| ID | Severity | Problem | What the fix does | Issue |
| --- | --- | --- | --- | --- |
| TOOL-01 | critical | **cross-spawn command-injection vulnerabilities in UI dependencies.** A build tool dependency has known critical security holes on Windows. | Upgrade/override cross-spawn to >=7.1.1 (pnpm.overrides) and re-run pnpm audit --prod to 0 critical/high. | #133 |
| TOOL-02 | medium | **i18next < 26.3.4 denial-of-service advisory.** The translation library has a known bug that can be abused to crash the UI. | Upgrade i18next and react-i18next to patched versions; run i18n tests. | #134 |
| TOOL-03 | high | **4 UI tests time out (import sidebar, coordination, Arabic reload).** The test suite is red, so real regressions cannot be trusted to show up. | Find why each hangs (unresolved bridge mock/fake timers/lazy i18n), fix the root cause; do not just raise timeouts. | #135 |
| TOOL-04 | medium | **Gateway policy tests cannot run without a private .dev.vars file.** Gateway tests never run on a fresh machine or CI. | Add .dev.vars.example with dummy values and make test:policy fall back to it. | #136 |
| TOOL-05 | low | **17 analyzer warnings in the .NET build.** Warnings hide new real problems. | Fix CA1859 in product code; suppress CA1707 for test projects via .editorconfig. | #137 |
| TOOL-06 | low | **Uncommitted Vite devDependency change in the working tree.** package.json and the lockfile have an uncommitted change, so builds differ between machines. | Verify vite is required as a direct devDependency, keep it, regenerate lock, commit. | #138 |

### WP32 — Apply guided answers to the conversion and finish the flow in Simplified

| ID | Severity | Problem | What the fix does | Issue |
| --- | --- | --- | --- | --- |
| FLOW-01 | critical | **Your answers to the AI are never applied to the conversion.** You answer "use wall type X" or "exclude this layer", but nothing changes in the conversion, so the same problems remain and the flow dead-ends. | After a ChangeMapping/Exclude answer, build a validated mapping proposal, apply it via LocalBuildAuthorityService.ApplyReviewedMappingsAsync (user already confirmed by answering), then revalidate the preview. | #245 |
| FLOW-02 | critical | **The post-answer check can never pass because answers do not change the warnings it counts.** After the last question the app re-counts the same unresolved warnings and always falls into recovery. | Count a decision resolved only when its override is applied; recompute the preview after apply; then publish ReadyForApproval when clean. | #246 |
| FLOW-07 | high | **Choosing "decide later" forces you into Advanced automatically.** A "defer" answer throws you out of the guided flow without asking, which the spec forbids. | Treat defer as a parked decision inside Simplified (excluded or defaulted with a visible note); Advanced only on explicit user click. | #247 |
| FLOW-08 | high | **The app never asks the host to re-check after changes ("revalidate" never sent).** Even fixes made elsewhere are never picked up by the guided review. | Send the revalidate op after preview/override changes so LocalReviewRequired items resolve and the plan recomputes. | #248 |
| FLOW-11 | medium | **"Verify" answers stay pending unless you type a note.** Picking "I will verify" leaves the decision stuck forever if you do not write anything. | Allow resolution via a local recheck; optional note field plus a Recheck action. | #249 |
| FLOW-12 | medium | **Only drawing-warning evidence can be reconciled; standards-mapping evidence stays stuck.** Questions about firm standards mappings can never be marked resolved. | Reconcile profile-map-* evidence once the matching override is applied. | #250 |

### WP33 — Give the AI a plan phase: proposals, post-answer summary, build status

| ID | Severity | Problem | What the fix does | Issue |
| --- | --- | --- | --- | --- |
| FLOW-04 | high | **The AI is only allowed to read, never to propose a plan or help build.** The AI asks questions and then has no way to do anything with the answers, so it "breaks down". | Add a host-mediated plan phase: model proposes mappings via mapping.propose; host binds them to the intent and shows an approval card. Build/apply stay host-executed after user approval (keep the no-direct-build safety rule). | #251 |
| FLOW-05 | high | **The AI's mapping proposals are thrown away.** Even when the AI proposes good mappings, they never reach you or the conversion. | Capture valid proposals from tool traces into the Intent and surface them as the approvable mapping plan. | #252 |
| FLOW-06 | high | **After the last question the AI is never called again.** There is no summary of what will be built or why, just a silent switch to local checks. | Add a post-answer AI turn (no new questions allowed) that explains the plan, assumptions and any blockers in the chat language. | #253 |
| FLOW-10 | medium | **The AI cannot see build progress or QA results.** After building, the AI cannot report what was built or what was skipped. | Expose read-only build.status and QA summary tools in a post-build phase. | #254 |

### WP34 — Guided recovery: real next actions instead of "Continue in Advanced"

| ID | Severity | Problem | What the fix does | Issue |
| --- | --- | --- | --- | --- |
| FLOW-14 | low | **Partial export consent is not reachable from the guided flow.** When only part of the drawing can be built, Guided cannot offer "build what is ready". | Show a partial-export approval card in Simplified recovery that calls consent, then the review/build. | #255 |
| FLOW-15 | high | **"Continue in Advanced" is the only button in every dead end.** Every problem ends with being sent to the expert screen. | Primary action comes from nextAction (ResolveLocalBlocker, ReviewPartialExport, Recheck, Build); Advanced stays a secondary link. | #256 |

### WP11 — Harden the Revit named-pipe server and add bridge logging

| ID | Severity | Problem | What the fix does | Issue |
| --- | --- | --- | --- | --- |
| CORE-15 | high | **Revit pipe server stops forever after one connection error.** One hiccup and Reviteer can no longer talk to Revit until Revit is restarted. | Catch per accept iteration, log, back off, continue; exit only on cancellation. | #139 |
| HS-02 | low | **Pipe connections have no idle timeout.** Stuck connections can use up all slots. | Per-read idle timeout (60 s) via linked CancellationTokenSource; drop the connection. | #140 |
| HS-04 | low | **Bridge accepts network (UNC) paths for .rvt/.rte.** Revit could be told to read or write files on a network share. | Reject \\ paths and reparse points, mirroring TrustedPathGuard. | #141 |
| HS-05 | low | **Bridge returns raw exception text (may include paths).** Internal file paths and details can leak into the UI. | Return stable error codes; log details locally only. | #142 |
| HS-28 | medium | **Revit bridge has no log output; startup failures are swallowed.** When the add-in fails inside Revit, nobody can tell why. | Add a file logger at %LOCALAPPDATA%\Reviteer\logs, log startup exceptions, show a TaskDialog. | #143 |
| HS-29 | low | **Bridge startup/shutdown block the Revit UI thread.** Revit can freeze for up to 10 seconds at start or close. | Start the accept loop without blocking; dispose with a short bounded timeout. | #144 |

### WP12 — Fix long Revit builds: heartbeat, timeouts, duplicate builds, cancel

| ID | Severity | Problem | What the fix does | Issue |
| --- | --- | --- | --- | --- |
| CORE-12 | high | **Watchdog thinks Revit hung during long builds (heartbeat queued behind build).** Builds over 2 minutes get falsely reported as a Revit hang. | Answer heartbeat on the pipe thread with a build-in-progress flag; suppress HeartbeatTimedOut while progress advances. | #145 |
| CORE-13 | high | **Bridge times out at 2 min but desktop waits 5; the build keeps running anyway.** Large models fail with a timeout while Revit is actually still building. | Per-command timeouts (buildModel >= desktop), outcome-unknown status, progress polling instead of absolute timeout. | #146 |
| CORE-14 | high | **Same job can be built twice concurrently after a timeout.** A retry can start a second build into the same file while the first is still running. | Keep the ledger entry until the dispatcher item completes; reject re-entry with in-progress status. | #147 |
| CORE-16 | medium | **Status checks wait behind a running build (single pipe lock).** During a build, "Is Revit connected?" can take minutes to answer. | Separate control/status connection from the build connection. | #148 |
| CORE-17 | medium | **Cancel does nothing once Revit started building.** Clicking Cancel during a build has no effect and no feedback. | Add a pipe cancel command honoured between passes; show a "Cancelling" state. | #149 |

### WP13 — Make Revit transactions and documentation passes safe and complete

| ID | Severity | Problem | What the fix does | Issue |
| --- | --- | --- | --- | --- |
| CORE-18 | medium | **Stairs pass skips failure handling.** Revit warning dialogs can pop up and stall the build when creating stairs. | Apply RevitFailuresPreprocessor to the stair Transaction and StairsEditScope commit. | #150 |
| CORE-19 | medium | **A documentation error fails an otherwise successful build.** If one sheet or schedule fails, the whole model is lost instead of saved with a warning. | Set failure options; wrap views/sheets/schedules in try/catch downgrading to warnings so the RVT still saves. | #151 |
| CORE-20 | medium | **Regenerate per room and plan lookup per text note slow builds.** Big models build much slower than needed. | Cache plan per level per pass; batch rooms then one Regenerate. | #152 |
| CORE-21 | medium | **Floor plans matched to levels by name; renamed levels skipped.** Some floors silently get no floor plan view. | Map via created element ids instead of names. | #153 |
| CORE-22 | medium | **Beams, ramps and ceilings are silently never built.** Elements detected in the drawing quietly disappear from the Revit model. | Emit a skipped-items warning (counted in the QA report) when these lists are non-empty. | #154 |

### WP14 — Desktop host crash safety, IPC worker resilience, clean shutdown

| ID | Severity | Problem | What the fix does | Issue |
| --- | --- | --- | --- | --- |
| HS-23 | medium | **No global crash handler or crash log in the desktop app.** If the app crashes, there is no log and no recovery message. | Register UnhandledException/UnobservedTaskException; redacted file log under LocalAppData; recovery dialog. | #155 |
| HS-24 | medium | **Watchdog loop can die silently and never recovers anything.** Revit hang detection can stop working without anyone noticing. | Catch/log all loop exceptions, restart with backoff, act on HeartbeatTimedOut/ProcessExited. | #156 |
| HS-25 | medium | **One failed IPC response stalls all later actions.** After one error, buttons in the app may stop doing anything. | Guard send/serialize in try/catch; keep the worker loop alive; log. | #157 |
| HS-26 | low | **Shutdown does not wait for or cancel running jobs.** Closing during a conversion can leave half-written files. | Cancel active jobs, await dispatch with timeout, then dispose. | #158 |
| HS-30 | low | **MCP server crashes on unexpected JSON and has no line limit.** A malformed AI tool message can kill the tool server. | Use JsonValueKind checks, catch per line, cap line length. | #159 |
| HS-20 | low | **Raw exception messages sent to the UI.** Paths and URLs can leak into on-screen errors. | Map to error codes; pass messages through redaction. | #160 |
| HS-15 | medium | **ODA/winget install can hang in "running" forever.** The "Install converter" button can get stuck spinning. | Catch all exceptions in InstallAsync, set status failed in finally, log. | #161 |
| HS-18 | low | **Converter install runs without visible consent or captured output.** The app accepts a third-party license silently and failures cannot be diagnosed. | Require explicit user confirmation (show ODA license link) and log redacted exit code/output. | #162 |

### WP15 — Desktop security hardening (CSP, path guard, SSRF, add-in registration)

| ID | Severity | Problem | What the fix does | Issue |
| --- | --- | --- | --- | --- |
| HS-01 | medium | **CSP allows inline styles and lacks base-uri/form-action.** The app's web sandbox is looser than the spec (SEC-03) requires. | Drop style-src unsafe-inline where possible (hash/nonce), add base-uri none and form-action none. | #163 |
| HS-09 | low | **WebView browser permissions not explicitly denied.** Camera/mic style permission prompts are not locked down. | SetGrantBrowserPermissions(false); disable context menu in Release. | #164 |
| HS-10 | low | **Debug builds skip the origin check on web messages.** Dev builds accept messages from any page. | Keep the origin check in DEBUG, allowing only REVITEER_DEV_URL. | #165 |
| HS-06 | low | **Profile path guard accepts any .json, not .reviteer-profile.json.** The app may read JSON files it should not. | Require .reviteer-profile.json for Profile reads. | #166 |
| HS-07 | low | **Picking one file trusts its whole folder for the session.** The UI can address sibling files the user never chose. | Register the exact selected files (or expiring roots). | #167 |
| HS-08 | low | **OneDrive placeholder files are rejected as symlinks.** Drawings stored in OneDrive cannot be opened. | Allow cloud-file reparse tags; still reject symlinks/junctions. | #168 |
| HS-11 | low | **Dev add-in registration probes relative folders and reuses the installer AddInId.** A packaged app might load a stray dev add-in into Revit. | Restrict to installed bridge folders in Release; distinct AddInId for dev manifest. | #169 |
| HS-21 | low | **Private-network block can be bypassed with DNS names.** A personal-provider URL could be pointed at internal machines. | Resolve and block private ranges in SocketsHttpHandler.ConnectCallback; unmap IPv4-mapped IPv6. | #170 |
| HS-22 | low | **AI trace files have no retention limit.** Diagnostic files with drawing text pile up forever. | Age/count retention sweep at startup; indicate capture is on in Settings. | #171 |
| HS-27 | low | **Secret scanner misses DB URLs and Cloudflare/auth secrets.** Gateway credentials could be committed without the hygiene gate noticing. | Add postgres://user:pass@, CF API token, BETTER_AUTH_SECRET= patterns. | #172 |

### WP16 — Make the DWG fallback chain trigger reliably and clean up after itself

| ID | Severity | Problem | What the fix does | Issue |
| --- | --- | --- | --- | --- |
| CORE-24 | medium | **DWG fallback to ODA/AutoCAD only triggers on a few error types.** Many unreadable DWGs fail outright instead of going through the ODA converter you just installed. | Wrap reader.Read so all non-cancel exceptions become DwgParseException; trigger fallback on that type. | #173 |
| CORE-25 | medium | **Converter temp cleanup can throw; killed converters waited on forever.** A stuck converter or locked temp file can hang or break a conversion. | try/catch delete with retry; catch Win32Exception on Kill; bound post-kill wait to 5 s; sweep stale temp dirs at startup. | #174 |
| CORE-26 | medium | **Unsupported CAD entities (splines, ellipses, hatches) dropped silently.** Curved walls and some details vanish without any warning. | Count skipped types per layer as diagnostics; tessellate SPLINE/ELLIPSE. | #175 |
| HS-19 | low | **No size or entity cap before parsing CAD files.** A huge or corrupt file can exhaust memory. | Cap file size and entity/block counts with a clear error. | #176 |

### WP17 — Stop silent _reviteer_N output renames and keep overrides per drawing

| ID | Severity | Problem | What the fix does | Issue |
| --- | --- | --- | --- | --- |
| CORE-01 | high | **Output file is silently renamed _reviteer, _reviteer_2 ... every run.** Each run makes a new copy (Drawing-_reviteer_6.rvt) and users lose track of which model is current. | Remember last output per CAD set; on conflict ask Overwrite / Save as new / Change folder; show file name + folder clearly. | #177 |
| CORE-02 | high | **Saved overrides are keyed by output path and lost on rename.** Your layer and height corrections disappear the next time you convert. | Key project state by CAD set signature; migrate existing entries. | #178 |
| CORE-29 | low | **Check-then-save race on the output file.** Two runs could overwrite each other. | Rely on the bridge OUTPUT_FILE_EXISTS check or reserve with CreateNew. | #179 |

### WP18 — Use the project datum (0) for Level 1 instead of the street offset

| ID | Severity | Problem | What the fix does | Issue |
| --- | --- | --- | --- | --- |
| CORE-03 | high | **Level 1 elevation set to the street offset (300 mm) instead of 0.** The whole Revit model sits 30 cm higher than intended, shifting every level. | Use 0 (project datum) when there is no datum evidence; keep the above-street value for compliance/site checks only. | #180 |

### WP19 — Speed up conversion stages and make outputs culture-invariant

| ID | Severity | Problem | What the fix does | Issue |
| --- | --- | --- | --- | --- |
| CORE-04 | high | **Wall source lookup sorts all sources for every wall.** Large drawings convert far slower than the 8-second target. | Single-pass min scan or STRtree; use mappingsByLayer instead of mappings.First. | #181 |
| CORE-05 | high | **Override lookup scans every entity per column/slab.** Same as above: big drawings are slow. | Precompute overridden entities per category once; skip when Tier1 is empty. | #182 |
| CORE-06 | medium | **Category/remap recomputed many times per entity.** Wasted work on every conversion. | Build per-entity category/remap dictionaries once before the slice loop. | #183 |
| CORE-23 | medium | **Number formatting depends on Windows regional settings.** On an Arabic or European Windows setup, numbers in names and reports can be wrong (comma vs dot), breaking determinism. | Use InvariantCulture formatting/parsing everywhere; set DefaultThreadCurrentCulture invariant in host and add-in. | #184 |
| CORE-28 | low | **Fingerprints use reflection JSON instead of source-gen.** Slower serialization than the spec requires. | Named records registered in ReviteerJsonContext; hash stable canonical fields. | #185 |
| CORE-30 | medium | **Sections and roof plan dropped when Tier 2 options are set.** Turning on any documentation option loses the sections and roof plan. | Pass all DocumentGenerationOptions fields from Tier 2. | #186 |

### WP20 — Remove O(n^2) hot spots from the geometry engine

| ID | Severity | Problem | What the fix does | Issue |
| --- | --- | --- | --- | --- |
| CORE-07 | high | **Collinear wall merge is quadratic.** Large floor plates blow past the performance target. | Bucket by quantized direction and offset (or STRtree), merge within bucket sorted by t. | #187 |
| CORE-08 | medium | **Clipper polygon ops per wall-face pair in the hot loop.** Unneeded memory churn slows wall detection. | Compute 1D interval overlap arithmetically. | #188 |
| CORE-09 | medium | **Allocations and sorting inside wall-join Node().** Wall joins are slower than needed. | Track min of 4 endpoint pairs with locals; avoid Order() per call. | #189 |
| CORE-10 | medium | **Door/window grouping is quadratic.** Many openings make conversion slow. | Grid-hash by midpoint (cell = MaxOpeningWidth), test neighbours only. | #190 |
| CORE-11 | medium | **Room label matching tests every room for every label.** Room naming slows down on big plans. | STRtree over room envelopes; query by point. | #191 |

### WP21 — Parallel multi-file ingestion and streaming PDF extraction

| ID | Severity | Problem | What the fix does | Issue |
| --- | --- | --- | --- | --- |
| CORE-27 | medium | **Multiple drawings parsed one after another; shared XREFs reparsed.** Multi-file projects take much longer than necessary. | Bounded parallel ingestion; share the XREF cache across files. | #192 |
| CORE-31 | medium | **PDF importer loads every page image into memory at once.** Large standards PDFs can exhaust memory. | Stream pages via IAsyncEnumerable; bucket rows by rounded Bottom. | #193 |

### WP22 — Production installer: runtime check, signing hook, upgrade safety

| ID | Severity | Problem | What the fix does | Issue |
| --- | --- | --- | --- | --- |
| HS-31 | medium | **Installer never checks for the .NET 10 Desktop Runtime.** On a clean PC the app installs but will not start. | Detect the runtime in [Code] and prompt/download, or publish self-contained if under NFR-04 size. | #194 |
| HS-32 | medium | **Installer and binaries are not code-signed.** Windows SmartScreen and Revit show scary warnings; IT departments will block it. | Add an optional SignTool step driven by env vars (cert thumbprint), SignedUninstaller=yes. Certificate itself is an external input. | #195 |
| HS-33 | low | **Upgrade/uninstall does not close Revit or clean user data.** Upgrades fail when Revit has the add-in loaded. | CloseApplications, warn when Revit runs, offer to delete %LOCALAPPDATA%\Reviteer. | #196 |

### WP23 — Keep the 2D/3D viewport at 60 fps on large drawings

| ID | Severity | Problem | What the fix does | Issue |
| --- | --- | --- | --- | --- |
| CORE-32 | high | **Every mouse move raycasts the whole model.** Moving the mouse over large drawings makes the viewer stutter. | three-mesh-bvh or colour picking; binary search ranges; rAF-throttle hover. | #197 |
| FE-22 | high | **All batches re-render and read computed styles on every hover.** Hovering anything redraws everything. | Memoize tokens per theme; pass hover/selection only to the matching batch. | #198 |
| FE-23 | medium | **Pointer move writes to the store every event.** Coordinates display causes needless React work. | rAF-throttle; update coords DOM via ref. | #199 |
| FE-21 | high | **Zooming resets your pan/orbit.** Every zoom jumps the camera back, which is very frustrating. | Split zoom effect from fit/focus/mode effects. | #200 |
| CORE-33 | medium | **One mesh per highlighted problem.** Drawings with many warnings render slowly. | Merge flagged ranges into one overlay draw call. | #201 |
| CORE-34 | medium | **Geometry worker grows JS arrays then copies them.** Loading big drawings uses double memory and takes longer. | Two-pass count then fill preallocated typed arrays. | #202 |
| CORE-35 | medium | **Stale worker results leave the viewer stuck loading.** Changing inputs quickly can freeze the preview on a spinner. | On stale result re-run or return to idle. | #203 |
| FE-24 | high | **Every text label is a focusable DOM button, unbounded.** Drawings with lots of text become sluggish and keyboard users tab through thousands of labels. | Cull labels to viewport and cap; tabIndex -1; or draw text on canvas. | #204 |
| FE-25 | medium | **Large preview data copied from the main thread to the worker.** The UI can stall when a big drawing loads. | Parse in the worker; transfer ArrayBuffers. | #205 |

### WP00 — Redesign via Stitch -> Figma (developer step)

| ID | Severity | Problem | What the fix does | Issue |
| --- | --- | --- | --- | --- |
| DESIGN-01 | critical | **Redesign Guided (Simplified) mode, app shell and Advanced polish via Stitch -> Figma.** The screens need a proper design before agents rebuild them (repo rule: Stitch -> Figma -> code). | Developer runs the Stitch prompts, approves, exports to Figma, records node links in DESIGN.md, labels design:approved and closes this issue. | #206 |

### WP24 — New app shell: calm header, status popover, mode switch, responsive panes

| ID | Severity | Problem | What the fix does | Issue |
| --- | --- | --- | --- | --- |
| FE-12 | high | **Header is crowded with technical status badges.** "Host Ready", "Revit 2027 Not Open", EN/AR, theme, mode and account all compete for attention. | One status icon with a popover (app, Revit, converter); move language/theme into the account menu. | #207 |
| FE-13 | medium | **Revit badge says "not open" while still checking and cannot be clicked.** Users are told Revit is closed when the app just has not checked yet, and there is no way to fix it from there. | Loading state; click launches Revit via useLaunchRevitMutation. | #208 |
| FE-14 | medium | **Mode switch is a plain dropdown that defaults to Advanced.** New users land in the expert mode and the easy mode is hidden. | Segmented control (Guided / Advanced) with one-line descriptions; default new users to Guided. | #209 |
| FE-15 | high | **Converter banner is a full-width bar with no action and comes back every launch.** A big warning greets every user even before they add a drawing, and it offers no fix. | Move into the status popover with an "Install converter" action; show inline only when a DWG needs it; persist dismissal. | #210 |
| FE-40 | medium | **Fixed-width side panels squeeze the viewer on small windows.** On laptops the 3D view becomes tiny. | Resizable panes; overlay/drawer below ~1100 px. | #211 |

### WP25 — Guided mode becomes a real chat: transcript, composer, empty state, Model tab

| ID | Severity | Problem | What the fix does | Issue |
| --- | --- | --- | --- | --- |
| FE-01 | critical | **Simplified mode is just the Advanced form squeezed into a side panel.** Guided mode shows ~10 fields (profile, template, language, AI, model, note...) before you can do anything, so it is not simple at all. | Chat-first layout per approved design: transcript + composer, settings behind one gear with defaults. | #212 |
| FE-07 | high | **Send is disabled for five hidden reasons.** Users do not know why they cannot press Send. | One clear blocker line plus a primary action ("Add drawing", "Sign in", "Open Revit"). | #213 |
| FE-08 | high | **AI connection/model pickers are big and lock after the first send.** Most users do not care which AI model; the pickers take space and then become unusable. | Default to managed/last used; compact "AI: X" chip in the composer; switching restarts cleanly. | #214 |
| FE-09 | high | **Consent dialog pops up on every first Send.** A modal interrupts the flow every time. | Remember consent per provider; show an inline consent note in chat. | #215 |
| FE-16 | high | **Empty viewer has no call to action.** The biggest area of the screen says "No preview loaded" and offers nothing to click. | Large drop zone / "Add drawing" button; in Guided the chat is the entry point. | #216 |
| FE-39 | medium | **Guided session is lost when switching modes or reloading.** Switching to Advanced and back wipes the conversation. | Persist the transcript per project in the store; keep panes mounted and hide instead of unmount. | #217 |
| FE-44 | low | **Separate "Chat language" picker above the fold.** An extra decision nobody needs to make up front. | Default to app language; move to the composer settings popover. | #218 |
| FLOW-09 | medium | **Approve, build, progress and QA live in a side drawer, outside the chat.** To actually build, Guided users are sent into the Advanced exception drawer. | Inline Ready-to-build, progress and result cards in the chat (design S4), reusing useBuildAuthority hooks. | #257 |
| FE-34 | medium | **GuidedReview is a tangle of ~25 booleans and 8 refs.** Hard-to-follow logic is why states like "stale" go wrong. | Extract useGuidedStage() state machine and per-stage components. | #219 |

### WP26 — Clarification questions as one-click chat cards with clear reasons

| ID | Severity | Problem | What the fix does | Issue |
| --- | --- | --- | --- | --- |
| FE-04 | critical | **AI questions look like a form, not a conversation.** Questions show as radio-button cards with a Submit button and no context, which feels clunky. | Assistant bubbles with option chips; answers appear as user bubbles; visible transcript. | #220 |
| FE-05 | high | **Answering takes two clicks and Submit is disabled without explanation.** Extra clicks and a mysterious disabled button. | Single-click chip answers with undo (or Enter to confirm). | #221 |
| FE-06 | high | **Only the recommended option is explained; evidence shows as raw ids.** Users cannot compare options; codes like "ev-12" mean nothing to them. | Short consequence per option; "Why am I asked?" disclosure that highlights evidence in the viewer. | #222 |
| FE-03 | high | **Stale message and button contradict each other.** "Restart the guided review" next to a "Restart with different AI" button confuses users. | Rename to "Start over"; explain why; keep provider unlocked when idle. | #223 |

### WP27 — Advanced mode quick fixes: disabled reasons, fake layers, friendly errors, drop

| ID | Severity | Problem | What the fix does | Issue |
| --- | --- | --- | --- | --- |
| FE-11 | high | **Validate and Convert are disabled with no explanation.** Users stare at greyed-out buttons not knowing what to do. | One-line reason under the action dock (no drawing / profile / busy / scope / coordination). | #224 |
| FE-19 | high | **Layers tab always shows four fake layer names.** The Layers list shows A-OPENING, A-ROOM etc. even when the drawing has no such layers. | Remove hardcoded names; add an empty state. | #225 |
| FE-20 | medium | **Layer focus works on mouse hover only.** Keyboard users cannot highlight layers. | Add onFocus/onBlur; reformat the minified file. | #226 |
| FE-26 | high | **Raw technical errors shown to users.** Messages like "IPC request timed out after 120000ms" appear on screen. | Map to localized error codes; raw detail behind "Details". | #227 |
| FE-36 | medium | **Dropping a file opens the file picker instead of using the file.** Drag-and-drop does not actually work in the desktop app. | Consume dropped paths from the host drop event. | #228 |
| FE-35 | medium | **Duplicate element ids in Advanced clarifications.** Screen readers and labels can point at the wrong item. | Distinct id prefixes per list. | #229 |
| FE-38 | low | **Decorative icon not hidden from screen readers; duplicated status markup.** Minor accessibility noise and copy-paste code. | aria-hidden on icon; extract shared wrapper. | #230 |

### WP28 — Advanced mode layout: warnings summary, viewport chrome, coordination card

| ID | Severity | Problem | What the fix does | Issue |
| --- | --- | --- | --- | --- |
| FE-10 | high | **72 warnings shown as a wall of text, grouped by parsing English strings.** Users cannot tell which warnings matter; grouping breaks in Arabic. | Host sends structured warning codes (contract change); UI shows top groups with counts and a "View all" drawer. | #231 |
| FE-17 | medium | **Viewport info bar floats over the canvas with a hardcoded 1:50 scale.** The scale shown is always "1:50", which is simply untrue. | In-flow header; compute or remove the scale. | #232 |
| FE-18 | medium | **Bottom toolbar has 9 controls duplicating the Layers tab.** Two places control the same thing and the bar wraps on small screens. | Group into a View menu; one source of truth. | #233 |
| FE-43 | medium | **Coordination card shows raw engine text in tiny print.** Lines like "$INSUNITS (m) verified by widths · Identity" mean nothing to an architect. | One-line "Units and alignment OK" with a Review details sheet; localized evidence. | #234 |

### WP29 — Finish Arabic/RTL, readable text sizes, dead keys, account form

| ID | Severity | Problem | What the fix does | Issue |
| --- | --- | --- | --- | --- |
| FE-27 | high | **About 10 texts exist only in English.** Arabic users see English in the build, clarification and report screens. | Add the keys to en.json/ar.json; delete isArabic ternaries. | #235 |
| FE-28 | medium | **Hardcoded placeholders and unit letters.** "Level 1", "m", "H" never translate. | Move to i18n and Intl unit formatting. | #236 |
| FE-29 | medium | **Left/right classes break Arabic right-to-left layout.** Menus, sheets and checkmarks sit on the wrong side in Arabic. | ps-/pe-/start-/end-/ms-auto; derive sheet/tooltip side from dir. | #237 |
| FE-30 | medium | **About 90 places use 9-11 px text.** Text is too small to read comfortably, especially Arabic. | Enforce a 12 px minimum token; reduce density instead. | #238 |
| FE-42 | low | **Unused translation keys.** Dead text makes translation work harder. | Delete keys with zero usages (guided.batch, guided.sendEstimateHelp, ...). | #239 |
| FE-45 | low | **Account form keeps the password after closing; raw server errors.** The password stays in memory and errors are not user friendly. | Reset form on close; map error codes to localized copy. Keep the admin sign-in path unchanged. | #240 |

### WP30 — Split oversized files and remove store side effects

| ID | Severity | Problem | What the fix does | Issue |
| --- | --- | --- | --- | --- |
| FE-31 | high | **11 files exceed the ~350-line limit.** Huge files make every future change risky and slow. | Split by concern (state machine, sections, hooks) without behaviour change. | #241 |
| FE-32 | medium | **Side effects and IPC calls inside Zustand set().** State updates trigger hidden network calls, causing races. | Move effects into actions/subscribers after set. | #242 |
| FE-33 | medium | **Server data copied into stores via effects.** Two copies of the same data drift apart. | Derive from TanStack Query (select) or write in onSuccess. | #243 |

### WP31 — Test coverage and accessibility (axe) smoke tests, EN + AR

| ID | Severity | Problem | What the fix does | Issue |
| --- | --- | --- | --- | --- |
| FE-41 | medium | **Key components have no tests and there are no accessibility tests.** Regressions in the most important screens would go unnoticed. | RTL tests for untested components + vitest-axe smoke tests in EN and AR. | #244 |

### WP35 — Stop the "inputs changed" loop after answers are applied

| ID | Severity | Problem | What the fix does | Issue |
| --- | --- | --- | --- | --- |
| REG-01 | critical | **After an answer is applied the screen keeps the old revision and says inputs changed.** Clicking every recommended answer ends with "inputs changed, start over", because applying an answer bumps the host revision and the screen never learns the new number. | After answer/revalidate responses with snapshot.current, update store hostPreviewRevision and intent.revision from the snapshot; staleness must only come from user-made input changes. | #261 |
| REG-02 | high | **Choosing "Save as new" or another folder for the output restarts the review.** Picking where to save the model throws away all your answers. | Exclude outputPath from guided staleness (UI input key for guided and host SameGuidedRequest); output path is a build parameter, not a conversion input. | #262 |
| REG-20 | medium | **No test covers an applied answer bumping the revision.** The loop above was not caught by tests. | Integration test: answer Exclude/ChangeMapping, host bumps revision N->N+1, assert the stage stays current; and a test that output path change keeps answers. | #263 |

### WP36 — Real answer options with targets, free-text answers, applied choices

| ID | Severity | Problem | What the fix does | Issue |
| --- | --- | --- | --- | --- |
| REG-03 | critical | **All options show the same text ("Change this mapping").** You cannot tell options apart because the app replaces the AI's real choices (wallsExterior vs wallsInterior) with the same generic words. | Keep the model label when non-empty and distinct; generic text only as fallback; show the target in label and consequence ({{target}} interpolation in en/ar). | #264 |
| REG-04 | critical | **The chosen option's target is never stored, so your choice cannot be applied.** Whichever option you pick, the app applies its own guess instead. | Add TargetCategory/TargetFamily/TargetDisposition to ConversionQuestionOption (contract + ContractGen + prompt + parser validation against profile families); BuildAnswerProposals uses the chosen option. | #265 |
| REG-05 | high | **Changing the mapping of an unknown layer silently does nothing.** For layers the app did not recognise, your answer is dropped without telling you. | Resolve family from profile familyBindings for the chosen category; surface apply failures in the snapshot (see REG-19). | #266 |
| REG-07 | critical | **You cannot answer in your own words.** You want to say "HH is heights, include it" or "TX are room names", but only fixed buttons exist. | Every question gets an "Answer in my own words" option with a text field (600 chars). AnswerText goes to an AI follow-up turn that returns validated mapping/disposition proposals shown for confirmation; nothing is silently ignored. | #267 |
| REG-08 | medium | **Chat messages typed during a review are ignored.** The chat box only works before the review starts. | Composer sends an instruction turn mid-review that re-asks the AI with the note plus existing answers. | #268 |
| REG-18 | medium | **"Unverified" answers stay pending forever.** Some answers never count as answered. | Resolve Unverified without an apply, recorded as a visible assumption. | #269 |
| REG-19 | medium | **A failed apply leaves the question in limbo.** If applying your answer fails you are not told. | Return an apply-failed reason in the snapshot; UI shows it with Retry / answer differently. | #270 |
| REG-06 | medium | **Consequence line repeats the same sentence for each option.** Every option says "changes the mapping to this choice". | Consequence names the target and effect ("Builds 469 walls as wallsExterior"). | #271 |

### WP37 — Recognise layers by content and give the AI raw layer facts

| ID | Severity | Problem | What the fix does | Issue |
| --- | --- | --- | --- | --- |
| REG-09 | high | **Layers are recognised by exact name only.** Common names like WALLG are not recognised because only names such as A-WALL-EXT are listed. | Add alias/prefix/regex tier to the profile schema and starters (WALL*, *WALL*, HGT/HH, TXT/TX, ROOM*), plus layer+entity-type fallback. | #272 |
| REG-10 | high | **No recognition by what is actually drawn on a layer.** A layer full of "3.20, 2.90" texts is not seen as heights; parallel line pairs are not seen as walls. | Content classifier: numeric text with level-like values -> height annotations; short words inside closed regions -> room labels; parallel pairs at wall spacing -> walls; blocks with door/window geometry -> openings. Deterministic, tested. | #273 |
| REG-11 | critical | **The AI only sees the app's conclusions, never the raw drawing facts.** If pre-processing is wrong the AI cannot notice, so it asks generic questions instead of correcting it. | Per-layer raw inventory in evidence (entity type counts, up to 8 sample texts with heights, block names, bbox, line-pair spacing stats) + read-only tools reviteer.layers.summary and reviteer.layers.sample(layer, kind, n). DWG stays local (NFR-14). | #274 |
| REG-21 | high | **The AI is told to trust the app's classification.** Even with facts, the AI would not challenge a wrong pre-classification. | Prompt: verify each suggested category against raw facts; when they disagree propose the corrected mapping with evidence; ask the user only when facts are genuinely ambiguous. | #275 |
| REG-12 | medium | **No way to use a text layer as height information.** Height texts like HH cannot feed the level/height calculation. | Add HeightAnnotation text disposition feeding HeightAnnotationParser (Tier-1 heights); assignable by AI proposal or user. | #276 |
| REG-13 | medium | **Text-looking layers are hidden from the AI.** Layers the app guessed as "ignore" are never asked about. | Keep them in evidence with low priority so the AI can classify them. | #277 |

### WP38 — Sign-in back in the account menu and no first-try timeout

| ID | Severity | Problem | What the fix does | Issue |
| --- | --- | --- | --- | --- |
| REG-14 | high | **Sign in disappeared from the account menu.** You can only sign in when pressing Send; the menu does not show whether you are signed in. | Menu header shows email + plan + reviews left, or a "Sign in" item; Sign out item; keep Language/Theme below (design S7b). | #278 |
| REG-15 | high | **Sign-in times out on the first try (10 s for four server calls).** The first sign-in fails while the server wakes up. | auth.signIn/status timeouts 60-90 s with "Connecting…" state; warm the gateway with a background status call at launch. | #279 |
| REG-16 | high | **First AI cost check times out at 15 s with no retry.** The first Send of the day fails with a timeout. | First quote 30 s, retry once on timeout, message "AI service is starting, retrying…". | #280 |
| REG-17 | medium | **Sign-in and send failures look the same.** You cannot tell if login or the AI failed. | Non-blocking signed-out banner with Sign in before Send; distinct messages for auth vs gateway errors. | #281 |

### WP39 — Simplified never sends you to Advanced; no rejected answers

| ID | Severity | Problem | What the fix does | Issue |
| --- | --- | --- | --- | --- |
| GUIDE-01 | critical | **Simplified mode keeps telling users to continue in Advanced.** People choose Simplified precisely to avoid the expert screen, yet every problem ends with a "Continue in Advanced" link, and the AI even offers it as an answer option. | Remove every Advanced handoff from Simplified: no link, no option, no guided.needsAdvanced/handoff copy, no automatic AdvancedRequired. The only way to Advanced is the header mode switch. Every blocked state gets an in-chat action (retry, answer differently, answer in own words, let the AI re-propose, skip with a visible assumption, build what is ready). | #282 |
| GUIDE-02 | critical | **Answers are rejected after a round trip to Advanced and back.** After Simplified sent you to Advanced and you came back, your answer (e.g. ST-VOID as a shaft) is refused with "the host could not accept this answer". | Observed sequence: Simplified offers Continue in Advanced -> user goes to Advanced -> returns to Simplified -> the pending answer is now rejected. Reproduce that round trip in a test. The handoff/return path (AdvancedRequired/handoff snapshot, mode switch remount, CardRevision or requiresRevalidation changes) must not invalidate pending questions; switching modes must preserve the session exactly. Also make answer rejections return a precise reason. | #283 |
| GUIDE-03 | high | **AI prompt and parser allow "Continue in Advanced" / defer-to-Advanced options.** The AI offers "go to Advanced" as an answer. | Prompt forbids advanced/handoff options; parser drops them; defer becomes "decide later" kept in Simplified as a visible assumption. | #284 |
| GUIDE-04 | high | **When questions run out, unresolved items have no in-chat path.** After the last question, leftovers end in a dead end. | After the limit the AI gets a follow-up turn with the leftovers to propose mappings itself; the user approves a single summary card; anything still unknown is listed as assumptions with "build what is ready". | #285 |
| GUIDE-05 | medium | **No tests guarantee Simplified never routes to Advanced.** The handoff could come back. | Test every guided stage and recovery reason renders no Advanced link/option; host test that no path publishes AdvancedRequired in Simplified. | #286 |
| GUIDE-06 | high | **Simplified asks about output file conflicts instead of handling them.** When Drawing.rvt already exists, Simplified shows Replace / Save as new / Change folder, which is another decision a Simplified user should not have to make. | In Simplified, detect an existing output automatically at build time and pick the next free readable name (Drawing.rvt -> Drawing (2).rvt, checked again right before Revit saves to avoid races). Show it as one line "Saving as Drawing (2).rvt" with an optional Change link. Never prompt and never overwrite. The output path is not a conversion input (REG-02), so this never invalidates answers. Advanced keeps the explicit Replace / Save as new choice. Add host and UI tests. | #291 |

### WP40 — AI can analyse the whole drawing through MCP tools

| ID | Severity | Problem | What the fix does | Issue |
| --- | --- | --- | --- | --- |
| DRAW-01 | critical | **The AI cannot look at the drawing itself, only pre-processed summaries.** If the app's pre-processing is wrong, the AI has no way to check, so you get wrong questions. | Host keeps the full parsed drawing (RawCadGraph, every layer/entity/text/block/xref with coordinates) for the session and exposes read-only MCP tools: drawing.overview, drawing.layers, drawing.entities(layer, kind, bbox, page), drawing.texts(layer, pattern, page), drawing.blocks, drawing.nearby(x,y,radius), drawing.measure(pairs, spacing histogram). Results paged and capped (<= 8 KB each). | #287 |
| DRAW-02 | high | **AI is not instructed to investigate before asking.** The AI asks you things it could have found out itself. | Prompt: investigate with drawing.* tools first, decide mappings itself when evidence is clear, ask only genuinely ambiguous items; raise tool-round cap for investigation, keep token budget accounting (NFR-12). | #288 |
| DRAW-03 | high | **Spec forbids sending drawing content; consent text must cover full-drawing analysis.** The developer decided the AI may analyse the whole drawing; the spec and consent must say so. | Update NFR-14/SEC-04 wording: parsed drawing content (not the DWG binary) may be sent to the selected provider with explicit consent; update consent copy EN/AR; DWG/RVT binaries still never leave the machine. | #289 |
| DRAW-04 | medium | **Raw DWG/DXF upload is not viable and must not be attempted.** DeepSeek cannot read DWG binary and a DXF text export exceeds its input limit, so uploading the file would fail. | Document in code and ai-response-diagnostics.md why tool-based access replaces file upload; optional drawing.dxfSection(handle range) tool for raw DXF snippets of specific entities via ODA when needed. | #290 |

## Not a problem (by request)

- The gateway admin account and its setup are intentional and kept as is. AI-05 makes the admin account *work*, it does not remove it.

## Environment set up during the audit

- ODA File Converter 27.10 installed (winget `ODA.ODAFileConverter`, freeware, never bundled) so the DWG fallback chain can be tested.
- Token-saving tools installed for agents: `ripgrep` (`rg`, required by AGENTS.md grep commands and previously missing from PATH), `ast-grep`, `jq`, and `rtk` 1.3.0 (Apache-2.0 CLI that compresses build/test/git/gh output 60–90%).
- Baseline at audit time: `dotnet build` 0 errors / 17 warnings; `dotnet test` passing; UI `tsc` + `eslint` clean; Vitest 172 passed / 4 timed out; `pnpm audit --prod` 1 critical, 2 high, 1 moderate.
