# Reviteer — Product & System Requirements Specification (FRD + NFRD)

**Product Name:** Reviteer (Working Title)  
**Version:** Release 1.0 (Commercial MVP -> Production v1)  
**Target Market:** Commercial AEC Desktop Product (Launch Focus: KSA / GCC, architected for global scale)  
**Target Users:** Practicing Architects & BIM Coordinators (non-technical UX priority)  
**Design Priority Hierarchy (Locked):** **1. UX -> 2. UI -> 3. Solution Completeness**  
**AI Agent Traceability:** Unique IDs (`FR-xx`, `NFR-xx`, `SEC-xx`) for direct sprint mapping by **Codex Terra** & **Gemini Hydrogen**.

---

## 1. Product Vision & Locked Architectural Constraints

Reviteer is a local-first, high-performance Windows desktop application that converts 2D CAD drawings (`.dwg` / `.dxf`) into native, parametric 3D Autodesk Revit models (`.rvt`) alongside automated documentation packages (floor plans, elevations, sections, schedules, tags, dimensions, and sheets).

### Hard Constraints (Release 1)
1. **Desktop Shell:** `Photino.NET` (`.NET 10` host + native OS WebView2 running React + TypeScript).
2. **Zero External Paid Core Dependencies:** $0 paid SDKs, $0 mandatory Autodesk Platform Services (APS) usage. All bundled core libraries use permissive open-source licenses (MIT, Apache-2.0, BSD-3, Boost).
3. **Deterministic Core (v1):** Zero reliance on AI/ML for CAD-to-BIM geometry reconstruction in v1. Strict modular seams (`IAiEnricher`) allow v2 paid AI capabilities to plug in cleanly.
4. **Offline-First Core Execution:** 100% of core CAD parsing, geometry solving, 2D/3D previewing, local OCR, and Revit generation run locally offline. Optional cloud connectivity is strictly isolated to conditional DeepSeek OCR fallback (if needed after testing) and future licensing/subscription management.
5. **AutoCAD-LT Resilience:** Core CAD ingestion must never depend on a full AutoCAD license.
6. **Target Revit Support:** Autodesk Revit **2025, 2026, and 2027** (multi-targeted `.NET 8` + `.NET 10`).
7. **Strict Zero-UI-Locking Rule:** Every computation, file read, geometry solve, OCR pass, or serialization task MUST run asynchronously off the UI thread with immediate, smooth loading feedback.

---

## 2. Operating Philosophy: Zero-Touch by Default, Bounded Customization on Exception

* **Standard-Compliant Happy Path:** Architect drops one or more `.dwg`/`.dxf` files -> background worker auto-detects units, origin, levels, elements, and active regional/firm standards -> Green status -> One click builds `.rvt` + drawing sheets automatically with zero manual prompts.
* **Non-Standard Exception Path:** When deviations exist (unmapped layers, unknown wall thicknesses, unclosed loops, missing elevation heights), Reviteer pauses in an Amber visual drawer inside the unified 2D/3D viewport with plain-English/Arabic architectural choices.

---

## 3. Functional Requirements (FRD)

### 3.1 CAD Ingestion & Fallback Pipeline
* **FR-01 (Multi-Format Local Ingestion):** Accept single or multi-file `.dwg` and `.dxf` inputs (plans, elevations, sections, and relative XREFs).
* **FR-02 (Primary Open-Source Parser):** Parse `.dwg` and `.dxf` asynchronously in-process using `ACadSharp` (MIT), preserving geometric primitives, layer tables, block inserts, block attributes (`ATTRIB`), `TEXT`, `MTEXT`, and XREF references.
* **FR-03 (Automated Local Fallback Chain):** Behind `ICadIngestionProvider`, if `ACadSharp` encounters an unsupported entity or binary DWG version error, automatically attempt:
  1. Local detection and headless invocation of user-installed AutoCAD `accoreconsole.exe` OR user-installed free ODA File Converter CLI (never bundled; if absent, offer a direct official download link with guided default setup) to normalize `.dwg -> .dxf`.
  2. Local Revit native scratch-document curve fallback or guided one-step DXF re-export prompt if no external converter exists.
* **FR-04 (Unit & Coordinate Auto-Normalization):** Automatically detect drawing units (`mm`, `cm`, `m`) via `$INSUNITS` plus heuristic verification (door/wall widths), detect far-from-origin UTM/survey coordinates, and rebase geometry cleanly to Revit's Internal Origin while preserving Project Base Point / Survey Point offsets.
* **FR-05 (Day-1 Arabic & Bilingual CAD Text Normalization):** Handle KSA real-world Arabic CAD pitfalls from Day 1: decode UTF-8 and legacy `.shx`/Windows-1256 Arabic encoding anomalies, fix reversed/disconnected BiDi/RTL glyph sequences (e.g., `مجلس`, `صالة`, `غرفة نوم`), and emit clean Unicode strings for Revit Rooms and tags.

### 3.2 Deterministic 2D-to-3D Geometry & Height Engine
* **FR-06 (Deterministic Structural & Architectural Reconstruction):** Using `NetTopologySuite` (BSD-3) and `Clipper2` (Boost), reconstruct:
  * Structural Grids and Level datums.
  * Double-line and single-line Walls (centerline extraction, thickness matching, gap healing, clean L/T/X corner joins).
  * Hosted Openings: Doors and Windows (host wall snapping, width/height extraction, swing direction, flip orientation).
  * Columns (rectangular/circular detection from closed polylines/blocks).
  * Floors/Slabs, Roofs/Parapets, and Shafts from closed boundary loops.
  * Rooms/Spaces via closed interior polygonization paired with enclosed room-name text annotations.
* **FR-07 (3-Tier Height Resolution Cascade):** Resolve verticality deterministically in priority order:
  1. **Tier 1 (Extracted):** Parse companion elevation/section DWGs for datum levels (`+0.00`, `+3.60`), CAD door/window schedules, and nearby text/attribute callouts (`90x220`, `SH:90`).
  2. **Tier 2 (Profile Defaults):** Where height data is omitted in 2D plans, silently apply active Regional/Firm Profile defaults and expose them in a compact editable Level & Height Summary bar.
  3. **Tier 3 (Parametric Binding):** Bind all generated Revit elements to native Revit `Level` Base/Top Constraints.

### 3.3 Standards Management, KSA Multi-Style Presets & Hybrid PDF/OCR Importer
* **FR-08 (Swappable Regional & Firm Standards Profiles):** Package all layer mappings, family bindings, height defaults, compliance advisories, and sheet templates into portable `.reviteer-profile.json` / `.zip` bundles.
* **FR-09 (KSA Market Starter Presets & Partner-Office Standards):** Ship extensible starter presets for Saudi Arabia alongside global AIA / ISO 19650 generic presets:
  * **Real-World KSA Office Standards Pack:** Ingest and ship validated presets derived from real Saudi architectural office standards (sourced via partner office).
  * **Saudi Architecture Characters Map (العمارة السعودية) + SBC 1101 Presets:** Launch with **Central Najdi (Riyadh)** Villa & Commercial profiles (supporting **Traditional**, **Transitional**, and **Contemporary** tiers; insulated exterior wall mappings, WWR advisory checks, stepped Najdi parapets, SBC 1101 ceiling/bedroom/coverage/setback guardrails), architected to drop in additional regional styles (Coastal Hejazi, Northern Najdi, Asir, Al-Ahsa, Eastern Coast, etc.) purely via profile packs.
* **FR-10 (PDF Standards Importer & Conditional DeepSeek Cloud OCR Fallback):** Allow firms to import PDF CAD/BIM handbooks to bootstrap a custom Firm Profile:
  1. **Digital PDFs (Always Local):** Extract text and layer/parameter tables asynchronously in C# using `PdfPig` (Apache-2.0).
  2. **Scanned PDFs — Primary Local OCR:** Run offline ONNX OCR via `RapidOcrNet` (PaddleOCR ONNX, Apache-2.0, CPU/GPU configurable, zero OpenCV dependency).
  3. **Scanned PDFs — Conditional Cloud OCR Fallback (DeepSeek OCR API):** Activated **only if** local `RapidOcrNet` fails accuracy thresholds during Phase 0/testing or on degraded Arabic/English scans. Routed exclusively through a secure Reviteer server proxy (never embedded in client binary) backed by **Neon Postgres (Free Tier)** + account/device quota enforcement:
     * **Early-Adopter Quota:** First **50 registered customers/devices** receive **5 free cloud OCR runs** to trial the feature.
     * **Paid Tier:** Ongoing DeepSeek Cloud OCR access is restricted to active paying subscribers.
  4. **Human-in-the-Loop Confirmation:** Extracted rules are presented in a clean confirmation table before saving to `.reviteer-profile.json`.

### 3.4 Interactive Unified 2D/3D Pre-Flight Viewer & Bounded Customization
* **FR-11 (Unified WebGL 2D/3D Preview):** Render parsed CAD geometry and resolved `SemanticBuildingModel` inside React using **Three.js + React Three Fiber (`@react-three/fiber` + `@react-three/drei`)**:
  * **2D Mode:** Orthographic top-down camera with smooth pan/zoom, layer toggles, and Green/Amber/Red pre-flight highlights.
  * **3D Mode:** Instant toggle to Perspective Orbit camera extruding walls, openings, slabs, and parapets live before launching Revit.
* **FR-12 (Bounded 3-Tier Customization):**
  * *Tier 1:* Visual remapping of unrecognized layers/blocks + quick Level/Sill/Slab overrides.
  * *Tier 2:* Custom `.rte` template picker, sheet/view toggles, geometry tolerance sliders.
  * *Tier 3:* On-the-fly Revit Wall Type duplication for non-standard CAD thicknesses + saving reusable Personal/Firm Profiles.

### 3.5 Automated Native Revit Generation & Documentation
* **FR-13 (Zero-Config Local Revit Execution):** Photino detects an active compatible local Revit instance—or launches Revit silently in the background—connects via ACL-secured Windows Named Pipe, and runs the build with zero manual Revit clicks.
* **FR-14 (Multi-Pass Deterministic Model Construction):** Execute ordered transaction groups inside Revit's UI thread (`ExternalEvent`) against the selected/bundled Starter `.rte`, with deterministic `IFailuresPreprocessor` + `DialogBoxShowing` suppression.
* **FR-15 (Automated Documentation & Sheet Package):** Generate Floor Plans, Roof Plan, 4 Elevations, Cross Sections, Door/Window/Room/Wall Schedules, View Templates, chained dimensions, collision-avoiding tags, and packed A1/A3 titleblock sheets.
* **FR-16 (Round-Trip QA & Compliance Report):** Display interactive post-build parity counts, suppressed warnings, skipped/defaulted items, and KSA/SBC advisories (exportable to PDF/HTML/JSON) with a one-click **"Open Model in Revit"** button.

### 3.6 AI-Assisted Conversion (Sprint 6)

* **FR-17 (Simplified and Advanced Modes).** Offer a chat-guided conversion from file and standards selection through clarification, approval, build, and reopened-model review. Preserve project state and the user's mode preference when handing work to Advanced. Both modes use the same local conversion engine. Advanced remains usable without an AI provider.
* **FR-18 (Scoped MCP and Revit Readiness).** Expose readiness, standards, preflight, mapping proposals, build, progress, cancellation, and reopened-model QA through scoped local MCP tools. Require a compatible live Revit bridge before dispatching conversion inference and recheck before build. Bind build and material decisions to explicit user approval of the current revision, including partial export. Reviteer performs local geometry and Revit transactions. Report committed, defaulted, skipped, and unresolved items against the saved RVT.
* **FR-19 (Professional Civil/BIM Skills).** Author versioned, reusable expert skills for CAD units and datums, plan roles and alignment, walls and families, openings, slabs and voids, and stairs. Apply approved firm rules and cite drawing evidence for recommendations. Surface ambiguity and missing inputs for review. Engineering design and compliance conclusions require professional review.
* **FR-20 (Structured Interactive Clarifications).** Ask at most five unique material questions per conversion intent across retries and reconnects. Use one versioned schema for both streamed question events and ordered batches. Each question includes a stable ID, ordering and dependencies, two to four choices, one recommended choice, a concise rationale, and material evidence or uncertainty. Display each complete validated event on arrival or progressively deliver validated batch items from the app. Wait for submitted answers before dependent questions or build decisions. When evidence is weak or the question limit is reached, continue in Simplified with local checks, a clear next action for missing evidence, or an explicitly approved partial build when supported. Preserve the answers and keep Advanced available through an explicit user choice.
* **FR-21 (Reusable Templates and OCR-Assisted Standards).** Select an existing Revit template or validate, import, and save a new `.rte`. Import standards PDFs through the local-first OCR path in FR-10. Validate AI-proposed rules against cited source passages and the profile schema, show uncertainties and conflicts, and require approval before saving a reusable firm profile. External OCR or sharing source excerpts requires consent under NFR-14.
* **FR-22 (Managed and Personal AI Connections).** Support managed DeepSeek and selectable, named personal provider profiles with masked keys and model selection, connection testing, rotation, and removal. Verify tool-call capability and pin the provider, model, and credential profile to each job. Require a deliberate restart or handoff to change that selection during a job. Personal-key use does not debit the managed AI allowance.
* **FR-23 (Managed AI Admission and Usage).** Show a conservative job estimate and remaining monthly Free or Pro allowance before dispatch. Enforce plan entitlement, atomic reservation, per-job and global caps server-side, and reject over-budget jobs before any paid dispatch. Reconcile actual usage and release unused reservations after completion, cancellation, or expiry. Define conversion counting and retry treatment in the approved plan policy. Pilot allowance values remain configurable pending approval.
* **FR-24 (In-App Account Sign-In, Device Entitlement & One-Step Guided Send).** Provide in-app Better Auth sign-in/sign-up, sign-out, and subscription/allowance status accessible from the header account trigger and inline when Managed DeepSeek is selected while signed out. Persist the bearer session and salted Windows `MachineGuid` device hash via current-user DPAPI (`SEC-01`, `NFR-14`) without requiring manual `REVITEER_MANAGED_AI_*` environment variables, allowing `http://127.0.0.1` gateway URLs only in `DEBUG` builds. Collapse Simplified mode's `Send` action into a single step (validate locally if needed → sharing consent → budget reservation → immediate AI dispatch), refusing cleanly before dispatch when signed out, unentitled, disconnected from Revit, or out of monthly allowance.

---

## 4. Non-Functional Requirements (NFRD — Max Performance, Async UX & Security)

### 4.1 Asynchronous UX & Maximum Performance
* **NFR-01 (Strict Zero-UI-Blocking Guarantee):** Neither the Photino `.NET` main thread nor the React browser main thread may ever execute synchronous I/O, parsing, geometry math, OCR, or heavy JSON/buffer transformations.
  * **Backend (.NET 10):** All pipeline operations run via `async/await`, `Task.Run` / `System.Threading.Channels` worker queues with `CancellationToken` support, streaming live stage/percentage events over Photino web messaging.
  * **Frontend (React):** Heavy viewport geometry assembly and large-payload parsing run inside dedicated **Web Workers** (using Transferable `Float32Array` buffers into Three.js `BufferGeometry`), paired with React `useTransition`, skeleton states, and smooth micro-progress indicators so the UI remains 100% responsive (< 16ms frame budget) at all times.
* **NFR-02 (High-Throughput Core Engine):** Use zero-allocation patterns (`Span<T>`, `ReadOnlySpan<T>`, `ArrayPool<T>`, `System.Text.Json` source generators, parallelized spatial queries) to parse and validate a typical villa (~2,000–10,000 CAD primitives) in **< 2 seconds** and large multi-story commercial floorplates (~50,000 primitives) in **< 8 seconds**.
* **NFR-03 (60 FPS WebGL Viewport):** Sustain **60 FPS** pan/zoom/orbit for up to **50,000+ CAD segments** using merged `BufferGeometry`, `InstancedMesh`, frustum culling, and on-demand rendering (`frameloop="demand"`) when idle to keep GPU/battery usage near zero.
* **NFR-04 (Revit Build Speed & Footprint):** Complete a 3-story villa + full sheet package in **< 90 seconds** (excluding Revit cold-start). Desktop installer **< 120 MB**; idle RAM **< 250 MB**.

### 4.2 Security & Privacy Hardening (`SEC-xx`)
* **SEC-01 (Zero Embedded Secrets — Server-Side Proxy for DeepSeek OCR):** Managed inference and OCR credentials MUST remain server-side. User-owned provider credentials follow NFR-14 and the [Sprint 6 contract](sprint-6-ai-readiness-contract.md). Cloud OCR calls authenticate via short-lived JWTs (Neon Managed Better Auth) + salted hardware fingerprint hash (SHA-256 of Windows `MachineGuid` + hardware identifiers, never raw MAC alone) against a minimal HTTPS proxy that verifies Neon Postgres quotas and invokes DeepSeek server-side.
* **SEC-02 (Hardened Local IPC):** Windows Named Pipes MUST enforce explicit `PipeSecurity` ACLs restricting read/write access strictly to the **current Windows user SID** (`WindowsIdentity.GetCurrent().User`), rejecting cross-user local tampering, with strict payload size caps and schema validation.
* **SEC-03 (Hardened Photino / WebView2 Sandbox):**
  * Enforce strict Content Security Policy (`Content-Security-Policy: default-src 'self'; script-src 'self'; object-src 'none'`) and disable `eval`/inline scripts.
  * Serve React assets from an embedded local origin/virtual host; disable WebView2 DevTools and arbitrary external URL navigation in production builds.
  * Validate and canonicalize all file paths passed across the JS <-> C# bridge to prevent path traversal or arbitrary command execution (strict allowlist for `.dwg`, `.dxf`, `.pdf`, `.rte`, `.reviteer-profile.json`).
* **SEC-04 (Local Data & Secret Protection):** Encrypt locally cached auth/session tokens using **Windows DPAPI** (`ProtectedData.Protect` with `DataProtectionScope.CurrentUser`). Architectural CAD and RVT binaries remain local; parsed drawing content (layers, entities, texts, blocks, coordinates; never the DWG/RVT file) may be sent to the selected provider only after explicit consent so the AI can analyse the whole drawing. External OCR of selected standards PDF pages and provider sharing of eligible excerpts each require separate explicit consent under NFR-14.
* **SEC-05 (Safe Subprocess Execution):** Any optional fallback invocation (`accoreconsole.exe` or user-installed ODA Converter) MUST use `ProcessStartInfo` with `UseShellExecute = false`, `ArgumentList` (never raw string concatenation to prevent shell injection), strict execution timeouts, and isolated temp directories cleaned immediately after completion.

### 4.3 Compatibility, Reliability & AI-Agent Velocity
* **NFR-05 (Revit 2025–2027 Multi-Runtime Support):** Photino runs on `net10.0-windows`; thin `RevitBridge` multi-targets `net8.0-windows` (2025.0–2025.4, 2026.0–2026.4) and `net10.0-windows` (2025.5+, 2026.5+, 2027+ with add-in isolation).
* **NFR-06 (Zero-Admin Per-User Install):** Default per-user deployment to `%AppData%\Autodesk\Revit\Addins\{Year}` (no UAC admin prompt; avoids Revit 2027 `ProgramData` -> `Program Files` breaking path change), plus optional Enterprise MSI flag.
* **NFR-07 (Determinism & Crash Recovery):** Identical inputs yield byte-identical `SemanticBuildingModel.json`. Watchdog detects Revit hang/crash via pipe heartbeat, cleans up gracefully, and offers non-technical recovery + anonymized diagnostic zip.
* **NFR-08 (Headless CI & Contract Generation):** 100% of core libraries run in headless `.NET 10` xUnit tests without Revit. `Reviteer.Contracts` auto-generates TypeScript definitions at build time.
* **NFR-09 (Bilingual UI — EN LTR & AR RTL):** Full English/Arabic localization via `i18next` and Tailwind logical CSS properties.
* **NFR-10 (AI Coding Agent Token Discipline):** Repo root MUST include an `AGENTS.md` enforcing **grep-first / symbol-search / targeted line-range reads** for Codex Terra and Gemini Hydrogen—prohibiting full-file ingestion of large specs, schemas, or generated files to eliminate token waste.

### 4.4 AI-Assisted Workflow Quality (Sprint 6)

* **NFR-11 (Bilingual Guided Conversion).** Support English, Arabic, and mixed-language user input. Render questions, choices, recommendation rationales, status, and errors in the selected chat language with correct LTR, RTL, and bidirectional text. Preserve CAD layer names, Revit family identifiers, source references, decisions, and project state on language change. Verify equivalent decisions and correct layout in both streamed and batched delivery.
* **NFR-12 (Runtime AI Token and Cost Efficiency).** Load only relevant skills and approved firm rules. Send compact, structured drawing evidence and bounded tool results. Configure and enforce cumulative input, output, tool-call, and retry limits. Estimate conservatively with versioned rates and include applicable OCR in spend estimates. Measure actual tokens and cost per job by language and delivery mode. A disconnected Revit bridge or rejected managed job must trigger zero paid conversion calls.
* **NFR-13 (Responsive and Recoverable AI Orchestration).** Keep questions and progress responsive under either provider delivery mode. Validate complete question events before presentation, reject malformed data, and preserve ordering, decisions, and budget across reconnect and retry. Deduplicate by stable IDs. Build and budget mutations must be idempotent. Provider or bridge failure preserves local review state and provides an actionable recovery path.
* **NFR-14 (AI Data and Credential Boundaries).** Keep DWG and RVT binaries local. Parsed drawing content (never the binary) may be sent to the selected provider through read-only, paged, size-capped `reviteer.drawing.*` MCP tools after explicit consent that names whole-drawing analysis; send nothing beyond what those tools return. Require explicit consent for external OCR or sharing eligible document excerpts. Keep managed API keys server-side and protect personal keys using current-user Windows protection. Exclude secrets from renderer state, MCP payloads, logs, reports, and telemetry. Enforce scoped tools, validated payloads, and human approval for consequential actions. Treat imported text and model output as untrusted inputs.
* **NFR-15 (Packaged Pilot Qualification).** Before public release, exercise both modes and both question delivery paths on approved anonymized bilingual fixtures through packaged build and RVT reopen. Verify saved counts, material assumptions, quota denial before dispatch, connection failures, recovery, and the five-question limit. Compare time to a reviewed usable RVT, recommendation quality, tool reliability, and cost per successful job. Record pilot acceptance and approve commercial allowances before rollout.
